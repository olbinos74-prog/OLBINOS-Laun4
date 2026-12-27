using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;

namespace OLBINOS.Laun4.Services
{
    public sealed class PrismImportCandidate
    {
        public string Name { get; init; } = "";
        public string MinecraftVersion { get; init; } = "";
        public string Loader { get; init; } = "Vanilla";
        public string LoaderVersion { get; init; } = "";
        public string GameDirectory { get; init; } = "";
    }

    public static class PrismInstanceImportService
    {
        public static List<PrismImportCandidate> FindInstances(string selectedPath)
        {
            string selected = Path.GetFullPath(selectedPath);
            var candidates = new List<PrismImportCandidate>();

            // Accept the Prism data root, its instances directory, one
            // particular instance, or that instance's minecraft subfolder.
            string instanceRoot = selected;
            if (!File.Exists(Path.Combine(instanceRoot, "instance.cfg")) ||
                !File.Exists(Path.Combine(instanceRoot, "mmc-pack.json")))
            {
                string? parent = Directory.GetParent(selected)?.FullName;
                if (!string.IsNullOrEmpty(parent) &&
                    File.Exists(Path.Combine(parent, "instance.cfg")) &&
                    File.Exists(Path.Combine(parent, "mmc-pack.json")))
                    instanceRoot = parent;
            }

            string instancesPath = Path.Combine(selected, "instances");
            IEnumerable<string> instanceDirectories;
            if (Directory.Exists(instancesPath))
                instanceDirectories = Directory.GetDirectories(instancesPath);
            else if (Path.GetFileName(selected).Equals("instances", StringComparison.OrdinalIgnoreCase))
                instanceDirectories = Directory.GetDirectories(selected);
            else if (File.Exists(Path.Combine(instanceRoot, "instance.cfg")) &&
                     File.Exists(Path.Combine(instanceRoot, "mmc-pack.json")))
                instanceDirectories = new[] { instanceRoot };
            else
                return candidates;

            foreach (string instanceDirectory in instanceDirectories)
            {
                string configPath = Path.Combine(instanceDirectory, "instance.cfg");
                string packPath = Path.Combine(instanceDirectory, "mmc-pack.json");
                if (!File.Exists(configPath) || !File.Exists(packPath))
                    continue;

                string gameDirectory = new[] {
                    Path.Combine(instanceDirectory, ".minecraft"),
                    Path.Combine(instanceDirectory, "minecraft")
                }.FirstOrDefault(Directory.Exists) ?? "";

                if (string.IsNullOrEmpty(gameDirectory))
                {
                    // Some custom Prism instances keep the game files at the
                    // instance root rather than in a nested game directory.
                    if (Directory.Exists(Path.Combine(instanceDirectory, "mods")) ||
                        Directory.Exists(Path.Combine(instanceDirectory, "config")) ||
                        Directory.Exists(Path.Combine(instanceDirectory, "saves")))
                        gameDirectory = instanceDirectory;
                    else
                        continue;
                }

                string config = File.ReadAllText(configPath);
                string name = ReadConfigValue(config, "name");
                if (string.IsNullOrWhiteSpace(name))
                    name = Path.GetFileName(instanceDirectory);

                string mcVersion = "";
                string loader = "Vanilla";
                string loaderVersion = "";
                using (JsonDocument pack = JsonDocument.Parse(File.ReadAllText(packPath)))
                {
                    if (!pack.RootElement.TryGetProperty("components", out JsonElement components) ||
                        components.ValueKind != JsonValueKind.Array)
                        continue;

                    foreach (JsonElement component in components.EnumerateArray())
                    {
                        string uid = ReadJson(component, "uid");
                        string version = ReadJson(component, "version");
                        if (uid == "net.minecraft")
                            mcVersion = version;
                        else if (uid.Contains("fabric-loader", StringComparison.OrdinalIgnoreCase))
                        {
                            loader = "Fabric";
                            loaderVersion = version;
                        }
                        else if (uid.Contains("forge", StringComparison.OrdinalIgnoreCase) &&
                                 !uid.Contains("neoforge", StringComparison.OrdinalIgnoreCase))
                        {
                            loader = "Forge";
                            loaderVersion = version;
                        }
                        else if (uid.Contains("neoforged", StringComparison.OrdinalIgnoreCase))
                        {
                            loader = "NeoForge";
                            loaderVersion = version;
                        }
                        else if (uid.Contains("quilt-loader", StringComparison.OrdinalIgnoreCase))
                        {
                            loader = "Quilt";
                            loaderVersion = version;
                        }
                    }
                }

                if (string.IsNullOrWhiteSpace(mcVersion))
                    continue;

                candidates.Add(new PrismImportCandidate
                {
                    Name = name,
                    MinecraftVersion = mcVersion,
                    Loader = loader,
                    LoaderVersion = loaderVersion,
                    GameDirectory = gameDirectory
                });
            }

            return candidates;
        }

        public static Task CopyGameDataAsync(string source, string destination)
        {
            string sourceRoot = Path.GetFullPath(source);
            string destinationRoot = Path.GetFullPath(destination);
            if (destinationRoot.StartsWith(sourceRoot + Path.DirectorySeparatorChar,
                    StringComparison.OrdinalIgnoreCase) ||
                string.Equals(sourceRoot, destinationRoot, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Import destination must be separate from the source instance.");

            return Task.Run(() =>
            {
                Directory.CreateDirectory(destinationRoot);
                CopyDirectory(sourceRoot, destinationRoot, isRoot: true);
            });
        }

        private static void CopyDirectory(string source, string destination, bool isRoot)
        {
            var sourceInfo = new DirectoryInfo(source);
            if ((sourceInfo.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("Symbolic links and junctions are not copied from imported instances.");

            Directory.CreateDirectory(destination);
            foreach (string directory in Directory.GetDirectories(source))
            {
                string name = Path.GetFileName(directory);
                if (isRoot && (name.Equals("versions", StringComparison.OrdinalIgnoreCase) ||
                               name.Equals("libraries", StringComparison.OrdinalIgnoreCase) ||
                               name.Equals("assets", StringComparison.OrdinalIgnoreCase)))
                    continue;

                var info = new DirectoryInfo(directory);
                if ((info.Attributes & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidDataException("The source instance contains a symbolic link or junction: " + directory);

                CopyDirectory(directory, Path.Combine(destination, name), isRoot: false);
            }

            foreach (string file in Directory.GetFiles(source))
            {
                var info = new FileInfo(file);
                if ((info.Attributes & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidDataException("The source instance contains a symbolic link: " + file);

                string name = Path.GetFileName(file);
                if (name.EndsWith(".download", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("mmc-pack.json", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("instance.cfg", StringComparison.OrdinalIgnoreCase))
                    continue;
                File.Copy(file, Path.Combine(destination, name), overwrite: false);
            }
        }

        private static string ReadConfigValue(string config, string key)
        {
            foreach (string line in config.Split(new[] { '\\r', '\\n' },
                         StringSplitOptions.RemoveEmptyEntries))
            {
                int separator = line.IndexOf('=');
                if (separator <= 0 ||
                    !line[..separator].Trim().Equals(key, StringComparison.OrdinalIgnoreCase))
                    continue;
                return line[(separator + 1)..].Trim().Trim('"');
            }
            return "";
        }

        private static string ReadJson(JsonElement element, string property)
        {
            return element.TryGetProperty(property, out JsonElement value) &&
                   value.ValueKind == JsonValueKind.String
                ? value.GetString() ?? ""
                : "";
        }
    }
}
