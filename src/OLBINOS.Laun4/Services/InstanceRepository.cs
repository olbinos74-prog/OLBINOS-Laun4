using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using OLBINOS.Laun4.Models;

namespace OLBINOS.Laun4.Services
{
    /// <summary>
    /// Reads the local OLBINOS instance catalogue.
    /// This service only discovers metadata; it never changes or deletes instance files.
    /// </summary>
    public static class InstanceRepository
    {
        public static List<InstalledMinecraftInstance> LoadAll(string instancesDirectory)
        {
            var instances = new List<InstalledMinecraftInstance>();

            if (string.IsNullOrWhiteSpace(instancesDirectory) ||
                !Directory.Exists(instancesDirectory))
                return instances;

            string[] directories;
            try
            {
                directories = Directory.GetDirectories(instancesDirectory);
            }
            catch (IOException)
            {
                return instances;
            }
            catch (UnauthorizedAccessException)
            {
                return instances;
            }

            var knownIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (string directory in directories)
            {
                string metadataPath = Path.Combine(directory, "instance.json");
                if (!File.Exists(metadataPath))
                    continue;

                try
                {
                    using JsonDocument metadata =
                        JsonDocument.Parse(File.ReadAllText(metadataPath));
                    JsonElement root = metadata.RootElement;
                    if (root.ValueKind != JsonValueKind.Object)
                        continue;

                    string id = ReadString(root, "Id");
                    string name = ReadString(root, "Name");
                    string version = ReadString(root, "MinecraftVersion");
                    string loader = ReadString(root, "Loader");
                    string loaderVersion = ReadString(root, "LoaderVersion");
                    string launchVersion = ReadString(root, "LaunchVersion");
                    string gameDirectory = ReadString(root, "GameDirectory");

                    if (string.IsNullOrWhiteSpace(id))
                        id = Path.GetFileName(directory);
                    if (!knownIds.Add(id))
                        continue;
                    if (string.IsNullOrWhiteSpace(version))
                        version = name;
                    if (string.IsNullOrWhiteSpace(name))
                        name = version;
                    if (string.IsNullOrWhiteSpace(loader))
                        loader = "Vanilla";

                    if (string.IsNullOrWhiteSpace(gameDirectory))
                    {
                        gameDirectory = Path.Combine(directory, ".minecraft");
                    }
                    else
                    {
                        try
                        {
                            gameDirectory = Path.GetFullPath(gameDirectory, directory);
                        }
                        catch (ArgumentException)
                        {
                            // Ignore an invalid game path without hiding other instances.
                            continue;
                        }
                        catch (NotSupportedException)
                        {
                            // Ignore an invalid game path without hiding other instances.
                            continue;
                        }
                        catch (PathTooLongException)
                        {
                            // Ignore an invalid game path without hiding other instances.
                            continue;
                        }
                    }

                    string iconPath = Directory.GetFiles(directory, "instance-icon.*")
                        .FirstOrDefault() ?? "";
                    string shortId = id.Length > 6 ? id[..6] : id;

                    instances.Add(new InstalledMinecraftInstance
                    {
                        Id = id,
                        Directory = directory,
                        Name = name,
                        MinecraftVersion = version,
                        Loader = loader,
                        LoaderVersion = loaderVersion,
                        LaunchVersion = string.IsNullOrWhiteSpace(launchVersion)
                            ? version : launchVersion,
                        GameDirectory = gameDirectory,
                        IconPath = iconPath,
                        DisplayName = $"{name}  ·  {shortId}"
                    });
                }
                catch (JsonException)
                {
                    // Ignore a malformed instance record without hiding other instances.
                }
                catch (IOException)
                {
                    // Ignore a record that is temporarily unavailable.
                }
                catch (UnauthorizedAccessException)
                {
                    // Ignore folders the current user cannot read.
                }
            }

            instances.Sort((a, b) =>
                StringComparer.CurrentCultureIgnoreCase.Compare(
                    a.DisplayName, b.DisplayName));

            return instances;
        }

        public static void SaveLoaderUpdate(
            string instanceDirectory,
            string loader,
            string loaderVersion,
            string launchVersion)
        {
            if (string.IsNullOrWhiteSpace(instanceDirectory))
                throw new ArgumentException(
                    "Instance directory is required.", nameof(instanceDirectory));

            if (string.IsNullOrWhiteSpace(loader))
                throw new ArgumentException(
                    "Loader is required.", nameof(loader));

            if (!string.Equals(loader, "Vanilla", StringComparison.OrdinalIgnoreCase) &&
                string.IsNullOrWhiteSpace(loaderVersion))
                throw new ArgumentException(
                    "Loader version is required for non-Vanilla loaders.", nameof(loaderVersion));

            if (string.IsNullOrWhiteSpace(launchVersion))
                throw new ArgumentException(
                    "Launch version is required.", nameof(launchVersion));

            string metadataPath = Path.Combine(instanceDirectory, "instance.json");
            if (!File.Exists(metadataPath))
                throw new FileNotFoundException(
                    "Instance metadata was not found.", metadataPath);

            JsonObject metadata = JsonNode.Parse(File.ReadAllText(metadataPath))
                as JsonObject
                ?? throw new InvalidDataException(
                    "Instance metadata must contain a JSON object.");

            string loaderKey = metadata.Select(pair => pair.Key)
                .FirstOrDefault(key => string.Equals(
                    key, "Loader", StringComparison.OrdinalIgnoreCase))
                ?? "Loader";
            string loaderVersionKey = metadata.Select(pair => pair.Key)
                .FirstOrDefault(key => string.Equals(
                    key, "LoaderVersion", StringComparison.OrdinalIgnoreCase))
                ?? "LoaderVersion";
            string launchVersionKey = metadata.Select(pair => pair.Key)
                .FirstOrDefault(key => string.Equals(
                    key, "LaunchVersion", StringComparison.OrdinalIgnoreCase))
                ?? "LaunchVersion";

            metadata[loaderKey] = loader;
            metadata[loaderVersionKey] = loaderVersion;
            metadata[launchVersionKey] = launchVersion;

            string temporaryPath = metadataPath + "." +
                Guid.NewGuid().ToString("N") + ".tmp";

            try
            {
                File.WriteAllText(
                    temporaryPath,
                    JsonSerializer.Serialize(
                        metadata,
                        new JsonSerializerOptions { WriteIndented = true }));

                // Replace the metadata only after the complete new file is written.
                // All unrelated instance properties are retained.
                File.Move(temporaryPath, metadataPath, true);
            }
            finally
            {
                if (File.Exists(temporaryPath))
                    File.Delete(temporaryPath);
            }
        }

        private static string ReadString(JsonElement root, string propertyName)
        {
            foreach (JsonProperty property in root.EnumerateObject())
            {
                if (string.Equals(property.Name, propertyName,
                    StringComparison.OrdinalIgnoreCase) &&
                    property.Value.ValueKind == JsonValueKind.String)
                    return property.Value.GetString() ?? "";
            }

            return "";
        }
    }
}