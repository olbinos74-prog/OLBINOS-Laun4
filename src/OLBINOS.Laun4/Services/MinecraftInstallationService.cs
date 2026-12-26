
using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.Tasks;

namespace OLBINOS.Laun4.Services
{
    public class MinecraftInstallationService
    {
        private static readonly HttpClient Http = new();

        public async Task InstallAsync(
            OLBINOS.Laun4.MinecraftVersion version,
            string instancesDirectory,
            IProgress<string>? progress = null)
        {
            if (version == null)
                throw new ArgumentNullException(nameof(version));

            if (string.IsNullOrWhiteSpace(version.Id) ||
                string.IsNullOrWhiteSpace(version.Json))
                throw new InvalidDataException(
                    "Данные версии Minecraft отсутствуют.");

            using JsonDocument document =
                JsonDocument.Parse(version.Json);

            JsonElement root = document.RootElement;

            if (GetString(root, "id") != version.Id)
                throw new InvalidDataException(
                    "Идентификатор версии не совпадает.");

            string clientUrl = "";
            string clientSha1 = "";
            long? clientSize = null;

            if (root.TryGetProperty("downloads", out var downloads) &&
                downloads.TryGetProperty("client", out var client))
            {
                clientUrl = GetString(client, "url");
                clientSha1 = GetString(client, "sha1");

                if (client.TryGetProperty("size", out var size) &&
                    size.TryGetInt64(out long value))
                    clientSize = value;
            }

            if (!IsHttps(clientUrl))
                throw new InvalidDataException(
                    "Ссылка игрового клиента недействительна.");

            string instance = Path.Combine(
                instancesDirectory, version.Id);

            string game = Path.Combine(instance, ".minecraft");

            string versionFolder = Path.Combine(
                game, "versions", version.Id);

            Directory.CreateDirectory(versionFolder);
            Directory.CreateDirectory(Path.Combine(game, "libraries"));
            Directory.CreateDirectory(Path.Combine(game, "assets"));
            Directory.CreateDirectory(Path.Combine(game, "natives"));

            await File.WriteAllTextAsync(
                Path.Combine(versionFolder, version.Id + ".json"),
                version.Json);

            progress?.Report("Скачивание игрового клиента...");

            await DownloadAsync(
                clientUrl,
                Path.Combine(versionFolder, version.Id + ".jar"),
                clientSha1,
                clientSize);

            if (root.TryGetProperty("libraries", out var libraries))
            {
                if (libraries.ValueKind != JsonValueKind.Array)
                    throw new InvalidDataException(
                        "Неправильный список библиотек.");

                int count = 0;

                foreach (var library in libraries.EnumerateArray())
                {
                    if (!IsLibraryAllowed(library))
                        continue;

                    if (library.TryGetProperty(
                        "downloads", out var libDownloads))
                    {
                        if (libDownloads.TryGetProperty(
                            "artifact", out var artifact))
                        {
                            await DownloadLibraryAsync(artifact, game);
                        }

                        if (libDownloads.TryGetProperty(
                            "classifiers", out var classifiers) &&
                            library.TryGetProperty(
                            "natives", out var natives))
                        {
                            string os = GetNativeOsKey();

                            if (natives.TryGetProperty(
                                os, out var native))
                            {
                                string classifier =
                                    native.GetString() ?? "";

                                classifier = classifier.Replace(
                                    "${arch}",
                                    Environment.Is64BitOperatingSystem
                                        ? "64" : "32");

                                if (classifiers.TryGetProperty(
                                    classifier, out var nativeArtifact))
                                {
                                    string file =
                                        await DownloadLibraryAsync(
                                            nativeArtifact, game);

                                    ExtractNatives(
                                        file,
                                        Path.Combine(game, "natives"));
                                }
                            }
                        }
                    }

                    count++;

                    if (count % 5 == 0)
                        progress?.Report(
                            $"Загрузка библиотек: {count}");
                }
            }

            if (root.TryGetProperty(
                "assetIndex", out var assetIndex))
            {
                await InstallAssetsAsync(
                    assetIndex, game, progress);
            }

            string info = JsonSerializer.Serialize(
                new
                {
                    Id = version.Id,
                    Type = version.Type,
                    Installed = DateTime.UtcNow,
                    MainClass = version.MainClass,
                    JavaMajorVersion = version.JavaMajorVersion
                },
                new JsonSerializerOptions
                {
                    WriteIndented = true
                });

            await File.WriteAllTextAsync(
                Path.Combine(instance, "instance.json"), info);

            progress?.Report(
                $"Minecraft {version.Id} установлен.");
        }

        private async Task InstallAssetsAsync(
            JsonElement index,
            string game,
            IProgress<string>? progress)
        {
            string id = GetString(index, "id");
            string url = GetString(index, "url");

            if (string.IsNullOrWhiteSpace(id) || !IsHttps(url))
                throw new InvalidDataException(
                    "Некорректный индекс ресурсов.");

            string indexes = Path.Combine(
                game, "assets", "indexes");

            string indexPath = Path.Combine(
                indexes, id + ".json");

            await DownloadAsync(
                url, indexPath, GetString(index, "sha1"));

            using JsonDocument document =
                JsonDocument.Parse(
                    await File.ReadAllTextAsync(indexPath));

            if (!document.RootElement.TryGetProperty(
                "objects", out var objects))
                throw new InvalidDataException(
                    "В индексе отсутствуют ресурсы.");

            int total = objects.EnumerateObject().Count();
            int completed = 0;

            foreach (var asset in objects.EnumerateObject())
            {
                string hash = GetString(asset.Value, "hash");

                if (hash.Length != 40 ||
                    !hash.All(Uri.IsHexDigit))
                    continue;

                string destination = Path.Combine(
                    game, "assets", "objects",
                    hash[..2], hash);

                string assetUrl =
                    "https://resources.download.minecraft.net/" +
                    hash[..2] + "/" + hash;

                await DownloadAsync(
                    assetUrl, destination, hash);

                completed++;

                if (completed % 100 == 0)
                    progress?.Report(
                        $"Игровые ресурсы: {completed}/{total}");
            }
        }

