using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using OLBINOS.Laun4.Models;

namespace OLBINOS.Laun4.Services
{
    /// <summary>
    /// Persists the user's server list separately from Minecraft instances.
    /// </summary>
    public static class ServerRepository
    {
        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            WriteIndented = true
        };

        public static List<MinecraftServer> LoadAll(string filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
                return new List<MinecraftServer>();

            try
            {
                return JsonSerializer.Deserialize<List<MinecraftServer>>(
                    File.ReadAllText(filePath), JsonOptions)
                    ?.Where(server => server != null &&
                        !string.IsNullOrWhiteSpace(server.Id) &&
                        !string.IsNullOrWhiteSpace(server.Name) &&
                        !string.IsNullOrWhiteSpace(server.Address) &&
                        server.Port is >= 1 and <= 65535)
                    .ToList() ?? new List<MinecraftServer>();
            }
            catch (JsonException)
            {
                return new List<MinecraftServer>();
            }
            catch (IOException)
            {
                return new List<MinecraftServer>();
            }
            catch (UnauthorizedAccessException)
            {
                return new List<MinecraftServer>();
            }
        }

        public static void SaveAll(string filePath, IEnumerable<MinecraftServer> servers)
        {
            if (string.IsNullOrWhiteSpace(filePath))
                throw new ArgumentException("A server-list path is required.", nameof(filePath));

            string fullPath = Path.GetFullPath(filePath);
            string directory = Path.GetDirectoryName(fullPath)
                ?? throw new InvalidOperationException("The server-list directory is invalid.");
            Directory.CreateDirectory(directory);

            string temporaryPath = fullPath + ".tmp";
            string json = JsonSerializer.Serialize(servers, JsonOptions);
            File.WriteAllText(temporaryPath, json);
            File.Move(temporaryPath, fullPath, true);
        }
    }
}
