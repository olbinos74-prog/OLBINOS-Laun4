
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using OLBINOS.Laun4.Services;

namespace OLBINOS.Laun4
{
    public partial class MainWindow : Window
    {
        private static readonly HttpClient Http = new();

        private const string ManifestUrl =
            "https://piston-meta.mojang.com/mc/game/version_manifest_v2.json";

        private readonly MinecraftInstallationService _installationService = new();

        private bool _languageSelectorReady;
        private bool _versionsLoaded;
        private bool _installationRunning;
        private int _versionDetailsRequestId;
        private int _loadedVersionCount;
        private string _versionStatusKey = "VersionWaiting";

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

            CreateInstallationControls();
        }

        private string GetLanguageText(string key)
        {
            return Application.Current.TryFindResource(key)?.ToString()
                ?? key;
        }

        private void CreateInstallationControls()
        {
            if (LogicalTreeHelper.GetParent(VersionStatusText)
                is not StackPanel panel)
                return;

            _installButton = new Button
            {
                Content = "УСТАНОВИТЬ ВЫБРАННУЮ ВЕРСИЮ",
                Width = 300,
                Height = 48,
                Margin = new Thickness(0, 15, 0, 5),
                IsEnabled = false,
                Style = FindResource("PlayButtonStyle") as Style
            };

            _installButton.Click += InstallButton_Click;

            int index = panel.Children.IndexOf(VersionStatusText);
            panel.Children.Insert(index + 1, _installButton);

            _installedVersionsText = new TextBlock
            {
                Foreground =
                    System.Windows.Media.Brushes.LightGray,
                FontSize = 11,
                TextAlignment = TextAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 10, 0, 0)
            };

            panel.Children.Insert(index + 2, _installedVersionsText);
            UpdateInstalledVersionsText();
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

            if (_installButton != null)
                _installButton.IsEnabled = false;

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
                string json = await Http.GetStringAsync(ManifestUrl);

                using JsonDocument document = JsonDocument.Parse(json);
                JsonElement root = document.RootElement;

                if (!root.TryGetProperty(
                    "versions", out JsonElement versionsElement) ||
                    versionsElement.ValueKind != JsonValueKind.Array)
                    throw new InvalidDataException(
                        "В манифесте отсутствует список версий.");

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

                using JsonDocument document = JsonDocument.Parse(json);
                JsonElement root = document.RootElement;

                if (GetJsonString(root, "id") != version.Id)
                    throw new InvalidDataException(
                        "Идентификатор версии не совпадает.");

                version.MainClass = GetJsonString(root, "mainClass");
                version.Json = json;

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
                    _installButton.IsEnabled = !_installationRunning;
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
                    ex.Message, "Minecraft",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
        }

        private async void InstallButton_Click(
            object sender, RoutedEventArgs e)
        {
            if (_installationRunning ||
                VersionComboBox.SelectedItem is not MinecraftVersion version)
                return;

            _installationRunning = true;

            if (_installButton != null)
                _installButton.IsEnabled = false;

            try
            {
                await LoadSelectedMinecraftVersionDetailsAsync();

                if (string.IsNullOrWhiteSpace(version.Json) ||
                    string.IsNullOrWhiteSpace(version.ClientDownloadUrl))
                    throw new InvalidDataException(
                        "Данные выбранной версии неполные.");

                var progress = new Progress<string>(status =>
                {
                    VersionStatusText.Text = status;
                });

                await _installationService.InstallAsync(
                    version, InstancesDirectory, progress);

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
                    ex.Message, "Ошибка установки",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
            finally
            {
                _installationRunning = false;

                if (_installButton != null)
                    _installButton.IsEnabled =
                        _versionsLoaded &&
                        VersionComboBox.SelectedItem is MinecraftVersion;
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
