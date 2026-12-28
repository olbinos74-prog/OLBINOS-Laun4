using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using OLBINOS.Laun4.Models;

namespace OLBINOS.Laun4.Services
{
    public sealed class LauncherBackupData
    {
        public int SchemaVersion { get; set; } = 1;
        public string Language { get; set; } = "ru-RU";
        public JavaRuntimeSettings Java { get; set; } = new();
        public List<MinecraftServer> Servers { get; set; } = new();
    }

    public static class LauncherBackupService
    {
        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            WriteIndented = true,
            PropertyNameCaseInsensitive = true
        };

        public static void CreateBackup(string filePath, IEnumerable<MinecraftServer> servers)
        {
            var backup = new LauncherBackupData
            {
                Language = LanguageService.CurrentLanguage,
                Java = JavaRuntimeService.Load(),
                Servers = servers.Select(server => new MinecraftServer
                {
                    Id = server.Id,
                    Name = server.Name,
                    Address = server.Address,
                    Port = server.Port
                }).ToList()
            };
            File.WriteAllText(filePath, JsonSerializer.Serialize(backup, JsonOptions));
        }

        public static LauncherBackupData RestoreBackup(string filePath, string serversFilePath)
        {
            LauncherBackupData backup = JsonSerializer.Deserialize<LauncherBackupData>(
                File.ReadAllText(filePath), JsonOptions)
                ?? throw new InvalidDataException("Backup is empty.");
            if (backup.SchemaVersion != 1)
                throw new InvalidDataException("Unsupported backup version.");
            if (backup.Language is not ("ru-RU" or "en-US" or "de-DE"))
                throw new InvalidDataException("Backup language is not supported.");
            if (backup.Java == null || backup.Java.MinimumRamMb < 512 ||
                backup.Java.MaximumRamMb < backup.Java.MinimumRamMb ||
                backup.Java.MaximumRamMb > JavaRuntimeService.GetSafeMemoryLimitMb())
                throw new InvalidDataException("Backup contains invalid Java or RAM settings.");
            if (backup.Servers == null || backup.Servers.Any(server =>
                server == null || string.IsNullOrWhiteSpace(server.Id) ||
                string.IsNullOrWhiteSpace(server.Name) ||
                string.IsNullOrWhiteSpace(server.Address) ||
                server.Port is < 1 or > 65535))
                throw new InvalidDataException("Backup contains an invalid server list.");

            JavaRuntimeService.Save(backup.Java);
            ServerRepository.SaveAll(serversFilePath, backup.Servers);
            LanguageService.ChangeLanguage(backup.Language);
            return backup;
        }

        public static void Reset(string serversFilePath)
        {
            JavaRuntimeService.Save(new JavaRuntimeSettings
            {
                MinimumRamMb = 1024,
                MaximumRamMb = Math.Min(4096, JavaRuntimeService.GetSafeMemoryLimitMb())
            });
            ServerRepository.SaveAll(serversFilePath, Array.Empty<MinecraftServer>());
            LanguageService.ChangeLanguage("ru-RU");
        }
    }
}