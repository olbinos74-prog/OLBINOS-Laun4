using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using OLBINOS.Laun4.Models;

namespace OLBINOS.Laun4.Services
{
    /// <summary>
    /// Creates portable OLBINOS instance archives without modifying source files.
    /// </summary>
    public static class InstanceArchiveService
    {
        private const string PortableGameFolder = ".minecraft";

        public static Task ExportAsync(InstalledMinecraftInstance instance, string archivePath)
        {
            if (instance == null)
                throw new ArgumentNullException(nameof(instance));

            return Task.Run(() => Export(instance, archivePath));
        }

        private static void Export(InstalledMinecraftInstance instance, string archivePath)
        {
            string sourceDirectory = Path.GetFullPath(instance.Directory);
            string gameDirectory = Path.GetFullPath(instance.GameDirectory);
            string destination = Path.GetFullPath(archivePath);

            if (!Directory.Exists(sourceDirectory))
                throw new DirectoryNotFoundException("Папка сборки не найдена.");
            if (!Directory.Exists(gameDirectory))
                throw new DirectoryNotFoundException("Папка игры не найдена.");

            string metadataPath = Path.Combine(sourceDirectory, "instance.json");
            if (!File.Exists(metadataPath))
                throw new FileNotFoundException("Файл данных сборки не найден.", metadataPath);

            if (IsSameOrInside(sourceDirectory, destination) ||
                IsSameOrInside(gameDirectory, destination))
                throw new InvalidDataException(
                    "ZIP-архив нельзя сохранять внутри папки сборки или игры.");

            string relativeGamePath = Path.GetRelativePath(sourceDirectory, gameDirectory);
            bool gameIsInsideInstance =
                relativeGamePath != "." &&
                !Path.IsPathRooted(relativeGamePath) &&
                !relativeGamePath.Equals("..", StringComparison.Ordinal) &&
                !relativeGamePath.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) &&
                !relativeGamePath.StartsWith(".." + Path.AltDirectorySeparatorChar, StringComparison.Ordinal);

            if (relativeGamePath == ".")
                throw new InvalidDataException(
                    "Папка игры не может совпадать с корневой папкой сборки.");

            if (!gameIsInsideInstance && IsSameOrInside(gameDirectory, sourceDirectory))
                throw new InvalidDataException(
                    "Папка сборки находится внутри внешней папки игры; экспорт отменён.");

            string packagedGamePath = gameIsInsideInstance
                ? relativeGamePath
                : PortableGameFolder;

            if (!gameIsInsideInstance &&
                Directory.Exists(Path.Combine(sourceDirectory, PortableGameFolder)))
                throw new InvalidDataException(
                    "Нельзя безопасно упаковать внешнюю папку игры: внутри сборки уже есть папка .minecraft.");

            JsonObject metadata = JsonNode.Parse(File.ReadAllText(metadataPath)) as JsonObject
                ?? throw new InvalidDataException("Файл данных сборки повреждён.");
            metadata["GameDirectory"] = packagedGamePath;

