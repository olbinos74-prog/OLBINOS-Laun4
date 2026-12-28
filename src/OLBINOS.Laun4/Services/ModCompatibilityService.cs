using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace OLBINOS.Laun4.Services
{
    public enum ModCompatibilityStatus
    {
        Compatible,
        Incompatible,
        Unknown
    }

    public sealed class ModCompatibilityResult
    {
        public ModCompatibilityStatus Status { get; init; }
        public string DetectedLoader { get; init; } = "";
        public string MinecraftRequirement { get; init; } = "";
    }

    /// <summary>
    /// Performs conservative, metadata-based checks before a JAR is copied into an instance.
    /// Missing or unsupported metadata is reported as unknown rather than treated as compatible.
    /// </summary>
    public static class ModCompatibilityService
    {
        public static ModCompatibilityResult Check(
            string jarPath,
            string minecraftVersion,
            string instanceLoader)
        {
            try
            {
                using ZipArchive archive = ZipFile.OpenRead(jarPath);

                ZipArchiveEntry? fabric = archive.GetEntry("fabric.mod.json");
                ZipArchiveEntry? quilt = archive.GetEntry("quilt.mod.json");
                ZipArchiveEntry? neoForge = archive.GetEntry("META-INF/neoforge.mods.toml");
                ZipArchiveEntry? forge = archive.GetEntry("META-INF/mods.toml");

                string detectedLoader;
                string minecraftRequirement = "";

                if (neoForge != null)
                {
                    detectedLoader = "NeoForge";
                    minecraftRequirement = ReadTomlMinecraftRequirement(neoForge);
                }
                else if (forge != null)
                {
                    detectedLoader = "Forge";
                    minecraftRequirement = ReadTomlMinecraftRequirement(forge);
                }
                else if (fabric != null)
                {
                    detectedLoader = "Fabric";
                    minecraftRequirement = ReadFabricMinecraftRequirement(fabric);
                }
                else if (quilt != null)
                {
                    detectedLoader = "Quilt";
                    minecraftRequirement = ReadQuiltMinecraftRequirement(quilt);
                }
                else
                {
                    return Unknown();
                }

                ModCompatibilityStatus? loaderStatus =
                    CheckLoader(detectedLoader, instanceLoader);
                if (loaderStatus == ModCompatibilityStatus.Incompatible)
                {
                    return new ModCompatibilityResult
                    {
                        Status = ModCompatibilityStatus.Incompatible,
                        DetectedLoader = detectedLoader,
                        MinecraftRequirement = minecraftRequirement
                    };
                }

                if (loaderStatus == null)
                    return new ModCompatibilityResult
                    {
                        Status = ModCompatibilityStatus.Unknown,
                        DetectedLoader = detectedLoader,
                        MinecraftRequirement = minecraftRequirement
                    };

                if (string.IsNullOrWhiteSpace(minecraftRequirement))
                    return new ModCompatibilityResult
                    {
                        Status = ModCompatibilityStatus.Unknown,
                        DetectedLoader = detectedLoader
                    };

                bool? versionMatches =
                    IsMinecraftVersionCompatible(minecraftVersion, minecraftRequirement);

                return new ModCompatibilityResult
                {
                    Status = versionMatches == true
                        ? ModCompatibilityStatus.Compatible
                        : versionMatches == false
                            ? ModCompatibilityStatus.Incompatible
                            : ModCompatibilityStatus.Unknown,
                    DetectedLoader = detectedLoader,
                    MinecraftRequirement = minecraftRequirement
                };
            }
            catch (Exception ex) when (
                ex is IOException ||
                ex is InvalidDataException ||
                ex is JsonException ||
                ex is UnauthorizedAccessException)
            {
                return Unknown();
            }
        }

        private static ModCompatibilityResult Unknown() =>
            new ModCompatibilityResult { Status = ModCompatibilityStatus.Unknown };

        private static ModCompatibilityStatus? CheckLoader(
            string detectedLoader,
            string instanceLoader)
        {
            string target = (instanceLoader ?? "").Trim();
            if (target.Equals(detectedLoader, StringComparison.OrdinalIgnoreCase))
                return ModCompatibilityStatus.Compatible;

            // Quilt can load many Fabric mods, but not every Fabric mod is compatible.
            if (detectedLoader == "Fabric" &&
                target.Equals("Quilt", StringComparison.OrdinalIgnoreCase))
                return null;

            return ModCompatibilityStatus.Incompatible;
        }

        private static string ReadFabricMinecraftRequirement(ZipArchiveEntry entry)
        {
            using JsonDocument document = JsonDocument.Parse(ReadEntry(entry));
            if (document.RootElement.TryGetProperty("depends", out JsonElement depends) &&
                depends.ValueKind == JsonValueKind.Object &&
                depends.TryGetProperty("minecraft", out JsonElement minecraft) &&
                minecraft.ValueKind == JsonValueKind.String)
                return minecraft.GetString() ?? "";

            return "";
        }

        private static string ReadQuiltMinecraftRequirement(ZipArchiveEntry entry)
        {
            using JsonDocument document = JsonDocument.Parse(ReadEntry(entry));
            if (!document.RootElement.TryGetProperty("quilt_loader", out JsonElement loader) ||
                !loader.TryGetProperty("depends", out JsonElement depends) ||
                depends.ValueKind != JsonValueKind.Array)
                return "";

            foreach (JsonElement dependency in depends.EnumerateArray())
            {
                if (dependency.TryGetProperty("id", out JsonElement id) &&
                    id.GetString() == "minecraft" &&
                    dependency.TryGetProperty("versions", out JsonElement versions) &&
                    versions.ValueKind == JsonValueKind.String)
                    return versions.GetString() ?? "";
            }

            return "";
        }

        private static string ReadTomlMinecraftRequirement(ZipArchiveEntry entry)
        {
            string content = ReadEntry(entry);
            string[] sections = Regex.Split(
                content, @"(?m)^\s*\[\[dependencies\.[^\]]+\]\]\s*$");

            foreach (string section in sections)
            {
                Match modId = Regex.Match(
                    section, @"(?m)^\s*modId\s*=\s*[""']minecraft[""']\s*$");
                if (!modId.Success)
                    continue;

                Match range = Regex.Match(
                    section, @"(?m)^\s*versionRange\s*=\s*[""']([^""']+)[""']");
                if (range.Success)
                    return range.Groups[1].Value;
            }

            return "";
        }

        private static string ReadEntry(ZipArchiveEntry entry)
        {
            if (entry.Length > 1024 * 1024)
                throw new InvalidDataException("Mod metadata is unexpectedly large.");

            using Stream stream = entry.Open();
            using StreamReader reader = new StreamReader(stream);
            return reader.ReadToEnd();
        }

        private static bool? IsMinecraftVersionCompatible(
            string installedVersion,
            string requirement)
        {
            if (string.IsNullOrWhiteSpace(installedVersion) ||
                string.IsNullOrWhiteSpace(requirement))
                return null;

            string range = requirement.Trim();

            // Maven-style ranges used by Forge and NeoForge, e.g. [1.20.1,1.21).
            if (range.Length >= 2 &&
                (range[0] == '[' || range[0] == '(') &&
                (range[^1] == ']' || range[^1] == ')'))
            {
                string inner = range[1..^1];
                string[] bounds = inner.Split(',');
                if (bounds.Length == 1)
                    return CompareNumericVersions(installedVersion, bounds[0].Trim()) == 0;
                if (bounds.Length != 2)
                    return null;

                if (!string.IsNullOrWhiteSpace(bounds[0]))
                {
                    int lower = CompareNumericVersions(installedVersion, bounds[0].Trim());
                    if (lower < 0 || (lower == 0 && range[0] == '('))
                        return false;
                }

                if (!string.IsNullOrWhiteSpace(bounds[1]))
                {
                    int upper = CompareNumericVersions(installedVersion, bounds[1].Trim());
                    if (upper > 0 || (upper == 0 && range[^1] == ')'))
                        return false;
                }

                return true;
            }

            // Simple exact versions and single comparator constraints used in Fabric metadata.
            Match comparator = Regex.Match(
                range, @"^(>=|>|<=|<|=)?\s*(\d+(?:\.\d+){1,3})$");
            if (!comparator.Success)
                return null;

            int comparison = CompareNumericVersions(
                installedVersion, comparator.Groups[2].Value);
            return comparator.Groups[1].Value switch
            {
                ">=" => comparison >= 0,
                ">" => comparison > 0,
                "<=" => comparison <= 0,
                "<" => comparison < 0,
                _ => comparison == 0
            };
        }

        private static int CompareNumericVersions(string left, string right)
        {
            int[] a = ParseVersion(left);
            int[] b = ParseVersion(right);
            if (a.Length == 0 || b.Length == 0)
                throw new FormatException("Unsupported Minecraft version format.");

            for (int i = 0; i < Math.Max(a.Length, b.Length); i++)
            {
                int av = i < a.Length ? a[i] : 0;
                int bv = i < b.Length ? b[i] : 0;
                if (av != bv)
                    return av.CompareTo(bv);
            }

            return 0;
        }

        private static int[] ParseVersion(string value)
        {
            Match match = Regex.Match(value.Trim(), @"^(\d+(?:\.\d+){1,3})");
            if (!match.Success)
                return Array.Empty<int>();

            return match.Value.Split('.')
                .Select(part => int.TryParse(part, out int number) ? number : -1)
                .ToArray();
        }
    }
}
