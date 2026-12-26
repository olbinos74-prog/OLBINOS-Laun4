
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
    public sealed class MinecraftInstallationService
    {
        private static readonly HttpClient Http = new HttpClient();

        private readonly string _instancesDirectory;

        public MinecraftInstallationService()
        {
            _instancesDirectory = Path.Combine(
                Environment.GetFolderPath(
                    Environment.SpecialFolder.ApplicationData),
                "OLBINOS-Laun4",
                "Instances");
        }

        public async Task InstallAsync(
            string versionId,
            string versionJson,
            IProgress<string>? progress = null)
        {
            if (string.IsNullOrWhiteSpace(versionId) ||
                string.IsNullOrWhiteSpace(versionJson))
                throw new ArgumentException(
                    "Данные версии Minecraft отсутствуют.");

            using JsonDocument document =
                JsonDocument.Parse(versionJson);

            JsonElement root = document.RootElement;

            if (GetString(root, "id") != versionId)
                throw new InvalidDataException(
                    "Идентификатор версии не совпадает.");

            string instance = Path.Combine(
                _instancesDirectory, versionId);

            string game = Path.Combine(instance, ".minecraft");

            string versionFolder = Path.Combine(
                game, "versions", versionId);

            string libraryFolder = Path.Combine(
                game, "libraries");

            string assetFolder = Path.Combine(
                game, "assets");

            Directory.CreateDirectory(versionFolder);
            Directory.CreateDirectory(libraryFolder);
            Directory.CreateDirectory(assetFolder);
            Directory.CreateDirectory(
                Path.Combine(game, "natives"));

            string jsonPath = Path.Combine(
                versionFolder, versionId + ".json");

            string clientPath = Path.Combine(
                versionFolder, versionId + ".jar");

            if (!root.TryGetProperty(
                "downloads", out JsonElement downloads) ||
                !downloads.TryGetProperty(
                "client", out JsonElement client))
                throw new InvalidDataException(
                    "Клиентский файл отсутствует.");

            string clientUrl = GetString(client, "url");
            string clientSha1 = GetString(client, "sha1");

            progress?.Report("Скачивание Minecraft " + versionId);

            await DownloadFileAsync(
                clientUrl, clientPath, clientSha1);

            await File.WriteAllTextAsync(
                jsonPath, versionJson);

            if (root.TryGetProperty(
                "libraries", out JsonElement libraries))
            {
                if (libraries.ValueKind != JsonValueKind.Array)
                    throw new InvalidDataException(
                        "Неправильный список библиотек.");

                int completed = 0;

                foreach (JsonElement library in libraries.EnumerateArray())
                {
                    if (!IsLibraryAllowed(library))
                        continue;

                    if (library.TryGetProperty(
                        "downloads", out JsonElement libraryDownloads) &&
                        libraryDownloads.TryGetProperty(
                        "artifact", out JsonElement artifact))
                    {
                        await DownloadArtifactAsync(
                            artifact, libraryFolder);
                    }

                    if (library.TryGetProperty(
                        "natives", out JsonElement natives))
                    {
                        await DownloadNativesAsync(
                            library, natives, libraryDownloads,
                            game);
                    }

                    completed++;

                    if (completed % 5 == 0)
                        progress?.Report(
                            "Загрузка библиотек: " + completed);
                }
            }

            await DownloadAssetsAsync(root, game, progress);

            string instanceInfo = JsonSerializer.Serialize(
                new
                {
                    Id = versionId,
                    Installed = DateTime.UtcNow,
                    GameDirectory = game,
                    VersionJson = jsonPath,
                    ClientJar = clientPath
                },
                new JsonSerializerOptions
                {
                    WriteIndented = true
                });

            await File.WriteAllTextAsync(
                Path.Combine(instance, "instance.json"),
                instanceInfo);

            progress?.Report(
                "Minecraft " + versionId + " установлен.");
        }

        private async Task DownloadNativesAsync(
            JsonElement library,
            JsonElement natives,
            JsonElement downloads,
            string game)
        {
            string os = GetOsKey();

            if (string.IsNullOrEmpty(os) ||
                !natives.TryGetProperty(
                    os, out JsonElement nativeElement))
                return;

            string classifier =
                nativeElement.GetString() ?? "";

            classifier = classifier.Replace(
                "${arch}",
                Environment.Is64BitOperatingSystem ? "64" : "32");

            if (!downloads.TryGetProperty(
                "classifiers", out JsonElement classifiers) ||
                !classifiers.TryGetProperty(
                classifier, out JsonElement artifact))
                return;

            string file = await DownloadArtifactAsync(
                artifact,
                Path.Combine(game, "libraries"));

            ExtractNatives(
                file,
                Path.Combine(game, "natives"));
        }

        private async Task DownloadAssetsAsync(
            JsonElement root,
            string game,
            IProgress<string>? progress)
        {
            if (!root.TryGetProperty(
                "assetIndex", out JsonElement index))
                return;

            string indexId = GetString(index, "id");
            string indexUrl = GetString(index, "url");

            if (string.IsNullOrWhiteSpace(indexId) ||
                !IsHttps(indexUrl))
                throw new InvalidDataException(
                    "Некорректный индекс ресурсов.");

            string indexFolder = Path.Combine(
                game, "assets", "indexes");

            Directory.CreateDirectory(indexFolder);

            string indexPath = Path.Combine(
                indexFolder, indexId + ".json");

            progress?.Report("Загрузка индекса ресурсов...");

            await DownloadFileAsync(indexUrl, indexPath, "");

            using JsonDocument assetsDocument =
                JsonDocument.Parse(
                    await File.ReadAllTextAsync(indexPath));

            if (!assetsDocument.RootElement.TryGetProperty(
                "objects", out JsonElement objects))
                throw new InvalidDataException(
                    "Индекс ресурсов не содержит objects.");

            int total = objects.EnumerateObject().Count();
            int completed = 0;

            foreach (JsonProperty asset in objects.EnumerateObject())
            {
                string hash = GetString(asset.Value, "hash");

                if (hash.Length != 40 ||
                    !hash.All(Uri.IsHexDigit))
                    throw new InvalidDataException(
                        "Некорректная контрольная сумма ресурса.");

                string relative = Path.Combine(
                    hash[..2], hash);

                string destination = Path.Combine(
                    game, "assets", "objects", relative);

                string url =
                    "https://resources.download.minecraft.net/" +
                    hash[..2] + "/" + hash;

                await DownloadFileAsync(
                    url, destination, hash);

                completed++;

                if (completed % 100 == 0)
                    progress?.Report(
                        $"Ресурсы: {completed} / {total}");
            }
        }

        private async Task<string> DownloadArtifactAsync(
            JsonElement artifact,
            string libraryFolder)
        {
            string url = GetString(artifact, "url");
            string path = GetString(artifact, "path");
            string sha1 = GetString(artifact, "sha1");

            if (!IsHttps(url) ||
                string.IsNullOrWhiteSpace(path))
                throw new InvalidDataException(
                    "Некорректные данные библиотеки.");

            string root = Path.GetFullPath(libraryFolder) +
                Path.DirectorySeparatorChar;

            string destination = Path.GetFullPath(
                Path.Combine(libraryFolder, path));

            if (!destination.StartsWith(
                root, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException(
                    "Недопустимый путь библиотеки.");

            await DownloadFileAsync(
                url, destination, sha1);

            return destination;
        }

        private async Task DownloadFileAsync(
            string url,
            string destination,
            string expectedSha1)
        {
            if (!IsHttps(url))
                throw new InvalidDataException(
                    "Разрешены только HTTPS-ссылки.");

            Directory.CreateDirectory(
                Path.GetDirectoryName(destination)!);

            if (File.Exists(destination))
            {
                if (string.IsNullOrWhiteSpace(expectedSha1) ||
                    GetSha1(destination).Equals(
                        expectedSha1,
                        StringComparison.OrdinalIgnoreCase))
                    return;

                File.Delete(destination);
            }

            string temporary = destination + ".download";

            try
            {
                using HttpResponseMessage response =
                    await Http.GetAsync(
                        url,
                        HttpCompletionOption.ResponseHeadersRead);

                response.EnsureSuccessStatusCode();

                await using Stream input =
                    await response.Content.ReadAsStreamAsync();

                await using FileStream output = new FileStream(
                    temporary,
                    FileMode.Create,
                    FileAccess.Write,
                    FileShare.None);

                await input.CopyToAsync(output);
                await output.FlushAsync();
                await output.DisposeAsync();

                if (!string.IsNullOrWhiteSpace(expectedSha1) &&
                    !GetSha1(temporary).Equals(
                        expectedSha1,
                        StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException(
                        "Контрольная сумма SHA-1 не совпадает.");

                File.Move(temporary, destination, true);
            }
            finally
            {
                if (File.Exists(temporary))
                    File.Delete(temporary);
            }
        }

        private static bool IsLibraryAllowed(
            JsonElement library)
        {
            if (!library.TryGetProperty(
                "rules", out JsonElement rules))
                return true;

            bool allowed = false;
            string currentOs = GetOsKey();

            foreach (JsonElement rule in rules.EnumerateArray())
            {
                string action = GetString(rule, "action");

                bool matches = true;

                if (rule.TryGetProperty(
                    "os", out JsonElement os) &&
                    os.TryGetProperty(
                    "name", out JsonElement name))
                    matches = name.GetString() == currentOs;

                // До реализации поддержки features
                // такие библиотеки не загружаем.
                if (rule.TryGetProperty("features", out _))
                    matches = false;

                if (matches)
                    allowed = action == "allow";
            }

            return allowed;
        }

        private static void ExtractNatives(
            string archivePath,
            string destination)
        {
            Directory.CreateDirectory(destination);

            using ZipArchive archive =
                ZipFile.OpenRead(archivePath);

            string root = Path.GetFullPath(destination) +
                Path.DirectorySeparatorChar;

            foreach (ZipArchiveEntry entry in archive.Entries)
            {
                if (entry.FullName.StartsWith(
                    "META-INF/",
                    StringComparison.OrdinalIgnoreCase))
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

        private static string GetSha1(string path)
        {
            using SHA1 sha1 = SHA1.Create();
            using FileStream stream = File.OpenRead(path);

            return Convert.ToHexString(
                sha1.ComputeHash(stream)).ToLowerInvariant();
        }

        private static bool IsHttps(string url)
        {
            return Uri.TryCreate(
                url, UriKind.Absolute, out Uri? uri) &&
                uri.Scheme == Uri.UriSchemeHttps;
        }

        private static string GetOsKey()
        {
            if (OperatingSystem.IsWindows())
                return "windows";

            if (OperatingSystem.IsLinux())
                return "linux";

            if (OperatingSystem.IsMacOS())
                return "osx";

            return "";
        }

        private static string GetString(
            JsonElement element,
            string property)
        {
            if (!element.TryGetProperty(
                property, out JsonElement value))
                return "";

            return value.ValueKind == JsonValueKind.String
                ? value.GetString() ?? ""
                : "";
        }
    }
}

