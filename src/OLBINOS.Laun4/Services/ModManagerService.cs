using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;

namespace OLBINOS.Laun4.Services
{
    public sealed class ModFileInfo
    {
        public string FilePath { get; init; } = "";
        public string DisplayName { get; init; } = "";
        public string Version { get; init; } = "";
        public string Loader { get; init; } = "";
        public bool IsEnabled { get; init; }
    }

    public static class ModManagerService
    {
        public static List<ModFileInfo> GetMods(string modsDirectory)
        {
            if (!Directory.Exists(modsDirectory))
                return new List<ModFileInfo>();

            return Directory.EnumerateFiles(modsDirectory, "*", SearchOption.TopDirectoryOnly)
                .Where(path => path.EndsWith(".jar", StringComparison.OrdinalIgnoreCase) ||
                    path.EndsWith(".jar.disabled", StringComparison.OrdinalIgnoreCase))
                .Select(ReadMod)
                .OrderBy(mod => mod.DisplayName, StringComparer.CurrentCultureIgnoreCase)
                .ToList();
        }

        public static void SetEnabled(string filePath, bool enabled)
        {
            string fullPath = Path.GetFullPath(filePath);
            bool currentlyEnabled = fullPath.EndsWith(".jar", StringComparison.OrdinalIgnoreCase);
            if (currentlyEnabled == enabled)
                return;

            string destination = enabled
                ? fullPath[..^".disabled".Length]
                : fullPath + ".disabled";

            if (!File.Exists(fullPath))
                throw new FileNotFoundException("The mod file was not found.", fullPath);
            if (File.Exists(destination))
                throw new IOException("A mod file with the target name already exists.");

            File.Move(fullPath, destination);
        }

        public static void DeleteMod(string filePath, string modsDirectory)
        {
            // Restrict deletion to top-level JAR files in the selected instance's mods folder.
            string root = Path.GetFullPath(modsDirectory)
                .TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            string fullPath = Path.GetFullPath(filePath);
            string? parent = Path.GetDirectoryName(fullPath);

            if (string.IsNullOrEmpty(parent) ||
                !parent.TrimEnd(Path.DirectorySeparatorChar)
                    .Equals(root.TrimEnd(Path.DirectorySeparatorChar),
                        StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("The mod file is outside the selected mods folder.");

            if (!fullPath.EndsWith(".jar", StringComparison.OrdinalIgnoreCase) &&
                !fullPath.EndsWith(".jar.disabled", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("The selected file is not a managed JAR mod.");

            if (!File.Exists(fullPath))
                throw new FileNotFoundException("The mod file was not found.", fullPath);

            if ((File.GetAttributes(fullPath) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("Symbolic links cannot be deleted as mods.");

            File.Delete(fullPath);
        }

        private static ModFileInfo ReadMod(string path)
        {
            bool enabled = path.EndsWith(".jar", StringComparison.OrdinalIgnoreCase);
            string jarPath = enabled ? path : path[..^".disabled".Length];
            string fallbackName = Path.GetFileNameWithoutExtension(jarPath);
            string name = fallbackName;
            string version = "—";
            string loader = "Unknown";

            try
            {
                using ZipArchive archive = ZipFile.OpenRead(jarPath);
                ZipArchiveEntry? fabric = archive.GetEntry("fabric.mod.json");
                ZipArchiveEntry? quilt = archive.GetEntry("quilt.mod.json");
                ZipArchiveEntry? neoForge = archive.GetEntry("META-INF/neoforge.mods.toml");
                ZipArchiveEntry? forge = archive.GetEntry("META-INF/mods.toml");

                if (fabric != null)
                {
                    loader = "Fabric";
                    using JsonDocument doc = JsonDocument.Parse(ReadEntry(fabric));
                    name = GetJsonString(doc.RootElement, "name", fallbackName);
                    version = GetJsonString(doc.RootElement, "version", version);
                }
                else if (quilt != null)
                {
                    loader = "Quilt";
                    using JsonDocument doc = JsonDocument.Parse(ReadEntry(quilt));
                    if (doc.RootElement.TryGetProperty("quilt_loader", out JsonElement root))
                    {
                        name = GetJsonString(root, "name", fallbackName);
                        version = GetJsonString(root, "version", version);
                    }
                }
                else if (neoForge != null || forge != null)
                {
                    loader = neoForge != null ? "NeoForge" : "Forge";
                    string metadata = ReadEntry(neoForge ?? forge!);
                    name = ReadTomlValue(metadata, "displayName")
                        ?? ReadTomlValue(metadata, "modId")
                        ?? fallbackName;
                    version = ReadTomlValue(metadata, "version") ?? version;
                }
            }
            catch (Exception ex) when (ex is IOException || ex is InvalidDataException ||
                ex is JsonException || ex is UnauthorizedAccessException)
            {
                // Keep the filename as a useful fallback for unsupported JAR metadata.
            }

            return new ModFileInfo
            {
                FilePath = path,
                DisplayName = string.IsNullOrWhiteSpace(name) ? fallbackName : name,
                Version = version,
                Loader = loader,
                IsEnabled = enabled
            };
        }

        private static string ReadEntry(ZipArchiveEntry entry)
        {
            using Stream stream = entry.Open();
            using StreamReader reader = new StreamReader(stream);
            return reader.ReadToEnd();
        }

        private static string GetJsonString(JsonElement element, string property, string fallback)
        {
            return element.ValueKind == JsonValueKind.Object &&
                element.TryGetProperty(property, out JsonElement value) &&
                value.ValueKind == JsonValueKind.String
                    ? value.GetString() ?? fallback
                    : fallback;
        }

        private static string? ReadTomlValue(string text, string key)
        {
            foreach (string line in text.Split('\n'))
            {
                string trimmed = line.Trim();
                if (!trimmed.StartsWith(key, StringComparison.OrdinalIgnoreCase))
                    continue;

                int separator = trimmed.IndexOf('=');
                if (separator < 0)
                    continue;

                return trimmed[(separator + 1)..].Trim().Trim('"').Trim('\'');
            }

            return null;
        }
    }
}
