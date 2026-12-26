using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using OLBINOS.Laun4.Services;

namespace OLBINOS.Laun4
{
    public partial class MainWindow : Window
    {
        private static readonly HttpClient Http = new HttpClient();

        private const string ManifestUrl =
            "https://piston-meta.mojang.com/mc/game/version_manifest_v2.json";

        private bool _languageSelectorReady;
        private bool _versionsLoaded;
        private bool _installationRunning;
        private int _versionDetailsRequestId;
        private int _loadedVersionCount;

        private readonly List<MinecraftVersion> _versions = new();

        private Button? _installButton;
        private TextBlock? _installedVersionsText;

        private string InstancesDirectory =>
            Path.Combine(
                Environment.GetFolderPath(
                    Environment.SpecialFolder.ApplicationData),
                "OLBINOS-Laun4", "Instances");

        public MainWindow()
        {
            LanguageService.Initialize();
            InitializeComponent();

            VersionComboBox.SelectionChanged +=
                VersionComboBox_SelectionChanged;

            Loaded += Window_Loaded;
            ConnectInstallationButton();
        }

        private string GetLanguageText(string key)
        {
            return Application.Current.TryFindResource(key)?.ToString()
                ?? key;
        }

        private void ConnectInstallationButton()
        {
            _installButton = FindButton(this, "ИГРАТЬ");

            if (_installButton != null)
            {
                _installButton.Content = "ЗАГРУЗИТЬ";
                _installButton.IsEnabled = false;
                _installButton.Click += InstallButton_Click;
            }

            _installedVersionsText = new TextBlock
            {
                Foreground =
                    System.Windows.Media.Brushes.LightGray,
                FontSize = 12,
                TextAlignment = TextAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 10, 0, 0)
            };

            UpdateInstalledVersionsText();
        }

        private static Button? FindButton(
            DependencyObject parent, string content)
        {
            int count = VisualTreeHelperCount(parent);

            for (int i = 0; i < count; i++)
            {
                DependencyObject child =
                    LogicalTreeHelper.GetChild(parent, i);

                if (child is Button button &&
                    button.Content?.ToString() == content)
                    return button;

                Button? found = FindButton(child, content);

                if (found != null)
                    return found;
            }

            return null;
        }

        private static int VisualTreeHelperCount(
            DependencyObject parent)
        {
            return LogicalTreeHelper.GetChildren(parent)
                .Cast<object>().Count();
        }

        private async void Window_Loaded(
            object sender, RoutedEventArgs e)
        {
            if (FindName("LanguageComboBox")
                is ComboBox languageComboBox)
            {
                languageComboBox.SelectedIndex =
                    LanguageService.CurrentLanguage switch
                    {
                        "en-US" => 1,
                        "de-DE" => 2,
                        _ => 0
                    };

                _languageSelectorReady = true;
            }

            await LoadMinecraftVersionsAsync();
        }

        private void LanguageComboBox_SelectionChanged(
            object sender, SelectionChangedEventArgs e)
        {
            if (!_languageSelectorReady ||
                sender is not ComboBox selector ||
                selector.SelectedItem is not ComboBoxItem item)
                return;

            string language = item.Content?.ToString() switch
            {
                "EN" => "en-US",
                "DE" => "de-DE",
                _ => "ru-RU"
            };

            if (language != LanguageService.CurrentLanguage)
                LanguageService.ChangeLanguage(language);
        }

        private async void VersionComboBox_SelectionChanged(
            object sender, SelectionChangedEventArgs e)
        {
            if (!_versionsLoaded)
                return;

            await LoadSelectedMinecraftVersionDetailsAsync();
        }