            string temporaryArchive = destination + ".tmp-" + Guid.NewGuid().ToString("N");
            try
            {
                using (FileStream stream = new FileStream(
                    temporaryArchive, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
                using (ZipArchive archive = new ZipArchive(stream, ZipArchiveMode.Create))
                {
                    ZipArchiveEntry metadataEntry = archive.CreateEntry(
                        "instance.json", CompressionLevel.Optimal);
                    using (StreamWriter writer = new StreamWriter(metadataEntry.Open()))
                    {
                        writer.Write(metadata.ToJsonString(new JsonSerializerOptions
                        {
                            WriteIndented = true
                        }));
                    }

                    AddDirectoryContents(
                        archive, sourceDirectory, sourceDirectory, metadataPath,
                        null, null);

                    if (!gameIsInsideInstance)
                    {
                        AddDirectoryContents(
                            archive, gameDirectory, sourceDirectory, null, null,
                            PortableGameFolder);
                    }
                }

                File.Move(temporaryArchive, destination, true);
            }
            catch
            {
                if (File.Exists(temporaryArchive))
                    File.Delete(temporaryArchive);
                throw;
            }
        }

        private static void AddDirectoryContents(
            ZipArchive archive,
            string currentDirectory,
            string archiveRoot,
            string? excludedFile,
            string? excludedDirectory,
            string? archivePrefix)
        {
            DirectoryInfo directory = new DirectoryInfo(currentDirectory);
            if ((directory.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException(
                    "Символические ссылки в сборках пока не поддерживаются.");

            foreach (FileInfo file in directory.GetFiles())
            {
                if ((file.Attributes & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidDataException(
                        "Символические ссылки в сборках пока не поддерживаются.");
                if (excludedFile != null &&
                    string.Equals(file.FullName, excludedFile, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (file.Name.EndsWith(".download", StringComparison.OrdinalIgnoreCase))
                    continue;

                string relative = Path.GetRelativePath(archiveRoot, file.FullName)
                    .Replace(Path.DirectorySeparatorChar, '/');
                string entryName = archivePrefix == null
                    ? relative
                    : archivePrefix + "/" + Path.GetRelativePath(
                        currentDirectory, file.FullName).Replace(Path.DirectorySeparatorChar, '/');
                archive.CreateEntryFromFile(file.FullName, entryName, CompressionLevel.Optimal);
            }

            foreach (DirectoryInfo child in directory.GetDirectories())
            {
                if ((child.Attributes & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidDataException(
                        "Символические ссылки в сборках пока не поддерживаются.");
                if (excludedDirectory != null &&
                    string.Equals(child.FullName, excludedDirectory, StringComparison.OrdinalIgnoreCase))
                    continue;

                string childPrefix = archivePrefix == null
                    ? null!
                    : archivePrefix + "/" + Path.GetRelativePath(
                        currentDirectory, child.FullName).Replace(Path.DirectorySeparatorChar, '/');

                AddDirectoryContents(
                    archive, child.FullName, archiveRoot, excludedFile, excludedDirectory,
                    archivePrefix == null ? null : childPrefix);
            }
        }

        public static Task ImportAsync(string archivePath, string instancesDirectory)
        {
            if (string.IsNullOrWhiteSpace(archivePath))
                throw new ArgumentException("Не указан ZIP-архив.", nameof(archivePath));
            if (string.IsNullOrWhiteSpace(instancesDirectory))
                throw new ArgumentException("Не указана папка экземпляров.", nameof(instancesDirectory));

            return Task.Run(() => Import(archivePath, instancesDirectory));
        }

        private static void Import(string archivePath, string instancesDirectory)
        {
            string archiveFullPath = Path.GetFullPath(archivePath);
            if (!File.Exists(archiveFullPath))
                throw new FileNotFoundException("ZIP-архив не найден.", archiveFullPath);

            string instancesRoot = Path.GetFullPath(instancesDirectory);
            Directory.CreateDirectory(instancesRoot);

            string id = Guid.NewGuid().ToString("N");
            string temporaryDirectory = Path.Combine(instancesRoot, ".import-" + id);
            string destinationDirectory = Path.Combine(instancesRoot, id);
            Directory.CreateDirectory(temporaryDirectory);

            try
            {
                using (ZipArchive archive = ZipFile.OpenRead(archiveFullPath))
                {
                    if (archive.GetEntry("instance.json") == null)
                        throw new InvalidDataException(
                            "В архиве не найден instance.json. Пока поддерживаются ZIP-сборки, экспортированные из OLBINOS.");

                    foreach (ZipArchiveEntry entry in archive.Entries)
                    {
                        string normalizedName = entry.FullName.Replace('\\', '/');
                        if (string.IsNullOrWhiteSpace(normalizedName) ||
                            normalizedName.StartsWith("/", StringComparison.Ordinal) ||
                            Path.IsPathRooted(normalizedName) ||
                            normalizedName.Split('/').Any(part => part == ".." || part.Contains(':')))
                            throw new InvalidDataException("В архиве обнаружен недопустимый путь.");

                        string targetPath = Path.GetFullPath(Path.Combine(
                            temporaryDirectory,
                            normalizedName.Replace('/', Path.DirectorySeparatorChar)));
                        if (!IsSameOrInside(temporaryDirectory, targetPath))
                            throw new InvalidDataException("Путь файла выходит за пределы папки сборки.");

                        if (normalizedName.EndsWith("/", StringComparison.Ordinal))
                        {
                            Directory.CreateDirectory(targetPath);
                            continue;
                        }

                        string? parent = Path.GetDirectoryName(targetPath);
                        if (!string.IsNullOrEmpty(parent))
                            Directory.CreateDirectory(parent);
                        using Stream input = entry.Open();
                        using FileStream output = new FileStream(
                            targetPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                        input.CopyTo(output);
                    }
                }

                string metadataPath = Path.Combine(temporaryDirectory, "instance.json");
                JsonObject metadata = JsonNode.Parse(File.ReadAllText(metadataPath)) as JsonObject
                    ?? throw new InvalidDataException("Файл данных сборки повреждён.");

                string gamePath = metadata["GameDirectory"]?.GetValue<string>() ?? PortableGameFolder;
                gamePath = gamePath.Replace('\\', Path.DirectorySeparatorChar)
                    .Replace('/', Path.DirectorySeparatorChar);
                if (Path.IsPathRooted(gamePath))
                    throw new InvalidDataException("В метаданных указан абсолютный путь к игре.");

                string resolvedGamePath = Path.GetFullPath(Path.Combine(temporaryDirectory, gamePath));
                if (!IsSameOrInside(temporaryDirectory, resolvedGamePath) ||
                    !Directory.Exists(resolvedGamePath))
                    throw new InvalidDataException("В архиве не найдена папка игры, указанная в instance.json.");

                metadata["Id"] = id;
                metadata["GameDirectory"] = Path.GetRelativePath(
                    temporaryDirectory, resolvedGamePath).Replace(Path.DirectorySeparatorChar, '/');
                File.WriteAllText(metadataPath, metadata.ToJsonString(new JsonSerializerOptions
                {
                    WriteIndented = true
                }));

                Directory.Move(temporaryDirectory, destinationDirectory);
            }
            catch
            {
                if (Directory.Exists(temporaryDirectory))
                    Directory.Delete(temporaryDirectory, true);
                throw;
            }
        }

        private static bool IsSameOrInside(string parentDirectory, string candidatePath)
        {
            string relative = Path.GetRelativePath(parentDirectory, candidatePath);
            return relative == "." ||
                (!Path.IsPathRooted(relative) &&
                 !relative.Equals("..", StringComparison.Ordinal) &&
                 !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) &&
                 !relative.StartsWith(".." + Path.AltDirectorySeparatorChar, StringComparison.Ordinal));
        }
    }
}
