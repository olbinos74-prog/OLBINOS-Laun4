using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;

namespace OLBINOS.Laun4.Services
{
    public enum ModPreflightIssue
    {
        None,
        InvalidArchive,
        Incompatible,
        UnknownCompatibility,
        DuplicateId
    }

    public sealed class ModPreflightEntry
    {
        public string FilePath { get; init; } = "";
        public string DisplayName { get; init; } = "";
        public string ModId { get; init; } = "";
        public ModCompatibilityStatus Compatibility { get; init; }
        public ModPreflightIssue Issue { get; internal set; }
        public bool HasDuplicateId { get; internal set; }
        public string Details { get; internal set; } = "";
        internal IReadOnlyList<ModJarMetadata> DependencyMetadata { get; init; } =
            Array.Empty<ModJarMetadata>();
    }

    public sealed class ModPreflightReport
    {
        public IReadOnlyList<ModPreflightEntry> Mods { get; init; } =
            Array.Empty<ModPreflightEntry>();
        public int DisabledModCount { get; init; }
        public int InvalidArchiveCount =>
            Mods.Count(mod => mod.Issue == ModPreflightIssue.InvalidArchive);
        public int IncompatibleCount =>
            Mods.Count(mod => mod.Issue == ModPreflightIssue.Incompatible);
        public int UnknownCount =>
            Mods.Count(mod => mod.Issue == ModPreflightIssue.UnknownCompatibility);
        public int DuplicateIdCount =>
            Mods.Count(mod => mod.HasDuplicateId);
        public ModDependencyReport DependencyReport { get; init; } =
            new ModDependencyReport();
    }

    /// <summary>
    /// Performs a read-only, conservative pre-launch scan of enabled JAR mods.
    /// It does not install, remove, rename, or disable any files.
    /// </summary>
    public static class ModPreflightService
    {
        private const long MaximumEmbeddedJarSize = 64L * 1024 * 1024;
        private const int MaximumJarInJarDepth = 8;
        private const string JarInJarMetadataPath = "META-INF/jarjar/metadata.json";

        public static ModPreflightReport Scan(
            string modsDirectory,
            string minecraftVersion,
            string instanceLoader,
            string loaderVersion = "")
        {
            if (string.IsNullOrWhiteSpace(modsDirectory))
                throw new ArgumentException("A mods directory is required.", nameof(modsDirectory));

            if (!Directory.Exists(modsDirectory))
                return new ModPreflightReport();

            string[] files = Directory.GetFiles(modsDirectory, "*", SearchOption.TopDirectoryOnly);
            string[] enabledFiles = files
                .Where(path => path.EndsWith(".jar", StringComparison.OrdinalIgnoreCase))
                .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
                .ToArray();

            int disabledCount = files.Count(path =>
                path.EndsWith(".jar.disabled", StringComparison.OrdinalIgnoreCase));

            List<ModPreflightEntry> entries = enabledFiles
                .Select(path => ScanMod(path, minecraftVersion, instanceLoader))
                .ToList();

            foreach (IGrouping<string, ModPreflightEntry> duplicateGroup in entries
                .Where(mod => !string.IsNullOrWhiteSpace(mod.ModId))
                .GroupBy(mod => mod.ModId, StringComparer.OrdinalIgnoreCase)
                .Where(group => group.Count() > 1))
            {
                foreach (ModPreflightEntry mod in duplicateGroup)
                {
                    mod.HasDuplicateId = true;
                    string duplicateDetails = "Duplicate mod ID: " + duplicateGroup.Key;

                    if (mod.Issue == ModPreflightIssue.None)
                        mod.Issue = ModPreflightIssue.DuplicateId;

                    mod.Details = string.IsNullOrWhiteSpace(mod.Details)
                        ? duplicateDetails
                        : mod.Details + " " + duplicateDetails;
                }
            }

            Dictionary<string, string> providedComponents =
                new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                {
                    ["minecraft"] = minecraftVersion ?? ""
                };

            string loaderComponentId = (instanceLoader ?? "").Trim().ToLowerInvariant() switch
            {
                "fabric" => "fabricloader",
                "quilt" => "quilt_loader",
                "forge" => "forge",
                "neoforge" => "neoforge",
                _ => ""
            };

            if (!string.IsNullOrWhiteSpace(loaderComponentId))
                providedComponents[loaderComponentId] = loaderVersion ?? "";

            ModDependencyReport dependencyReport = ModDependencyResolver.Resolve(
                entries.SelectMany(entry => entry.DependencyMetadata),
                providedComponents);

            return new ModPreflightReport
            {
                Mods = entries,
                DisabledModCount = disabledCount,
                DependencyReport = dependencyReport
            };
        }