        private async Task<string> DownloadLibraryAsync(
            JsonElement artifact, string game)
        {
            string url = GetString(artifact, "url");
            string path = GetString(artifact, "path");
            string sha1 = GetString(artifact, "sha1");

            if (!IsHttps(url) || string.IsNullOrWhiteSpace(path))
                throw new InvalidDataException(
                    "Некорректные данные библиотеки.");

            string libraryRoot = Path.GetFullPath(
                Path.Combine(game, "libraries"));

            string destination = Path.GetFullPath(
                Path.Combine(libraryRoot, path));

            if (!destination.StartsWith(
                libraryRoot + Path.DirectorySeparatorChar,
                StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException(
                    "Недопустимый путь библиотеки.");

            long? size = null;

            if (artifact.TryGetProperty(
                "size", out var sizeElement) &&
                sizeElement.TryGetInt64(out long length))
                size = length;

            await DownloadAsync(url, destination, sha1, size);

            return destination;
        }

        private static async Task DownloadAsync(
            string url,
            string destination,
            string sha1,
            long? expectedSize = null)
        {
            if (!IsHttps(url))
                throw new InvalidDataException(
                    "Разрешены только HTTPS-ссылки.");

            Directory.CreateDirectory(
                Path.GetDirectoryName(destination)!);

            if (File.Exists(destination))
            {
                bool valid = true;

                if (!string.IsNullOrWhiteSpace(sha1))
                    valid = string.Equals(
                        GetSha1(destination), sha1,
                        StringComparison.OrdinalIgnoreCase);

                if (expectedSize.HasValue)
                    valid &= new FileInfo(destination).Length ==
                             expectedSize.Value;

                if (valid)
                    return;

                File.Delete(destination);
            }

            string temporary = destination + ".download";

            try
            {
                using var response = await Http.GetAsync(
                    url, HttpCompletionOption.ResponseHeadersRead);

                response.EnsureSuccessStatusCode();

                await using var input =
                    await response.Content.ReadAsStreamAsync();

                await using var output = new FileStream(
                    temporary, FileMode.Create,
                    FileAccess.Write, FileShare.None);

                await input.CopyToAsync(output);
                await output.FlushAsync();
                output.Close();

                if (expectedSize.HasValue &&
                    new FileInfo(temporary).Length != expectedSize.Value)
                    throw new InvalidDataException(
                        "Размер скачанного файла не совпадает.");

                if (!string.IsNullOrWhiteSpace(sha1) &&
                    !string.Equals(
                        GetSha1(temporary), sha1,
                        StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException(
                        "Проверка SHA-1 не пройдена.");

                File.Move(temporary, destination, true);
            }
            finally
            {
                if (File.Exists(temporary))
                    File.Delete(temporary);
            }
        }

        private static string GetSha1(string path)
        {
            using SHA1 sha = SHA1.Create();
            using FileStream stream = File.OpenRead(path);

            return Convert.ToHexString(
                sha.ComputeHash(stream)).ToLowerInvariant();
        }

        private static bool IsHttps(string url)
        {
            return Uri.TryCreate(
                url, UriKind.Absolute, out Uri? uri) &&
                uri.Scheme == Uri.UriSchemeHttps;
        }

        private static string GetString(
            JsonElement element, string property)
        {
            return element.TryGetProperty(
                property, out var value) &&
                value.ValueKind == JsonValueKind.String
                ? value.GetString() ?? ""
                : "";
        }

        private static string GetNativeOsKey()
        {
            if (OperatingSystem.IsWindows()) return "windows";
            if (OperatingSystem.IsLinux()) return "linux";
            if (OperatingSystem.IsMacOS()) return "osx";
            return "";
        }

        private static bool IsLibraryAllowed(JsonElement library)
        {
            if (!library.TryGetProperty("rules", out var rules))
                return true;

            bool allowed = false;
            string os = GetNativeOsKey();

            foreach (var rule in rules.EnumerateArray())
            {
                bool matches = true;

                if (rule.TryGetProperty("os", out var osElement) &&
                    osElement.TryGetProperty("name", out var name))
                    matches = name.GetString() == os;

                if (rule.TryGetProperty("features", out _))
                    matches = false;

                if (matches)
                    allowed = GetString(rule, "action") == "allow";
            }

            return allowed;
        }

        private static void ExtractNatives(
            string archivePath, string destination)
        {
            Directory.CreateDirectory(destination);

            using ZipArchive archive =
                ZipFile.OpenRead(archivePath);

            string root = Path.GetFullPath(destination) +
                Path.DirectorySeparatorChar;

            foreach (var entry in archive.Entries)
            {
                if (entry.FullName.StartsWith(
                    "META-INF/", StringComparison.OrdinalIgnoreCase))
                    continue;

                string target = Path.GetFullPath(
                    Path.Combine(destination, entry.FullName));

                if (!target.StartsWith(
                    root, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException(
                        "Недопустимый путь в архиве.");

                if (string.IsNullOrEmpty(entry.Name))
                {
                    Directory.CreateDirectory(target);
                    continue;
                }

                Directory.CreateDirectory(
                    Path.GetDirectoryName(target)!);

                entry.ExtractToFile(target, true);
            }
        }
    }
}

