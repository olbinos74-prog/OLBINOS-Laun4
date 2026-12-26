
using System;
using System.Collections.Generic;
using System.IO;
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

        private const string VersionManifestUrl =
            "https://piston-meta.mojang.com/mc/game/version_manifest_v2.json";

        private bool _languageSelectorReady;
        private string _versionStatusKey = "VersionWaiting";
        private int _loadedVersionCount;
        private bool _versionsLoaded;
        private int _versionDetailsRequestId;
        private bool _installationRunning;

        private List<MinecraftVersion> _versions = new();

        private string InstancesDirectory =>
            Path.Combine(
                Environment.GetFolderPath(
                    Environment.SpecialFolder.ApplicationData),
                "OLBINOS-Laun4",
                "Instances");

        public MainWindow()
        {
            LanguageService.Initialize();
            InitializeComponent();

            VersionComboBox.SelectionChanged +=
                VersionComboBox_SelectionChanged;
        }

        private string GetLanguageText(string key)
        {
            return Application.Current.TryFindResource(key)?.ToString()
                ?? key;
        }

        private void UpdateVersionStatusText()
        {
            if (_versionStatusKey == "VersionCountFormat"
                && _versionsLoaded)
            {
                VersionStatusText.Text = string.Format(
                    GetLanguageText(_versionStatusKey),
                    _loadedVersionCount);
            }
            else
            {
                VersionStatusText.Text =
                    GetLanguageText(_versionStatusKey);
            }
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
            {
                LanguageService.ChangeLanguage(language);
                UpdateVersionStatusText();
            }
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
            _versionStatusKey = "VersionLoading";
            _versionsLoaded = false;
            UpdateVersionStatusText();
            VersionComboBox.IsEnabled = false;

            try
            {
                string json =
                    await Http.GetStringAsync(VersionManifestUrl);

                using JsonDocument document =
                    JsonDocument.Parse(json);

                JsonElement root = document.RootElement;

                if (!root.TryGetProperty(
                    "versions", out JsonElement versionsElement) ||
                    versionsElement.ValueKind != JsonValueKind.Array)
                {
                    throw new InvalidDataException(
                        "Invalid Minecraft version manifest.");
                }

                _versions.Clear();

                foreach (JsonElement version
                    in versionsElement.EnumerateArray())
                {
                    string id = GetJsonString(version, "id");
                    string type = GetJsonString(version, "type");
                    string url = GetJsonString(version, "url");

                    if (string.IsNullOrWhiteSpace(id) ||
                        !Uri.TryCreate(url, UriKind.Absolute,
                            out Uri? parsedUrl) ||
                        parsedUrl.Scheme != Uri.UriSchemeHttps)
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
                        "No Minecraft versions found.");

                VersionComboBox.ItemsSource = _versions;
                VersionComboBox.DisplayMemberPath =
                    nameof(MinecraftVersion.DisplayName);

                VersionComboBox.SelectedIndex = 0;
                VersionComboBox.IsEnabled = true;

                _loadedVersionCount = _versions.Count;
                _versionsLoaded = true;
                _versionStatusKey = "VersionCountFormat";

                UpdateVersionStatusText();

                await LoadSelectedMinecraftVersionDetailsAsync();
            }
            catch (Exception ex)
            {
                _versionStatusKey = "VersionLoadFailed";
                _versionsLoaded = false;
                UpdateVersionStatusText();

                MessageBox.Show(
                    GetLanguageText("VersionErrorMessage") +
                    "\n\n" + GetLanguageText("CheckInternet") +
                    "\n\n" + GetLanguageText("ErrorDetails") +
                    ex.Message,
                    GetLanguageText("VersionErrorTitle"),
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
    }
}

namespace OLBINOS.Laun4
{
    public partial class MainWindow
    {
        private async Task LoadSelectedMinecraftVersionDetailsAsync()
        {
            if (VersionComboBox.SelectedItem
                is not MinecraftVersion selectedVersion)
                return;

            int requestId = ++_versionDetailsRequestId;

            try
            {
                VersionStatusText.Text =
                    $"Получение данных Minecraft {selectedVersion.Id}...";

                string json =
                    await Http.GetStringAsync(selectedVersion.JsonUrl);

                if (requestId != _versionDetailsRequestId)
                    return;

                using JsonDocument document =
                    JsonDocument.Parse(json);

                JsonElement root = document.RootElement;

                if (GetJsonString(root, "id") != selectedVersion.Id)
                    throw new InvalidDataException(
                        "Version identifier mismatch.");

                selectedVersion.MainClass =
                    GetJsonString(root, "mainClass");

                if (root.TryGetProperty(
                    "javaVersion", out JsonElement javaElement) &&
                    javaElement.TryGetProperty(
                    "majorVersion", out JsonElement majorElement) &&
                    majorElement.TryGetInt32(out int major))
                {
                    selectedVersion.JavaMajorVersion = major;
                }

                if (root.TryGetProperty(
                    "libraries", out JsonElement libraries) &&
                    libraries.ValueKind == JsonValueKind.Array)
                {
                    selectedVersion.LibraryCount =
                        libraries.GetArrayLength();
                }

                if (root.TryGetProperty(
                    "downloads", out JsonElement downloads) &&
                    downloads.TryGetProperty(
                    "client", out JsonElement client))
                {
                    selectedVersion.ClientDownloadUrl =
                        GetJsonString(client, "url");

                    selectedVersion.ClientSha1 =
                        GetJsonString(client, "sha1");

                    if (client.TryGetProperty(
                        "size", out JsonElement size) &&
                        size.TryGetInt64(out long clientSize))
                    {
                        selectedVersion.ClientSize = clientSize;
                    }
                }

                VersionStatusText.Text =
                    $"Minecraft {selectedVersion.Id} | " +
                    $"Java: {selectedVersion.JavaMajorVersion?.ToString() ?? "—"} | " +
                    $"Библиотек: {selectedVersion.LibraryCount} | " +
                    "Данные получены.";
            }
            catch (Exception ex)
            {
                if (requestId != _versionDetailsRequestId)
                    return;

                VersionStatusText.Text =
                    $"Ошибка получения данных {selectedVersion.Id}.";

                MessageBox.Show(ex.Message,
                    "Minecraft", MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
        }

        // Установка выбранной версии Minecraft.
        // Вызывается после подключения кнопки установки в XAML.
        private async Task InstallSelectedMinecraftVersionAsync()
        {
            if (_installationRunning)
                return;

            if (VersionComboBox.SelectedItem
                is not MinecraftVersion version)
                return;

            _installationRunning = true;

            try
            {
                await LoadSelectedMinecraftVersionDetailsAsync();

                if (string.IsNullOrWhiteSpace(version.MainClass))
                    throw new InvalidDataException(
                        "Не удалось получить MainClass.");

                if (!Uri.TryCreate(
                    version.ClientDownloadUrl,
                    UriKind.Absolute, out Uri? downloadUri) ||
                    downloadUri.Scheme != Uri.UriSchemeHttps)
                {
                    throw new InvalidDataException(
                        "Некорректная ссылка Minecraft.");
                }

                string instanceDirectory = Path.Combine(
                    InstancesDirectory, version.Id);

                string gameDirectory = Path.Combine(
                    instanceDirectory, ".minecraft");

                Directory.CreateDirectory(gameDirectory);
                Directory.CreateDirectory(
                    Path.Combine(gameDirectory, "versions",
                        version.Id));

                string versionDirectory = Path.Combine(
                    gameDirectory, "versions", version.Id);

                string jarPath = Path.Combine(
                    versionDirectory, version.Id + ".jar");

                VersionStatusText.Text =
                    $"Скачивание Minecraft {version.Id}...";

                byte[] data =
                    await Http.GetByteArrayAsync(downloadUri);

                if (!string.IsNullOrWhiteSpace(version.ClientSha1))
                {
                    using SHA1 sha1 = SHA1.Create();

                    string actualHash = Convert.ToHexString(
                        sha1.ComputeHash(data)).ToLowerInvariant();

                    if (!string.Equals(
                        actualHash, version.ClientSha1,
                        StringComparison.OrdinalIgnoreCase))
                    {
                        throw new InvalidDataException(
                            "SHA-1 скачанного файла не совпадает.");
                    }
                }

                await File.WriteAllBytesAsync(jarPath, data);

                string json = await Http.GetStringAsync(
                    version.JsonUrl);

                string jsonPath = Path.Combine(
                    versionDirectory, version.Id + ".json");

                await File.WriteAllTextAsync(jsonPath, json);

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
                    Path.Combine(instanceDirectory,
                        "instance.json"), instanceInfo);

                VersionStatusText.Text =
                    $"Minecraft {version.Id}: файлы сохранены.";
                
                MessageBox.Show(
                    "Клиентский файл и JSON сохранены.\n" +
                    "Для полноценной установки ещё необходимы " +
                    "библиотеки, assets и настройка запуска.",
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
            }
        }
    }

    public class MinecraftVersion
    {
        public string Id { get; set; } = "";
        public string Type { get; set; } = "";
        public string DisplayName { get; set; } = "";
        public string JsonUrl { get; set; } = "";
        public string MainClass { get; set; } = "";
        public int? JavaMajorVersion { get; set; }
        public int LibraryCount { get; set; }
        public string ClientDownloadUrl { get; set; } = "";
        public string ClientSha1 { get; set; } = "";
        public long? ClientSize { get; set; }
    }
}

