using System;

namespace OLBINOS.Laun4.Models
{
    /// <summary>
    /// Метаданные отдельной игровой сборки OLBINOS-Laun4.
    /// Папка экземпляра изолирует миры, моды, настройки и ресурсы.
    /// </summary>
    public sealed class LauncherInstance
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N");

        public string Name { get; set; } = "Новая сборка";

        public string MinecraftVersion { get; set; } = "";

        public string Loader { get; set; } = "Vanilla";

        public string MainClass { get; set; } = "";

        public int? JavaMajorVersion { get; set; }

        public string? JavaPath { get; set; }

        public int? MaxMemoryMb { get; set; }

        // Имя файла хранится относительно папки сборки.
        public string? IconFileName { get; set; }

        public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;

        public DateTime? LastPlayedAtUtc { get; set; }

        public string InstanceDirectory { get; set; } = "";

        public string GameDirectory =>
            System.IO.Path.Combine(InstanceDirectory, ".minecraft");

        public string? IconPath =>
            string.IsNullOrWhiteSpace(IconFileName)
                ? null
                : System.IO.Path.Combine(InstanceDirectory, IconFileName);
    }
}