        private static ModPreflightEntry ScanMod(
            string path,
            string minecraftVersion,
            string instanceLoader)
        {
            string displayName = Path.GetFileName(path);
            string modId = "";

            try
            {
                using ZipArchive archive = ZipFile.OpenRead(path);

                // Opening the archive validates its directory structure. Only small
                // metadata entries are read below; game assets and class files are not
                // decompressed during the preflight scan.
                _ = archive.Entries.Count;

                ModJarMetadata rootMetadata = ResolveManifestVersion(ReadModMetadata(archive), archive);
                modId = rootMetadata.Mods.FirstOrDefault()?.ModId ?? "";
                ModCompatibilityResult compatibility =
                    ModCompatibilityService.Check(path, minecraftVersion, instanceLoader);

                ModPreflightIssue issue = compatibility.Status switch
                {
                    ModCompatibilityStatus.Incompatible => ModPreflightIssue.Incompatible,
                    ModCompatibilityStatus.Unknown => ModPreflightIssue.UnknownCompatibility,
                    _ => ModPreflightIssue.None
                };

                string details = compatibility.Status switch
                {
                    ModCompatibilityStatus.Incompatible =>
                        "Metadata indicates a loader or Minecraft version mismatch.",
                    ModCompatibilityStatus.Unknown =>
                        "Compatibility could not be confirmed from the available metadata.",
                    _ => "Metadata checks passed."
                };

                List<ModJarMetadata> dependencyMetadata = new List<ModJarMetadata>();
                if (rootMetadata.Mods.Count > 0)
                    dependencyMetadata.Add(rootMetadata);

                // NeoForge/Forge can load additional mods from JARs embedded in a
                // parent archive. Include those declarations in dependency resolution
                // without counting them as separate files in the mods directory.
                ReadEmbeddedModMetadata(
                    archive,
                    dependencyMetadata,
                    new HashSet<string>(StringComparer.Ordinal),
                    0);

                return new ModPreflightEntry
                {
                    FilePath = path,
                    DisplayName = displayName,
                    ModId = modId,
                    Compatibility = compatibility.Status,
                    Issue = issue,
                    Details = details,
                    DependencyMetadata = dependencyMetadata
                };
            }
            catch (NotSupportedException ex)
            {
                return new ModPreflightEntry
                {
                    FilePath = path,
                    DisplayName = displayName,
                    ModId = modId,
                    Compatibility = ModCompatibilityStatus.Unknown,
                    Issue = ModPreflightIssue.UnknownCompatibility,
                    Details = "Dependency metadata uses an unsupported structure: " + ex.Message
                };
            }
            catch (FormatException ex)
            {
                // Unsupported version syntax is not proof of a broken JAR.
                return new ModPreflightEntry
                {
                    FilePath = path,
                    DisplayName = displayName,
                    ModId = modId,
                    Compatibility = ModCompatibilityStatus.Unknown,
                    Issue = ModPreflightIssue.UnknownCompatibility,
                    Details = "Compatibility metadata uses an unsupported version format: " + ex.Message
                };
            }
            catch (Exception ex) when (
                ex is IOException ||
                ex is InvalidDataException ||
                ex is UnauthorizedAccessException ||
                ex is JsonException)
            {
                return new ModPreflightEntry
                {
                    FilePath = path,
                    DisplayName = displayName,
                    ModId = modId,
                    Compatibility = ModCompatibilityStatus.Unknown,
                    Issue = ModPreflightIssue.InvalidArchive,
                    Details = "The JAR archive or its metadata could not be read: " + ex.Message
                };
            }
        }

