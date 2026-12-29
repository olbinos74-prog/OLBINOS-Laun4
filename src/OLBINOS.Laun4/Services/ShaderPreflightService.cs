using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;

namespace OLBINOS.Laun4.Services
{
    public enum ShaderPackIssue
    {
        None,
        InvalidArchive,
        MissingShadersDirectory
    }

    public sealed class ShaderPackEntry
    {
        public string FilePath { get; init; } = "";
        public string DisplayName { get; init; } = "";
        public ShaderPackIssue Issue { get; init; }
        public string Details { get; init; } = "";
    }

    public sealed class ShaderPreflightReport
    {
        public IReadOnlyList<ShaderPackEntry> ShaderPacks { get; init; } =
            Array.Empty<ShaderPackEntry>();

        public IReadOnlyList<string> DetectedLoaders { get; init; } =
            Array.Empty<string>();

        public bool HasShaderPacks => ShaderPacks.Count > 0;
        public bool HasDetectedLoader => DetectedLoaders.Count > 0;
        public int InvalidArchiveCount =>
            ShaderPacks.Count(pack => pack.Issue == ShaderPackIssue.InvalidArchive);
        public int InvalidStructureCount =>
            ShaderPacks.Count(pack => pack.Issue == ShaderPackIssue.MissingShadersDirectory);
        public bool LoaderMissing => HasShaderPacks && !HasDetectedLoader;
    }

    /// <summary>
    /// Performs a read-only check of shader pack ZIP files and known shader loaders.
    /// It never installs, removes, renames, or disables files.
    /// </summary>
    public static class ShaderPreflightService
    {
        private static readonly IReadOnlyDictionary<string, string> KnownLoaders =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["iris"] = "Iris",
                ["oculus"] = "Oculus",
                ["optifine"] = "OptiFine"
            };

        public static ShaderPreflightReport Scan(
            string shaderpacksDirectory,
            IEnumerable<string>? installedModIds = null,
            string launchVersion = "")
        {
            if (string.IsNullOrWhiteSpace(shaderpacksDirectory))
                throw new ArgumentException(
                    "A shader packs directory is required.",
                    nameof(shaderpacksDirectory));

            List<string> detectedLoaders = DetectLoaders(installedModIds, launchVersion);

            if (!Directory.Exists(shaderpacksDirectory))
            {
                return new ShaderPreflightReport
                {
                    DetectedLoaders = detectedLoaders
                };
            }

            string[] files = Directory.GetFiles(
                    shaderpacksDirectory,
                    "*",
                    SearchOption.TopDirectoryOnly)
                .Where(path => path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
                .ToArray();

            List<ShaderPackEntry> packs = files
                .Select(ScanShaderPack)
                .ToList();

            return new ShaderPreflightReport
            {
                ShaderPacks = packs,
                DetectedLoaders = detectedLoaders
            };
        }

        private static List<string> DetectLoaders(
            IEnumerable<string>? installedModIds,
            string launchVersion)
        {
            HashSet<string> detected = new HashSet<string>(
                StringComparer.OrdinalIgnoreCase);

            foreach (string modId in installedModIds ?? Array.Empty<string>())
            {
                if (KnownLoaders.TryGetValue(modId?.Trim() ?? "", out string? loader))
                    detected.Add(loader);
            }

            // OptiFine can be installed as a version profile rather than a regular mod JAR.
            if (!string.IsNullOrWhiteSpace(launchVersion) &&
                launchVersion.IndexOf("optifine", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                detected.Add("OptiFine");
            }

            return detected.OrderBy(name => name, StringComparer.OrdinalIgnoreCase).ToList();
        }

        private static ShaderPackEntry ScanShaderPack(string path)
        {
            string displayName = Path.GetFileName(path);

            try
            {
                using ZipArchive archive = ZipFile.OpenRead(path);

                bool hasShaderFiles = archive.Entries.Any(entry =>
                {
                    string entryName = entry.FullName.Replace('\\', '/');
                    return entryName.StartsWith("shaders/", StringComparison.OrdinalIgnoreCase) &&
                        !entryName.EndsWith("/", StringComparison.Ordinal);
                });

                if (!hasShaderFiles)
                {
                    return new ShaderPackEntry
                    {
                        FilePath = path,
                        DisplayName = displayName,
                        Issue = ShaderPackIssue.MissingShadersDirectory,
                        Details = "The ZIP archive does not contain shader files in a root-level shaders/ directory."
                    };
                }

                return new ShaderPackEntry
                {
                    FilePath = path,
                    DisplayName = displayName,
                    Issue = ShaderPackIssue.None,
                    Details = "A root-level shaders/ directory was found."
                };
            }
            catch (Exception ex) when (
                ex is IOException ||
                ex is InvalidDataException ||
                ex is UnauthorizedAccessException ||
                ex is NotSupportedException)
            {
                return new ShaderPackEntry
                {
                    FilePath = path,
                    DisplayName = displayName,
                    Issue = ShaderPackIssue.InvalidArchive,
                    Details = "The ZIP archive could not be read: " + ex.Message
                };
            }
        }
    }
}