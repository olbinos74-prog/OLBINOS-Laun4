using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using OLBINOS.Laun4.Models;

namespace OLBINOS.Laun4.Services
{
    /// <summary>
    /// Хранит независимые игровые экземпляры в Instances.
    /// Каждая сборка получает собственную папку и собственный instance.json.
    /// </summary>
    public sealed class InstanceService
    {
        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            PropertyNameCaseInsensitive = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            WriteIndented = true
        };

        public string InstancesDirectory { get; }

        public InstanceService(string? instancesDirectory = null)
        {
            InstancesDirectory = instancesDirectory
                ?? Path.Combine(
                    Environment.GetFolderPath(
                        Environment.SpecialFolder.ApplicationData),
                    "OLBINOS-Laun4", "Instances");

            Directory.CreateDirectory(InstancesDirectory);
        }

        public IReadOnlyList<LauncherInstance> GetAll()
        {
            var instances = new List<LauncherInstance>();

            foreach (string directory in Directory.GetDirectories(InstancesDirectory))
            {
                string metadataPath = Path.Combine(directory, "instance.json");
                if (!File.Exists(metadataPath))
                    continue;

                try
                {
                    string json = File.ReadAllText(metadataPath);
                    LauncherInstance? instance =
                        JsonSerializer.Deserialize<LauncherInstance>(json, JsonOptions);

                    if (instance == null)
                        continue;

                    // Совместимость с ранее установленными версиями лаунчера:
                    // старый instance.json содержал Id версии вместо имени сборки.
                    string folderName = Path.GetFileName(directory);
                    if (string.IsNullOrWhiteSpace(instance.Name) ||
                        instance.Name == "Новая сборка")
                        instance.Name = string.IsNullOrWhiteSpace(instance.MinecraftVersion)
                            ? folderName
                            : instance.MinecraftVersion;

                    if (string.IsNullOrWhiteSpace(instance.MinecraftVersion))
                        instance.MinecraftVersion = instance.Name == folderName
                            ? folderName
                            : instance.MinecraftVersion;

                    instance.InstanceDirectory = directory;
                    instances.Add(instance);
                }
                catch (JsonException)
                {
                    // Повреждённая запись не должна мешать загрузке остальных сборок.
                }
                catch (IOException)
                {
                    // Пропускаем запись, которую временно нельзя прочитать.
                }
            }

            return instances
                .OrderBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase)
                .ToArray();
        }

        public LauncherInstance Create(
            string name,
            string minecraftVersion,
            string loader = "Vanilla",
            string? mainClass = null,
            int? javaMajorVersion = null)
        {
            if (string.IsNullOrWhiteSpace(name))
                throw new ArgumentException("Укажите название сборки.", nameof(name));

            if (string.IsNullOrWhiteSpace(minecraftVersion))
                throw new ArgumentException("Укажите версию Minecraft.", nameof(minecraftVersion));

            string id = Guid.NewGuid().ToString("N");
            string directory = Path.Combine(InstancesDirectory, id);

            Directory.CreateDirectory(directory);
            Directory.CreateDirectory(Path.Combine(directory, ".minecraft"));

            var instance = new LauncherInstance
            {
                Id = id,
                Name = name.Trim(),
                MinecraftVersion = minecraftVersion.Trim(),
                Loader = string.IsNullOrWhiteSpace(loader) ? "Vanilla" : loader.Trim(),
                MainClass = mainClass ?? "",
                JavaMajorVersion = javaMajorVersion,
                InstanceDirectory = directory
            };

            Save(instance);
            return instance;
        }

        public void Save(LauncherInstance instance)
        {
            ArgumentNullException.ThrowIfNull(instance);

            string directory = GetSafeInstanceDirectory(instance);
            Directory.CreateDirectory(directory);
            Directory.CreateDirectory(Path.Combine(directory, ".minecraft"));

            instance.InstanceDirectory = directory;
            string metadataPath = Path.Combine(directory, "instance.json");
            string temporaryPath = metadataPath + ".tmp";
            string json = JsonSerializer.Serialize(instance, JsonOptions);

            File.WriteAllText(temporaryPath, json);
            File.Move(temporaryPath, metadataPath, true);
        }

        public void SetIcon(LauncherInstance instance, string sourceImagePath)
        {
            ArgumentNullException.ThrowIfNull(instance);

            if (string.IsNullOrWhiteSpace(sourceImagePath) ||
                !File.Exists(sourceImagePath))
                throw new FileNotFoundException("Файл изображения не найден.", sourceImagePath);

            string extension = Path.GetExtension(sourceImagePath).ToLowerInvariant();
            string[] allowedExtensions = { ".png", ".jpg", ".jpeg", ".bmp", ".gif" };
            if (!allowedExtensions.Contains(extension, StringComparer.OrdinalIgnoreCase))
                throw new InvalidDataException("Поддерживаются PNG, JPG, JPEG, BMP и GIF.");

            string directory = GetSafeInstanceDirectory(instance);
            Directory.CreateDirectory(directory);

            string fileName = "icon" + extension;
            string destination = Path.Combine(directory, fileName);
            string sourceFullPath = Path.GetFullPath(sourceImagePath);

            if (!string.Equals(sourceFullPath, Path.GetFullPath(destination),
                StringComparison.OrdinalIgnoreCase))
                File.Copy(sourceFullPath, destination, true);

            RemovePreviousIcon(instance, fileName);
            instance.IconFileName = fileName;
            Save(instance);
        }

        public void ClearIcon(LauncherInstance instance)
        {
            ArgumentNullException.ThrowIfNull(instance);

            string directory = GetSafeInstanceDirectory(instance);
            RemovePreviousIcon(instance, null);
            instance.IconFileName = null;
            Save(instance);
        }

        public void Delete(LauncherInstance instance, bool deleteFiles)
        {
            ArgumentNullException.ThrowIfNull(instance);

            string directory = GetSafeInstanceDirectory(instance);
            if (deleteFiles && Directory.Exists(directory))
                Directory.Delete(directory, true);
        }

        private string GetSafeInstanceDirectory(LauncherInstance instance)
        {
            string id = instance.Id;
            if (string.IsNullOrWhiteSpace(id) ||
                id.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                id.Contains(Path.DirectorySeparatorChar) ||
                id.Contains(Path.AltDirectorySeparatorChar) ||
                id == "." || id == "..")
                throw new InvalidDataException("Недопустимый идентификатор сборки.");

            string root = Path.GetFullPath(InstancesDirectory)
                .TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            string directory = Path.GetFullPath(
                Path.Combine(InstancesDirectory, id));

            if (!directory.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Путь сборки выходит за пределы папки Instances.");

            return directory;
        }

        private static void RemovePreviousIcon(
            LauncherInstance instance,
            string? exceptFileName)
        {
            string? fileName = instance.IconFileName;
            if (string.IsNullOrWhiteSpace(fileName) ||
                Path.GetFileName(fileName) != fileName ||
                !fileName.StartsWith("icon.", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(fileName, exceptFileName,
                    StringComparison.OrdinalIgnoreCase))
                return;

            string? directory = instance.InstanceDirectory;
            if (string.IsNullOrWhiteSpace(directory))
                return;

            string currentPath = Path.Combine(directory, fileName);
            if (File.Exists(currentPath))
                File.Delete(currentPath);
        }
    }
}
