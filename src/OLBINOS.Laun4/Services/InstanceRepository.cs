using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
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