        private async Task LoadMinecraftVersionsAsync()
        {
            _versionsLoaded = false;

            VersionStatusText.Text =
                GetLanguageText("VersionLoading");

            VersionComboBox.IsEnabled = false;

            if (_installButton != null)
                _installButton.IsEnabled = false;

            try
            {
                string json =
                    await Http.GetStringAsync(ManifestUrl);

                using JsonDocument document =
                    JsonDocument.Parse(json);

                JsonElement root = document.RootElement;

                if (!root.TryGetProperty(
                    "versions", out JsonElement versionsElement) ||
                    versionsElement.ValueKind != JsonValueKind.Array)
                    throw new InvalidDataException(
                        "Список версий Minecraft не найден.");

                _versions.Clear();

                foreach (JsonElement version
                    in versionsElement.EnumerateArray())
                {
                    string id = GetJsonString(version, "id");
                    string type = GetJsonString(version, "type");
                    string url = GetJsonString(version, "url");

                    if (string.IsNullOrWhiteSpace(id) ||
                        !IsHttpsUrl(url))
                        continue;

                    string typeName = type switch
                    {
                        "release" => "Release",
                        "snapshot" => "Snapshot",
                        "old_beta" => "Old Beta",
                        "old_alpha" => "Old Alpha",
                        _ => type
                    };

                    _versions.Add(new MinecraftVersion
                    {
                        Id = id,
                        Type = type,
                        DisplayName = $"{id} — {typeName}",
                        JsonUrl = url
                    });
                }

                if (_versions.Count == 0)
                    throw new InvalidDataException(
                        "Подходящие версии не найдены.");

                VersionComboBox.ItemsSource = _versions;
                VersionComboBox.DisplayMemberPath =
                    nameof(MinecraftVersion.DisplayName);

                VersionComboBox.SelectedIndex = 0;
                VersionComboBox.IsEnabled = true;

                _loadedVersionCount = _versions.Count;
                _versionsLoaded = true;

                await LoadSelectedMinecraftVersionDetailsAsync();
            }
            catch (Exception ex)
            {
                VersionStatusText.Text =
                    GetLanguageText("VersionLoadFailed");

                MessageBox.Show(
                    ex.Message,
                    "Ошибка загрузки версий",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
        } 
                private static string GetJsonString(
            JsonElement element, string propertyName)
        {
            if (!element.TryGetProperty(
                propertyName, out JsonElement value))
                return "";

            return value.ValueKind == JsonValueKind.String
                ? value.GetString() ?? ""
                : "";
        }

        private static bool IsHttpsUrl(string url)
        {
            return Uri.TryCreate(
                url, UriKind.Absolute, out Uri? uri) &&
                uri.Scheme == Uri.UriSchemeHttps;
        }

        private async Task LoadSelectedMinecraftVersionDetailsAsync()
        {
            if (VersionComboBox.SelectedItem
                is not MinecraftVersion version)
                return;

            int requestId = ++_versionDetailsRequestId;

            try
            {
                VersionStatusText.Text =
                    $"Получение данных Minecraft {version.Id}...";

                string json =
                    await Http.GetStringAsync(version.JsonUrl);

                if (requestId != _versionDetailsRequestId)
                    return;

                using JsonDocument document =
                    JsonDocument.Parse(json);

                JsonElement root = document.RootElement;

                if (GetJsonString(root, "id") != version.Id)
                    throw new InvalidDataException(
                        "Идентификатор версии не совпадает.");

                version.Json = json;
                version.MainClass = GetJsonString(root, "mainClass");

                if (root.TryGetProperty(
                    "javaVersion", out JsonElement javaElement) &&
                    javaElement.TryGetProperty(
                    "majorVersion", out JsonElement majorElement) &&
                    majorElement.TryGetInt32(out int major))
                    version.JavaMajorVersion = major;

                if (root.TryGetProperty(
                    "libraries", out JsonElement libraries) &&
                    libraries.ValueKind == JsonValueKind.Array)
                    version.LibraryCount = libraries.GetArrayLength();

                if (root.TryGetProperty(
                    "downloads", out JsonElement downloads) &&
                    downloads.TryGetProperty(
                    "client", out JsonElement client))
                {
                    version.ClientDownloadUrl =
                        GetJsonString(client, "url");

                    version.ClientSha1 =
                        GetJsonString(client, "sha1");

                    if (client.TryGetProperty(
                        "size", out JsonElement size) &&
                        size.TryGetInt64(out long clientSize))
                        version.ClientSize = clientSize;
                }

                if (string.IsNullOrWhiteSpace(version.MainClass) ||
                    !IsHttpsUrl(version.ClientDownloadUrl))
                    throw new InvalidDataException(
                        "Данные выбранной версии неполные.");

                VersionStatusText.Text =
                    $"Minecraft {version.Id} | Java: " +
                    $"{version.JavaMajorVersion?.ToString() ?? "—"} | " +
                    $"Библиотек: {version.LibraryCount}";

                if (_installButton != null)
                    _installButton.IsEnabled = true;
            }
            catch (Exception ex)
            {
                if (requestId != _versionDetailsRequestId)
                    return;

                VersionStatusText.Text =
                    $"Ошибка получения данных {version.Id}.";

                if (_installButton != null)
                    _installButton.IsEnabled = false;

                MessageBox.Show(
                    ex.Message,
                    "Minecraft",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
        }

        private async void InstallButton_Click(
            object sender, RoutedEventArgs e)
        {
            if (_installationRunning ||
                VersionComboBox.SelectedItem
                    is not MinecraftVersion version)
                return;

            _installationRunning = true;

            if (_installButton != null)
                _installButton.IsEnabled = false;

            try
            {
                await LoadSelectedMinecraftVersionDetailsAsync();

                if (string.IsNullOrWhiteSpace(version.Json) ||
                    string.IsNullOrWhiteSpace(
                        version.ClientDownloadUrl))
                    throw new InvalidDataException(
                        "Сначала необходимо получить данные версии.");

                await InstallMinecraftAsync(version);

                UpdateInstalledVersionsText();

                MessageBox.Show(
                    $"Minecraft {version.Id} успешно установлен.",
                    "OLBINOS-Laun4",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                VersionStatusText.Text =
                    "Ошибка установки Minecraft.";

                MessageBox.Show(
                    ex.Message,
                    "Ошибка установки",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
            finally
            {
                _installationRunning = false;

                if (_installButton != null)
                    _installButton.IsEnabled = _versionsLoaded;
            }
        }

        private async Task InstallMinecraftAsync(
            MinecraftVersion version)
        {
            string instance = Path.Combine(
                InstancesDirectory, version.Id);

            string game = Path.Combine(instance, ".minecraft");

            string versionFolder = Path.Combine(
                game, "versions", version.Id);

            Directory.CreateDirectory(versionFolder);
            Directory.CreateDirectory(
                Path.Combine(game, "libraries"));
            Directory.CreateDirectory(
                Path.Combine(game, "assets"));
            Directory.CreateDirectory(
                Path.Combine(game, "natives"));

            await File.WriteAllTextAsync(
                Path.Combine(versionFolder, version.Id + ".json"),
                version.Json);

            VersionStatusText.Text =
                "Скачивание игрового клиента...";

            await DownloadFileAsync(
                version.ClientDownloadUrl,
                Path.Combine(versionFolder, version.Id + ".jar"),
                version.ClientSha1);

            using JsonDocument document =
                JsonDocument.Parse(version.Json);

            JsonElement root = document.RootElement;

            if (root.TryGetProperty(
                "libraries", out JsonElement libraries) &&
                libraries.ValueKind == JsonValueKind.Array)
            {
                int count = 0;

                foreach (JsonElement library
                    in libraries.EnumerateArray())
                {
                    if (!IsLibraryAllowed(library))
                        continue;

                    if (library.TryGetProperty(
                        "downloads", out JsonElement downloads))
                    {
                        if (downloads.TryGetProperty(
                            "artifact", out JsonElement artifact))
                        {
                            await DownloadLibraryAsync(
                                artifact, game);
                        }

                        if (library.TryGetProperty(
                            "natives", out JsonElement natives))
                        {
                            string osKey = GetNativeOsKey();

                            if (natives.TryGetProperty(
                                osKey, out JsonElement nativeElement) &&
                                downloads.TryGetProperty(
                                "classifiers", out JsonElement classifiers))
                            {
                                string classifier =
                                    (nativeElement.GetString() ?? "")
                                    .Replace(
                                        "${arch}",
                                        Environment.Is64BitOperatingSystem
                                            ? "64" : "32");

                                if (classifiers.TryGetProperty(
                                    classifier,
                                    out JsonElement nativeArtifact))
                                {
                                    string nativeFile =
                                        await DownloadLibraryAsync(
                                            nativeArtifact, game);

                                    ExtractNativeFiles(
                                        nativeFile,
                                        Path.Combine(game, "natives"));
                                }
                            }
                        }
                    }

                    count++;

                    if (count % 5 == 0)
                        VersionStatusText.Text =
                            $"Загрузка библиотек: {count}";
                }
            }
                        if (root.TryGetProperty(
                "assetIndex", out JsonElement assetIndex))
            {
                await DownloadAssetsAsync(assetIndex, game);
            }

            string instanceInfo = JsonSerializer.Serialize(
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
                Path.Combine(instance, "instance.json"),
                instanceInfo);

            VersionStatusText.Text =
                $"Minecraft {version.Id} установлен.";
        }

        private async Task DownloadAssetsAsync(
            JsonElement assetIndex, string game)
        {
            string indexId = GetJsonString(assetIndex, "id");
            string indexUrl = GetJsonString(assetIndex, "url");

            if (string.IsNullOrWhiteSpace(indexId) ||
                !IsHttpsUrl(indexUrl))
                throw new InvalidDataException(
                    "Некорректный индекс игровых ресурсов.");

            string indexes = Path.Combine(
                game, "assets", "indexes");

            Directory.CreateDirectory(indexes);

            string indexPath = Path.Combine(
                indexes, indexId + ".json");

            VersionStatusText.Text =
                "Загрузка списка игровых ресурсов...";

            await DownloadFileAsync(indexUrl, indexPath, "");

            using JsonDocument document = JsonDocument.Parse(
                await File.ReadAllTextAsync(indexPath));

            JsonElement objects =
                document.RootElement.GetProperty("objects");

            int total = objects.EnumerateObject().Count();
            int completed = 0;

            foreach (JsonProperty asset in objects.EnumerateObject())
            {
                string hash = GetJsonString(asset.Value, "hash");

                if (hash.Length != 40 ||
                    !hash.All(Uri.IsHexDigit))
                    continue;

                string relative = Path.Combine(hash[..2], hash);

                string destination = Path.Combine(
                    game, "assets", "objects", relative);

                string url =
                    "https://resources.download.minecraft.net/" +
                    hash[..2] + "/" + hash;

                await DownloadFileAsync(url, destination, hash);

                completed++;

                if (completed % 100 == 0)
                    VersionStatusText.Text =
                        $"Ресурсы: {completed} / {total}";
            }
        }

        private async Task<string> DownloadLibraryAsync(
            JsonElement artifact, string game)
        {
            string url = GetJsonString(artifact, "url");
            string path = GetJsonString(artifact, "path");
            string sha1 = GetJsonString(artifact, "sha1");

            if (!IsHttpsUrl(url) ||
                string.IsNullOrWhiteSpace(path))
                throw new InvalidDataException(
                    "Некорректные данные библиотеки.");

            string libraryRoot = Path.GetFullPath(
                Path.Combine(game, "libraries")) +
                Path.DirectorySeparatorChar;

            string destination = Path.GetFullPath(
                Path.Combine(game, "libraries", path));

            if (!destination.StartsWith(
                libraryRoot, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException(
                    "Недопустимый путь библиотеки.");

            await DownloadFileAsync(url, destination, sha1);

            return destination;
        }

        private async Task DownloadFileAsync(
            string url, string destination, string expectedSha1)
        {
            if (!IsHttpsUrl(url))
                throw new InvalidDataException(
                    "Разрешены только HTTPS-ссылки.");

            Directory.CreateDirectory(
                Path.GetDirectoryName(destination)!);

            if (File.Exists(destination))
            {
                if (string.IsNullOrWhiteSpace(expectedSha1) ||
                    string.Equals(
                        GetFileSha1(destination), expectedSha1,
                        StringComparison.OrdinalIgnoreCase))
                    return;

                File.Delete(destination);
            }

            string temporary = destination + ".download";

            try
            {
                using HttpResponseMessage response =
                    await Http.GetAsync(
                        url, HttpCompletionOption.ResponseHeadersRead);

                response.EnsureSuccessStatusCode();

                await using Stream input =
                    await response.Content.ReadAsStreamAsync();

                await using FileStream output = new FileStream(
                    temporary, FileMode.Create,
                    FileAccess.Write, FileShare.None);

                await input.CopyToAsync(output);
                await output.FlushAsync();
                output.Close();

                if (!string.IsNullOrWhiteSpace(expectedSha1) &&
                    !string.Equals(
                        GetFileSha1(temporary), expectedSha1,
                        StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException(
                        "Проверка SHA-1 не пройдена: " + destination);

                File.Move(temporary, destination, true);
            }
            finally
            {
                if (File.Exists(temporary))
                    File.Delete(temporary);
            }
        }
                private static string GetFileSha1(string path)
        {
            using SHA1 sha1 = SHA1.Create();
            using FileStream stream = File.OpenRead(path);

            return Convert.ToHexString(
                sha1.ComputeHash(stream)).ToLowerInvariant();
        }

        private static string GetNativeOsKey()
        {
            if (OperatingSystem.IsWindows())
                return "windows";

            if (OperatingSystem.IsLinux())
                return "linux";

            if (OperatingSystem.IsMacOS())
                return "osx";

            return "";
        }

        private static bool IsLibraryAllowed(JsonElement library)
        {
            if (!library.TryGetProperty(
                "rules", out JsonElement rules))
                return true;

            bool allowed = false;
            string currentOs = GetNativeOsKey();

            foreach (JsonElement rule in rules.EnumerateArray())
            {
                string action = GetJsonString(rule, "action");
                bool matches = true;

                if (rule.TryGetProperty(
                    "os", out JsonElement os) &&
                    os.TryGetProperty(
                    "name", out JsonElement name))
                    matches = name.GetString() == currentOs;

                if (rule.TryGetProperty("features", out _))
                    matches = false;

                if (matches)
                    allowed = action == "allow";
            }

            return allowed;
        }

        private static void ExtractNativeFiles(
            string archivePath, string destination)
        {
            Directory.CreateDirectory(destination);

            using ZipArchive archive =
                ZipFile.OpenRead(archivePath);

            string root = Path.GetFullPath(destination) +
                Path.DirectorySeparatorChar;

            foreach (ZipArchiveEntry entry in archive.Entries)
            {
                if (entry.FullName.StartsWith(
                    "META-INF/", StringComparison.OrdinalIgnoreCase))
                    continue;

                string target = Path.GetFullPath(
                    Path.Combine(destination, entry.FullName));

                if (!target.StartsWith(
                    root, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException(
                        "Недопустимый путь в архиве natives.");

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

        private void UpdateInstalledVersionsText()
        {
            if (_installedVersionsText == null)
                return;

            if (!Directory.Exists(InstancesDirectory))
            {
                _installedVersionsText.Text =
                    "Установленных версий пока нет.";
                return;
            }

            string[] installed = Directory.GetDirectories(
                InstancesDirectory)
                .Where(path => File.Exists(
                    Path.Combine(path, "instance.json")))
                .Select(Path.GetFileName)
                .Where(name => !string.IsNullOrWhiteSpace(name))
                .ToArray()!;

            _installedVersionsText.Text =
                installed.Length == 0
                    ? "Установленных версий пока нет."
                    : "Установленные версии: " +
                      string.Join(", ", installed);
        }
    }

    public class MinecraftVersion
    {
        public string Id { get; set; } = "";
        public string Type { get; set; } = "";
        public string DisplayName { get; set; } = "";
        public string JsonUrl { get; set; } = "";
        public string Json { get; set; } = "";
        public string MainClass { get; set; } = "";
        public int? JavaMajorVersion { get; set; }
        public int LibraryCount { get; set; }
        public string ClientDownloadUrl { get; set; } = "";
        public string ClientSha1 { get; set; } = "";
        public long? ClientSize { get; set; }
    }
}
