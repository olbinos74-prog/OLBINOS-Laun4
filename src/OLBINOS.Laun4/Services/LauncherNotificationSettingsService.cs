using System;
using System.IO;
using System.Text.Json;

namespace OLBINOS.Laun4.Services
{
    public sealed class LauncherNotificationSettings
    {
        public bool NotifyOnDownloadComplete { get; set; } = true;
        public bool NotifyOnErrors { get; set; } = true;
    }

    public static class LauncherNotificationSettingsService
    {
        private static readonly string SettingsPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "OLBINOS-Laun4", "notifications.json");

        public static LauncherNotificationSettings Load()
        {
            try
            {
                if (!File.Exists(SettingsPath))
                    return new LauncherNotificationSettings();

                return JsonSerializer.Deserialize<LauncherNotificationSettings>(
                    File.ReadAllText(SettingsPath))
                    ?? new LauncherNotificationSettings();
            }
            catch
            {
                return new LauncherNotificationSettings();
            }
        }

        public static void Save(LauncherNotificationSettings settings)
        {
            string? directory = Path.GetDirectoryName(SettingsPath);
            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);

            File.WriteAllText(SettingsPath, JsonSerializer.Serialize(
                settings, new JsonSerializerOptions { WriteIndented = true }));
        }
    }
}