        private static void ReadEmbeddedModMetadata(
            ZipArchive archive,
            List<ModJarMetadata> destination,
            HashSet<string> visitedPaths,
            int depth)
        {
            if (depth >= MaximumJarInJarDepth)
                return;

            ZipArchiveEntry? metadataEntry = archive.GetEntry(JarInJarMetadataPath);
            if (metadataEntry == null)
                return;

            using JsonDocument document = JsonDocument.Parse(ReadEntry(metadataEntry));
            if (document.RootElement.ValueKind != JsonValueKind.Object ||
                !document.RootElement.TryGetProperty("jars", out JsonElement jars) ||
                jars.ValueKind != JsonValueKind.Array)
            {
                throw new FormatException("Jar-in-Jar metadata must contain a 'jars' array.");
            }

            foreach (JsonElement jar in jars.EnumerateArray())
            {
                if (jar.ValueKind != JsonValueKind.Object ||
                    !jar.TryGetProperty("path", out JsonElement pathElement) ||
                    pathElement.ValueKind != JsonValueKind.String)
                    continue;

                string nestedPath = pathElement.GetString() ?? "";
                if (!IsSafeArchivePath(nestedPath) || !visitedPaths.Add(nestedPath))
                    continue;

                ZipArchiveEntry? nestedEntry = archive.GetEntry(nestedPath);
                if (nestedEntry == null ||
                    nestedEntry.Length <= 0 ||
                    nestedEntry.Length > MaximumEmbeddedJarSize)
                    continue;

                try
                {
                    using Stream nestedStream = nestedEntry.Open();
                    using MemoryStream nestedBytes =
                        new MemoryStream(checked((int)nestedEntry.Length));
                    nestedStream.CopyTo(nestedBytes);
                    nestedBytes.Position = 0;

                    using ZipArchive nestedArchive =
                        new ZipArchive(nestedBytes, ZipArchiveMode.Read, false);

                    ModJarMetadata nestedMetadata = ResolveManifestVersion(
                        ReadModMetadata(nestedArchive), nestedArchive);
                    if (nestedMetadata.Mods.Count > 0)
                        destination.Add(nestedMetadata);

                    ReadEmbeddedModMetadata(
                        nestedArchive,
                        destination,
                        visitedPaths,
                        depth + 1);
                }
                catch (Exception ex) when (
                    ex is IOException ||
                    ex is InvalidDataException ||
                    ex is UnauthorizedAccessException ||
                    ex is JsonException ||
                    ex is FormatException ||
                    ex is NotSupportedException ||
                    ex is OverflowException)
                {
                    // A malformed optional embedded archive must not make its parent
                    // JAR appear corrupt or prevent the rest of the scan from running.
                }
            }
        }

        private static bool IsSafeArchivePath(string path)
        {
            if (string.IsNullOrWhiteSpace(path) ||
                path.StartsWith("/", StringComparison.Ordinal) ||
                path.Contains('\\') ||
                path.Contains(':'))
                return false;

            return !path.Split('/').Any(segment =>
                segment.Length == 0 || segment == "." || segment == "..");
        }

        private static ModJarMetadata ResolveManifestVersion(
            ModJarMetadata metadata,
            ZipArchive archive)
        {
            if (metadata.Mods.Count == 0)
                return metadata;

            ZipArchiveEntry? manifestEntry = archive.GetEntry("META-INF/MANIFEST.MF");
            if (manifestEntry == null)
                return metadata;

            string implementationVersion = "";
            using (Stream stream = manifestEntry.Open())
            using (StreamReader reader = new StreamReader(stream))
            {
                string? line;
                while ((line = reader.ReadLine()) != null)
                {
                    if (line.StartsWith("Implementation-Version:", StringComparison.OrdinalIgnoreCase))
                    {
                        implementationVersion = line.Substring(
                            "Implementation-Version:".Length).Trim();
                        break;
                    }
                }
            }

            if (string.IsNullOrWhiteSpace(implementationVersion))
                return metadata;

            const string jarVersionPlaceholder = "${file.jarVersion}";
            ModDeclarationMetadata[] declarations = metadata.Mods
                .Select(declaration => new ModDeclarationMetadata
                {
                    ModId = declaration.ModId,
                    ModVersion = string.Equals(
                        declaration.ModVersion,
                        jarVersionPlaceholder,
                        StringComparison.OrdinalIgnoreCase)
                            ? implementationVersion
                            : declaration.ModVersion,
                    Dependencies = declaration.Dependencies
                })
                .ToArray();

            return new ModJarMetadata
            {
                Format = metadata.Format,
                Mods = declarations
            };
        }

        private static ModJarMetadata ReadModMetadata(ZipArchive archive)
        {
            ZipArchiveEntry? fabric = archive.GetEntry("fabric.mod.json");
            if (fabric != null)
            {
                using JsonDocument document = JsonDocument.Parse(ReadEntry(fabric));
                return ModDependencyMetadataReader.ReadFabric(document.RootElement);
            }

            ZipArchiveEntry? quilt = archive.GetEntry("quilt.mod.json");
            if (quilt != null)
            {
                using JsonDocument document = JsonDocument.Parse(ReadEntry(quilt));
                return ModDependencyMetadataReader.ReadQuilt(document.RootElement);
            }

            ZipArchiveEntry? neoForge = archive.GetEntry("META-INF/neoforge.mods.toml");
            if (neoForge != null)
                return ForgeModDependencyMetadataReader.ReadNeoForge(ReadEntry(neoForge));

            ZipArchiveEntry? forge = archive.GetEntry("META-INF/mods.toml");
            if (forge != null)
                return ForgeModDependencyMetadataReader.ReadForge(ReadEntry(forge));

            return new ModJarMetadata();
        }

        private static string ReadEntry(ZipArchiveEntry entry)
        {
            if (entry.Length > 1024 * 1024)
                throw new InvalidDataException("Mod metadata exceeds the 1 MiB safety limit.");

            using Stream stream = entry.Open();
            using StreamReader reader = new StreamReader(stream);
            return reader.ReadToEnd();
        }
    }
}