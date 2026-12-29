using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Diagnostics;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using Microsoft.VisualBasic.FileIO;
using OLBINOS.Laun4.Services;
using OLBINOS.Laun4.Models;
using CmlLib.Core;
using CmlLib.Core.Auth.Microsoft;
using CmlLib.Core.Auth;
using CmlLib.Core.ProcessBuilder;

namespace OLBINOS.Laun4
{
    public partial class MainWindow : Window
    {
        private static readonly HttpClient Http = new HttpClient();
        private readonly List<GameConsoleWindow> _gameConsoleWindows = new();
        private readonly List<Process> _activeGameProcesses = new();

        private const string ManifestUrl =
            "https://piston-meta.mojang.com/mc/game/version_manifest_v2.json";

        private bool _languageSelectorReady;
        private bool _versionsLoaded;
        private bool _installationRunning;
        private int _versionDetailsRequestId;
        private int _loaderCompatibilityRequestId;
        private int _loadedVersionCount;
        private string _versionStatusKey = "VersionWaiting";

        private readonly List<MinecraftVersion> _versions = new();

        private Button? _playButton;
        private bool _updatingInstalledInstances;
        private string? _selectedInstanceId;
        private readonly List<InstalledMinecraftInstance> _installedInstances = new();
        private readonly HashSet<string> _duplicatingInstanceIds = new();
        private JavaRuntimeSettings _javaSettings = JavaRuntimeService.Load();
        private bool _javaSettingsLoaded;
        private readonly List<MinecraftServer> _servers = new();
        private LauncherNotificationSettings _notificationSettings =
            LauncherNotificationSettingsService.Load();

        private string LauncherDataDirectory =>
            Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "OLBINOS-Laun4");

        private string ServersFilePath => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "OLBINOS-Laun4", "servers.json");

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
            _servers.AddRange(ServerRepository.LoadAll(ServersFilePath));
            SettingsDataPathText.Text = LauncherDataDirectory;
            SettingsInstancesPathText.Text = InstancesDirectory;
            NotifyDownloadCompleteCheckBox.IsChecked =
                _notificationSettings.NotifyOnDownloadComplete;
            NotifyErrorsCheckBox.IsChecked =
                _notificationSettings.NotifyOnErrors;
            UpdateResponsiveLayout();
        }

        private void NotificationSetting_Changed(object sender, RoutedEventArgs e)
        {
            _notificationSettings.NotifyOnDownloadComplete =
                NotifyDownloadCompleteCheckBox.IsChecked == true;
            _notificationSettings.NotifyOnErrors =
                NotifyErrorsCheckBox.IsChecked == true;

            try
            {
                LauncherNotificationSettingsService.Save(_notificationSettings);
            }
            catch (Exception ex)
            {
                MessageBox.Show(
                    GetLanguageText("LauncherNotificationSaveError") + "\n\n" + ex.Message,
                    GetLanguageText("LauncherSettingsTitle"),
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
        }

        private string GetLanguageText(string key)
        {
            return Application.Current.TryFindResource(key)?.ToString()
                ?? key;
        }

        // Используем существующую кнопку из XAML.
        // Новая кнопка программно НЕ создаётся.
        private void CreateInstallationControls()
        {
            _playButton = FindName("PlayButton") as Button;

            if (_playButton == null)
                return;

            _playButton.SetResourceReference(ContentControl.ContentProperty, "InstallButton");
            _playButton.IsEnabled = false;
            _playButton.Click += InstallButton_Click;

            InstalledInstancesComboBox.DisplayMemberPath =
                nameof(InstalledMinecraftInstance.DisplayName);
            UpdateInstalledVersionsText();
            UpdateInstallButtonState();
        }

        // LoaderComboBox contains exact compatible engine builds for the selected Minecraft version.
        private string SelectedEngine =>
            (LoaderComboBox.SelectedItem as LoaderOption)?.Engine ?? "Vanilla";

        private void LoaderComboBox_SelectionChanged(
            object sender, SelectionChangedEventArgs e)
        {
            UpdateInstallButtonState();
            if (VersionStatusText == null || !_versionsLoaded)
                return;

            if (SelectedEngine == "Vanilla")
                UpdateVersionStatusText();
            else
                VersionStatusText.Text = GetLanguageText("LoadersCompatibilityVerified");
        }

        private async Task UpdateLoaderCompatibilityAsync(string minecraftVersion)
        {
            int requestId = ++_loaderCompatibilityRequestId;
            LoaderComboBox.IsEnabled = false;
            LoaderComboBox.ItemsSource = null;
            VersionStatusText.Text = GetLanguageText("LoadersCompatibilityChecking");

            try
            {
                List<LoaderOption> options =
                    await LoaderCompatibilityService.GetOptionsAsync(minecraftVersion);

                if (requestId != _loaderCompatibilityRequestId ||
                    VersionComboBox.SelectedItem is not MinecraftVersion selected ||
                    selected.Id != minecraftVersion)
                    return;

                LoaderComboBox.ItemsSource = options;
                LoaderComboBox.DisplayMemberPath = nameof(LoaderOption.DisplayName);
                LoaderComboBox.SelectedIndex = 0;
                LoaderComboBox.IsEnabled = true;
                VersionStatusText.Text = GetLanguageText("LoadersCompatibilityVerified");
            }
            catch
            {
                if (requestId != _loaderCompatibilityRequestId)
                    return;

                LoaderComboBox.ItemsSource = new List<LoaderOption>
                {
                    new LoaderOption { Engine = "Vanilla", DisplayName = "Vanilla" }
                };
                LoaderComboBox.DisplayMemberPath = nameof(LoaderOption.DisplayName);
                LoaderComboBox.SelectedIndex = 0;
                LoaderComboBox.IsEnabled = true;
                VersionStatusText.Text = GetLanguageText("LoadersCompatibilityUnknown");
            }

            UpdateInstallButtonState();
        }

        private void UpdateInstallButtonState()
        {
            if (_playButton == null)
                return;

            _playButton.IsEnabled =
                !_installationRunning &&
                _versionsLoaded &&
                VersionComboBox.SelectedItem is MinecraftVersion version &&
                !string.IsNullOrWhiteSpace(version.ClientDownloadUrl) &&
                LoaderComboBox.SelectedItem is LoaderOption;
        }

        private void Window_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            UpdateResponsiveLayout();
        }

        private void UpdateResponsiveLayout()
        {
            if (BrandLogoImage == null || MainContentPanel == null ||
                SidebarColumn == null || SidebarMenuPanel == null)
                return;

            double windowWidth = ActualWidth > 0 ? ActualWidth : 1200;
            double windowHeight = ActualHeight > 0 ? ActualHeight : 760;

            // Horizontal resizing controls the sidebar/content width.
            // Vertical resizing also scales the logo, menu buttons and central content.
            double widthScale = Math.Clamp(windowWidth / 1200.0, 0.85, 1.0);
            double heightScale = Math.Clamp(windowHeight / 760.0, 0.75, 1.0);
            double contentScale = Math.Min(widthScale, heightScale);

            SidebarColumn.Width = new GridLength(255 * widthScale);
            BrandLogoImage.Width = 153 * contentScale;
            BrandLogoImage.Height = 102 * contentScale;
            MainContentPanel.Width = 560 * widthScale;
            MainContentPanel.LayoutTransform = new System.Windows.Media.ScaleTransform(
                contentScale, contentScale);
            if (InstancesPagePanel != null)
            {
                InstancesPagePanel.Width = 440 * widthScale;
                InstancesPagePanel.LayoutTransform =
                    new System.Windows.Media.ScaleTransform(contentScale, contentScale);
            }
            if (ModsPagePanel != null)
            {
                ModsPagePanel.Width = 440 * widthScale;
                ModsPagePanel.LayoutTransform =
                    new System.Windows.Media.ScaleTransform(contentScale, contentScale);
            }
            if (JavaRamPagePanel != null)
            {
                JavaRamPagePanel.Width = 560 * widthScale;
                JavaRamPagePanel.LayoutTransform =
                    new System.Windows.Media.ScaleTransform(contentScale, contentScale);
            }
            if (SettingsPagePanel != null)
            {
                SettingsPagePanel.Width = 560 * widthScale;
                SettingsPagePanel.LayoutTransform =
                    new System.Windows.Media.ScaleTransform(contentScale, contentScale);
            }

            // Keep menu controls compact when the window is shortened.
            foreach (UIElement element in SidebarMenuPanel.Children)
            {
                if (element is Button menuButton)
                {
                    menuButton.FontSize = 15 * heightScale;
                    menuButton.Padding = new Thickness(
                        15 * widthScale, 10 * heightScale,
                        15 * widthScale, 10 * heightScale);
                    menuButton.Margin = new Thickness(
                        8 * widthScale, 5 * heightScale,
                        8 * widthScale, 5 * heightScale);
                }
            }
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

            UpdateResponsiveLayout();
            await LoadJavaSettingsAsync();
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
                if (SelectedEngine == "Vanilla")
                    UpdateVersionStatusText();
                else
                    VersionStatusText.Text = GetLanguageText("EngineInstallerComingSoon");
                UpdateInstalledVersionsText();
                if (InstalledInstancesComboBox.SelectedItem is InstalledMinecraftInstance selected)
                    ShowSelectedInstanceDetails(selected);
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

            if (_playButton != null)
                _playButton.IsEnabled = false;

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
                {
                    throw new InvalidDataException(
                        "В манифесте отсутствует список версий.");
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

                if (_playButton != null)
                    _playButton.IsEnabled = false;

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

                version.MainClass =
                    GetJsonString(root, "mainClass");

                version.Json = json;

                if (root.TryGetProperty(
                    "javaVersion", out JsonElement javaElement) &&
                    javaElement.TryGetProperty(
                    "majorVersion", out JsonElement majorElement) &&
                    majorElement.TryGetInt32(out int major))
                {
                    version.JavaMajorVersion = major;
                }

                if (root.TryGetProperty(
                    "libraries", out JsonElement libraries) &&
                    libraries.ValueKind == JsonValueKind.Array)
                {
                    version.LibraryCount =
                        libraries.GetArrayLength();
                }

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
                    {
                        version.ClientSize = clientSize;
                    }
                }

                if (string.IsNullOrWhiteSpace(version.MainClass))
                    throw new InvalidDataException(
                        "Не указан MainClass.");

                VersionStatusText.Text =
                    $"Minecraft {version.Id} | Java: " +
                    $"{version.JavaMajorVersion?.ToString() ?? "—"} | " +
                    $"Библиотек: {version.LibraryCount}";

                await UpdateLoaderCompatibilityAsync(version.Id);
                UpdateInstallButtonState();
            }
            catch (Exception ex)
            {
                if (requestId != _versionDetailsRequestId)
                    return;

                VersionStatusText.Text =
                    $"Ошибка получения данных {version.Id}.";

                if (_playButton != null)
                    _playButton.IsEnabled = false;

                MessageBox.Show(
                    ex.Message, "Minecraft",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
        }        // Нажатие существующей кнопки ИГРАТЬ.
        // Сейчас она выполняет установку выбранной версии.
        private async void InstallButton_Click(
            object sender, RoutedEventArgs e)
        {
            if (_installationRunning ||
                VersionComboBox.SelectedItem
                is not MinecraftVersion version)
                return;

            if (LoaderComboBox.SelectedItem is not LoaderOption selectedLoader)
                return;

            _installationRunning = true;

            if (_playButton != null)
                _playButton.IsEnabled = false;

            try
            {
                // Version details and compatible loader options are loaded
                // when the user selects a Minecraft version. Do not reload
                // them here: that refresh resets LoaderComboBox to Vanilla.
                if (string.IsNullOrWhiteSpace(version.Json) ||
                    string.IsNullOrWhiteSpace(
                        version.ClientDownloadUrl))
                {
                    throw new InvalidDataException(
                        "Данные выбранной версии ещё не загружены или неполные. " +
                        "Выберите версию Minecraft и дождитесь завершения загрузки данных.");
                }

                await InstallMinecraftAsync(version, selectedLoader);

                UpdateInstalledVersionsText();

                if (_notificationSettings.NotifyOnDownloadComplete)
                {
                    MessageBox.Show(
                        string.Format(GetLanguageText("LauncherDownloadCompleted"), version.Id),
                        "OLBINOS-Laun4",
                        MessageBoxButton.OK,
                        MessageBoxImage.Information);
                }
            }
            catch (Exception ex)
            {
                VersionStatusText.Text =
                    "Ошибка установки Minecraft.";

                if (_notificationSettings.NotifyOnErrors)
                {
                    MessageBox.Show(
                        ex.Message, GetLanguageText("LauncherSettingsTitle"),
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);
                }
            }
            finally
            {
                _installationRunning = false;

                if (_playButton != null)
                {
                    UpdateInstallButtonState();
                }
            }
        }

        private async Task InstallMinecraftAsync(
            MinecraftVersion version,
            LoaderOption selectedLoader)
        {
            // Каждая установка получает отдельный идентификатор.
            // Повторная установка той же версии не перезаписывает существующую сборку.
            string instanceId = Guid.NewGuid().ToString("N");
            string instance = Path.Combine(
                InstancesDirectory, instanceId);

            string game = Path.Combine(
                instance, ".minecraft");

            string versionFolder = Path.Combine(
                game, "versions", version.Id);

            Directory.CreateDirectory(versionFolder);
            Directory.CreateDirectory(
                Path.Combine(game, "libraries"));
            Directory.CreateDirectory(
                Path.Combine(game, "assets"));
            Directory.CreateDirectory(
                Path.Combine(game, "natives"));

            string jsonPath = Path.Combine(
                versionFolder, version.Id + ".json");

            string clientPath = Path.Combine(
                versionFolder, version.Id + ".jar");

            await File.WriteAllTextAsync(
                jsonPath, version.Json);

            VersionStatusText.Text =
                "Скачивание игрового клиента...";

            await DownloadFileAsync(
                version.ClientDownloadUrl,
                clientPath,
                version.ClientSha1);

            using JsonDocument document =
                JsonDocument.Parse(version.Json);

            JsonElement root = document.RootElement;

            JsonElement libraries =
                root.GetProperty("libraries");

            int libraryNumber = 0;

            foreach (JsonElement library
                in libraries.EnumerateArray())
            {
                if (!IsLibraryAllowed(library))
                    continue;

                if (library.TryGetProperty(
                    "downloads", out JsonElement downloads) &&
                    downloads.TryGetProperty(
                    "artifact", out JsonElement artifact))
                {
                    await DownloadLibraryAsync(
                        artifact, game, "Библиотеки");
                }

                if (library.TryGetProperty(
                    "natives", out JsonElement natives))
                {
                    string osKey = GetNativeOsKey();

                    if (natives.TryGetProperty(
                        osKey, out JsonElement nativeElement))
                    {
                        string classifier =
                            nativeElement.GetString() ?? "";

                        if (classifier.Length > 0 &&
                            library.TryGetProperty(
                            "downloads", out downloads) &&
                            downloads.TryGetProperty(
                            "classifiers",
                            out JsonElement classifiers))
                        {
                            classifier = classifier.Replace(
                                "${arch}",
                                Environment.Is64BitOperatingSystem
                                    ? "64" : "32");

                            if (classifiers.TryGetProperty(
                                classifier,
                                out JsonElement nativeArtifact))
                            {
                                string nativeFile =
                                    await DownloadLibraryAsync(
                                        nativeArtifact,
                                        game,
                                        "Natives");

                                ExtractNativeFiles(
                                    nativeFile,
                                    Path.Combine(
                                        game, "natives"));
                            }
                        }
                    }
                }

                libraryNumber++;

                if (libraryNumber % 5 == 0)
                {
                    VersionStatusText.Text =
                        $"Загрузка библиотек: {libraryNumber}";
                }
            }

            // Загрузка игровых ресурсов Minecraft.
            if (root.TryGetProperty(
                "assetIndex", out JsonElement assetIndex))
            {
                string indexId =
                    GetJsonString(assetIndex, "id");

                string indexUrl =
                    GetJsonString(assetIndex, "url");

                if (!string.IsNullOrWhiteSpace(indexId) &&
                    IsHttpsUrl(indexUrl))
                {
                    VersionStatusText.Text =
                        "Загрузка списка игровых ресурсов...";

                    string indexes = Path.Combine(
                        game, "assets", "indexes");

                    Directory.CreateDirectory(indexes);

                    string indexPath = Path.Combine(
                        indexes, indexId + ".json");

                    await DownloadFileAsync(
                        indexUrl, indexPath, "");

                    using JsonDocument assetDocument =
                        JsonDocument.Parse(
                            await File.ReadAllTextAsync(indexPath));

                    JsonElement objects =
                        assetDocument.RootElement
                            .GetProperty("objects");

                    int total =
                        objects.EnumerateObject().Count();

                    int completed = 0;

                    foreach (JsonProperty asset
                        in objects.EnumerateObject())
                    {
                        string hash = GetJsonString(
                            asset.Value, "hash");

                        if (hash.Length != 40 ||
                            !hash.All(Uri.IsHexDigit))
                            continue;

                        string relative = Path.Combine(
                            hash[..2], hash);

                        string objectPath = Path.Combine(
                            game, "assets", "objects", relative);

                        string objectUrl =
                            "https://resources.download.minecraft.net/" +
                            hash[..2] + "/" + hash;

                        await DownloadFileAsync(
                            objectUrl, objectPath, hash);

                        completed++;

                        if (completed % 100 == 0)
                        {
                            VersionStatusText.Text =
                                $"Ресурсы: {completed} / {total}";
                        }
                    }
                }
            }

            // Устанавливаем выбранный загрузчик в каталог только этой сборки.
            // Профиль и зависимости остаются внутри instance/.minecraft.
            VersionStatusText.Text = $"Установка {selectedLoader.Engine}...";
            string launchVersion = await LoaderInstallationService.InstallAsync(
                game, version.Id, selectedLoader);

            // Метаданные отдельной сборки.
            string instanceInfo = JsonSerializer.Serialize(
                new
                {
                    Id = instanceId,
                    Name = version.Id,
                    MinecraftVersion = version.Id,
                    Loader = selectedLoader.Engine,
                    LoaderVersion = selectedLoader.Version,
                    LaunchVersion = launchVersion,
                    Type = version.Type,
                    Installed = DateTime.UtcNow,
                    MainClass = version.MainClass,
                    JavaMajorVersion =
                        version.JavaMajorVersion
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

        private static bool IsHttpsUrl(string url)
        {
            return Uri.TryCreate(
                url, UriKind.Absolute, out Uri? uri) &&
                uri.Scheme == Uri.UriSchemeHttps;
        }

        private async Task<string> DownloadLibraryAsync(
            JsonElement artifact,
            string game,
            string status)
        {
            string url = GetJsonString(artifact, "url");
            string path = GetJsonString(artifact, "path");
            string sha1 = GetJsonString(artifact, "sha1");

            if (!IsHttpsUrl(url) ||
                string.IsNullOrWhiteSpace(path))
            {
                throw new InvalidDataException(
                    "Некорректные данные библиотеки.");
            }

            string destination = Path.GetFullPath(
                Path.Combine(game, "libraries", path));

            string libraryRoot = Path.GetFullPath(
                Path.Combine(game, "libraries")) +
                Path.DirectorySeparatorChar;

            if (!destination.StartsWith(
                libraryRoot,
                StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException(
                    "Недопустимый путь библиотеки.");
            }

            VersionStatusText.Text =
                "Загрузка: " + status;

            await DownloadFileAsync(
                url, destination, sha1);

            return destination;
        }        private async Task DownloadFileAsync(
            string url,
            string destination,
            string expectedSha1)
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
                        GetFileSha1(destination),
                        expectedSha1,
                        StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }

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

                await using FileStream output =
                    new FileStream(
                        temporary,
                        FileMode.Create,
                        FileAccess.Write,
                        FileShare.None);

                await input.CopyToAsync(output);
                await output.FlushAsync();
                output.Close();

                if (!string.IsNullOrWhiteSpace(expectedSha1) &&
                    !string.Equals(
                        GetFileSha1(temporary),
                        expectedSha1,
                        StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidDataException(
                        "Проверка SHA-1 не пройдена: " +
                        destination);
                }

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

        private static bool IsLibraryAllowed(
            JsonElement library)
        {
            if (!library.TryGetProperty(
                "rules", out JsonElement rules))
                return true;

            bool allowed = false;
            string currentOs = GetNativeOsKey();

            foreach (JsonElement rule in rules.EnumerateArray())
            {
                string action =
                    GetJsonString(rule, "action");

                bool matches = true;

                if (rule.TryGetProperty(
                    "os", out JsonElement os) &&
                    os.TryGetProperty(
                    "name", out JsonElement name))
                {
                    matches = name.GetString() == currentOs;
                }

                if (rule.TryGetProperty(
                    "features", out _))
                {
                    matches = false;
                }

                if (matches)
                    allowed = action == "allow";
            }

            return allowed;
        }

        private static void ExtractNativeFiles(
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
                    root,
                    StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidDataException(
                        "Недопустимый путь в архиве natives.");
                }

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

        private async Task LoadJavaSettingsAsync()
        {
            _javaSettings = JavaRuntimeService.Load();
            JavaAutoDetectCheckBox.IsChecked = _javaSettings.AutoDetectJava;
            JavaPathTextBox.Text = _javaSettings.JavaPath;
            JavaPathTextBox.IsEnabled = !_javaSettings.AutoDetectJava;
            JavaMinimumRamTextBox.Text = _javaSettings.MinimumRamMb.ToString();
            JavaMaximumRamTextBox.Text = _javaSettings.MaximumRamMb.ToString();
            JavaJvmArgumentsTextBox.Text = _javaSettings.ExtraJvmArguments;
            await RefreshJavaRuntimesAsync();
            _javaSettingsLoaded = true;
        }

        private async Task RefreshJavaRuntimesAsync()
        {
            JavaStatusText.Text = GetLanguageText("JavaScanning");
            RefreshJavaButton.IsEnabled = false;
            try
            {
                List<JavaRuntimeInfo> runtimes = await JavaRuntimeService.DiscoverAsync();
                if (!string.IsNullOrWhiteSpace(_javaSettings.JavaPath) &&
                    !runtimes.Any(item => string.Equals(item.ExecutablePath,
                        _javaSettings.JavaPath, StringComparison.OrdinalIgnoreCase)))
                {
                    JavaRuntimeInfo? saved = await JavaRuntimeService.ValidateAsync(_javaSettings.JavaPath);
                    if (saved != null)
                        runtimes.Insert(0, saved);
                }

                JavaRuntimeListBox.ItemsSource = null;
                JavaRuntimeListBox.ItemsSource = runtimes;
                JavaRuntimeListBox.SelectedItem = null;

                JavaStatusText.Text = runtimes.Count == 0
                    ? GetLanguageText("JavaNotFound")
                    : string.Format(GetLanguageText("JavaFoundFormat"), runtimes.Count);
                if (_javaSettings.AutoDetectJava && runtimes.Count > 0)
                    JavaStatusText.Text += " — " + runtimes[0].DisplayName;
            }
            catch (Exception ex)
            {
                JavaRuntimeListBox.ItemsSource = null;
                JavaStatusText.Text = GetLanguageText("JavaScanError") + " " + ex.Message;
            }
            finally
            {
                RefreshJavaButton.IsEnabled = true;
            }
        }

        private void JavaAutoDetectCheckBox_Changed(object sender, RoutedEventArgs e)
        {
            // Keep the entire settings panel interactive in both modes.
            if (JavaPathTextBox != null)
                JavaPathTextBox.IsEnabled = true;
        }

        private void JavaRuntimeListBox_SelectionChanged(
            object sender, SelectionChangedEventArgs e)
        {
            // Only react to an actual newly selected runtime. Clearing/rebinding
            // the list during a scan must not trigger another selection cycle.
            if (e.AddedItems.Count == 0 ||
                e.AddedItems[0] is not JavaRuntimeInfo runtime ||
                !IsLoaded)
                return;

            JavaPathTextBox.Text = runtime.ExecutablePath;
            JavaAutoDetectCheckBox.IsChecked = false;
            JavaPathTextBox.IsEnabled = true;
            JavaStatusText.Text = string.Format(GetLanguageText("JavaValidatedFormat"),
                runtime.Version, runtime.ExecutablePath);
        }

        private async void RefreshJavaButton_Click(object sender, RoutedEventArgs e)
        {
            await RefreshJavaRuntimesAsync();
        }

        private async void BrowseJavaButton_Click(object sender, RoutedEventArgs e)
        {
            OpenFileDialog dialog = new OpenFileDialog
            {
                Title = GetLanguageText("JavaBrowseTitle"),
                Filter = "Java executable (javaw.exe;java.exe)|javaw.exe;java.exe|All files (*.*)|*.*",
                CheckFileExists = true,
                Multiselect = false
            };
            if (dialog.ShowDialog(this) != true)
                return;

            JavaStatusText.Text = GetLanguageText("JavaChecking");
            JavaRuntimeInfo? runtime = await JavaRuntimeService.ValidateAsync(dialog.FileName);
            if (runtime == null)
            {
                JavaStatusText.Text = GetLanguageText("JavaInvalid");
                return;
            }

            var runtimes = JavaRuntimeListBox.ItemsSource is IEnumerable<JavaRuntimeInfo> current
                ? current.ToList()
                : new List<JavaRuntimeInfo>();
            if (!runtimes.Any(item => string.Equals(item.ExecutablePath,
                    runtime.ExecutablePath, StringComparison.OrdinalIgnoreCase)))
                runtimes.Add(runtime);

            JavaRuntimeListBox.ItemsSource = null;
            JavaRuntimeListBox.ItemsSource = runtimes
                .OrderByDescending(item => item.Version, StringComparer.OrdinalIgnoreCase)
                .ToList();
            JavaRuntimeListBox.SelectedItem = runtimes.FirstOrDefault(item =>
                string.Equals(item.ExecutablePath, runtime.ExecutablePath,
                    StringComparison.OrdinalIgnoreCase));
        }

        private async void SaveJavaSettingsButton_Click(object sender, RoutedEventArgs e)
        {
            if (!int.TryParse(JavaMinimumRamTextBox.Text, out int minimumRam) ||
                !int.TryParse(JavaMaximumRamTextBox.Text, out int maximumRam) ||
                minimumRam < 512 || maximumRam < minimumRam)
            {
                MessageBox.Show(GetLanguageText("JavaRamInvalid"),
                    GetLanguageText("JavaRamPageTitle"), MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                return;
            }

            int recommendedLimit = JavaRuntimeService.GetSafeMemoryLimitMb();
            if (maximumRam > recommendedLimit)
            {
                MessageBox.Show(string.Format(GetLanguageText("JavaRamTooHigh"),
                        recommendedLimit),
                    GetLanguageText("JavaRamPageTitle"), MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                return;
            }

            JavaRuntimeInfo? selectedRuntime = null;
            bool autoDetectJava = JavaAutoDetectCheckBox.IsChecked == true;
            string javaPath = autoDetectJava ? "" : JavaPathTextBox.Text.Trim();
            if (!autoDetectJava)
            {
                selectedRuntime = await JavaRuntimeService.ValidateAsync(javaPath);
                if (selectedRuntime == null)
                {
                    JavaStatusText.Text = GetLanguageText("JavaInvalid");
                    MessageBox.Show(GetLanguageText("JavaInvalid"),
                        GetLanguageText("JavaRamPageTitle"), MessageBoxButton.OK,
                        MessageBoxImage.Warning);
                    return;
                }
                javaPath = selectedRuntime.ExecutablePath;
            }

            if (selectedRuntime != null && !selectedRuntime.Is64Bit && maximumRam > 1024)
            {
                MessageBox.Show(GetLanguageText("Java32BitRamLimit"),
                    GetLanguageText("JavaRamPageTitle"), MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                return;
            }

            string extraArguments = JavaJvmArgumentsTextBox.Text ?? "";
            if (extraArguments.Split(new[] { '\r', '\n' },
                    StringSplitOptions.RemoveEmptyEntries)
                .Any(argument => argument.TrimStart().StartsWith("-Xms",
                    StringComparison.OrdinalIgnoreCase) ||
                    argument.TrimStart().StartsWith("-Xmx",
                    StringComparison.OrdinalIgnoreCase)))
            {
                MessageBox.Show(GetLanguageText("JavaJvmMemoryConflict"),
                    GetLanguageText("JavaRamPageTitle"), MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                return;
            }

            _javaSettings = new JavaRuntimeSettings
            {
                AutoDetectJava = autoDetectJava,
                JavaPath = javaPath,
                MinimumRamMb = minimumRam,
                MaximumRamMb = maximumRam,
                ExtraJvmArguments = extraArguments
            };
            try
            {
                JavaRuntimeService.Save(_javaSettings);
                JavaStatusText.Text = GetLanguageText("JavaSettingsSaved");
            }
            catch (Exception ex)
            {
                MessageBox.Show(GetLanguageText("JavaSettingsSaveError") + "\n\n" + ex.Message,
                    GetLanguageText("JavaRamPageTitle"), MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
        }

        private void NavHomeButton_Click(object sender, RoutedEventArgs e)
        {
            MainContentPanel.Visibility = Visibility.Collapsed;
            HomePagePanel.Visibility = Visibility.Visible;
            InstancesPagePanel.Visibility = Visibility.Collapsed;
            ModsPagePanel.Visibility = Visibility.Collapsed;
            JavaRamPagePanel.Visibility = Visibility.Collapsed;
            ServersPagePanel.Visibility = Visibility.Collapsed;
            SettingsPagePanel.Visibility = Visibility.Collapsed;
        }

        private void NavVersionsButton_Click(object sender, RoutedEventArgs e)
        {
            MainContentPanel.Visibility = Visibility.Visible;
            HomePagePanel.Visibility = Visibility.Collapsed;
            InstancesPagePanel.Visibility = Visibility.Collapsed;
            ModsPagePanel.Visibility = Visibility.Collapsed;
            JavaRamPagePanel.Visibility = Visibility.Collapsed;
            ServersPagePanel.Visibility = Visibility.Collapsed;
            SettingsPagePanel.Visibility = Visibility.Collapsed;
        }

        private void NavInstancesButton_Click(object sender, RoutedEventArgs e)
        {
            MainContentPanel.Visibility = Visibility.Collapsed;
            HomePagePanel.Visibility = Visibility.Collapsed;
            InstancesPagePanel.Visibility = Visibility.Visible;
            ModsPagePanel.Visibility = Visibility.Collapsed;
            UpdateInstalledInstanceCards();
            JavaRamPagePanel.Visibility = Visibility.Collapsed;
            ServersPagePanel.Visibility = Visibility.Collapsed;
            SettingsPagePanel.Visibility = Visibility.Collapsed;
        }

        private void NavModsButton_Click(object sender, RoutedEventArgs e)
        {
            MainContentPanel.Visibility = Visibility.Collapsed;
            HomePagePanel.Visibility = Visibility.Collapsed;
            InstancesPagePanel.Visibility = Visibility.Collapsed;
            ModsPagePanel.Visibility = Visibility.Visible;
            UpdateModsList();
            JavaRamPagePanel.Visibility = Visibility.Collapsed;
            ServersPagePanel.Visibility = Visibility.Collapsed;
            SettingsPagePanel.Visibility = Visibility.Collapsed;
        }

        private void NavJavaRamButton_Click(object sender, RoutedEventArgs e)
        {
            MainContentPanel.Visibility = Visibility.Collapsed;
            HomePagePanel.Visibility = Visibility.Collapsed;
            InstancesPagePanel.Visibility = Visibility.Collapsed;
            ModsPagePanel.Visibility = Visibility.Collapsed;
            JavaRamPagePanel.Visibility = Visibility.Visible;
            ServersPagePanel.Visibility = Visibility.Collapsed;
            SettingsPagePanel.Visibility = Visibility.Collapsed;
        }

        private void NavServersButton_Click(object sender, RoutedEventArgs e)
        {
            MainContentPanel.Visibility = Visibility.Collapsed;
            HomePagePanel.Visibility = Visibility.Collapsed;
            InstancesPagePanel.Visibility = Visibility.Collapsed;
            ModsPagePanel.Visibility = Visibility.Collapsed;
            JavaRamPagePanel.Visibility = Visibility.Collapsed;
            ServersPagePanel.Visibility = Visibility.Visible;
            UpdateServersPage();
            SettingsPagePanel.Visibility = Visibility.Collapsed;
        }


        private void NavSettingsButton_Click(object sender, RoutedEventArgs e)
        {
            MainContentPanel.Visibility = Visibility.Collapsed;
            HomePagePanel.Visibility = Visibility.Collapsed;
            InstancesPagePanel.Visibility = Visibility.Collapsed;
            ModsPagePanel.Visibility = Visibility.Collapsed;
            JavaRamPagePanel.Visibility = Visibility.Collapsed;
            ServersPagePanel.Visibility = Visibility.Collapsed;
            SettingsPagePanel.Visibility = Visibility.Visible;
            SettingsDataPathText.Text = LauncherDataDirectory;
            SettingsInstancesPathText.Text = InstancesDirectory;
        }

        private void CreateLauncherBackupButton_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new SaveFileDialog
            {
                Title = GetLanguageText("LauncherBackupCreateTitle"),
                Filter = "OLBINOS backup (*.olbinos-backup.json)|*.olbinos-backup.json|JSON files (*.json)|*.json",
                FileName = "OLBINOS-settings-backup.olbinos-backup.json",
                AddExtension = true,
                DefaultExt = ".olbinos-backup.json"
            };
            if (dialog.ShowDialog(this) != true) return;
            try
            {
                LauncherBackupService.CreateBackup(dialog.FileName, _servers);
                MessageBox.Show(GetLanguageText("LauncherBackupCreated"), GetLanguageText("LauncherSettingsTitle"), MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show(string.Format(GetLanguageText("LauncherBackupError"), ex.Message), GetLanguageText("LauncherSettingsTitle"), MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private async void RestoreLauncherBackupButton_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new OpenFileDialog
            {
                Title = GetLanguageText("LauncherBackupRestoreTitle"),
                Filter = "OLBINOS backup (*.olbinos-backup.json;*.json)|*.olbinos-backup.json;*.json|All files (*.*)|*.*",
                CheckFileExists = true,
                Multiselect = false
            };
            if (dialog.ShowDialog(this) != true) return;
            if (MessageBox.Show(GetLanguageText("LauncherBackupRestoreConfirm"), GetLanguageText("LauncherSettingsTitle"), MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
            try
            {
                LauncherBackupData backup = LauncherBackupService.RestoreBackup(dialog.FileName, ServersFilePath);
                _servers.Clear();
                _servers.AddRange(backup.Servers);
                if (FindName("LanguageComboBox") is ComboBox languageComboBox)
                    languageComboBox.SelectedIndex = LanguageService.CurrentLanguage switch { "en-US" => 1, "de-DE" => 2, _ => 0 };
                await LoadJavaSettingsAsync();
                UpdateServersPage();
                MessageBox.Show(GetLanguageText("LauncherBackupRestored"), GetLanguageText("LauncherSettingsTitle"), MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show(string.Format(GetLanguageText("LauncherBackupError"), ex.Message), GetLanguageText("LauncherSettingsTitle"), MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private async void ResetLauncherSettingsButton_Click(object sender, RoutedEventArgs e)
        {
            if (MessageBox.Show(GetLanguageText("LauncherBackupResetConfirm"), GetLanguageText("LauncherSettingsTitle"), MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
            try
            {
                LauncherBackupService.Reset(ServersFilePath);
                _servers.Clear();
                if (FindName("LanguageComboBox") is ComboBox languageComboBox) languageComboBox.SelectedIndex = 0;
                await LoadJavaSettingsAsync();
                UpdateServersPage();
                MessageBox.Show(GetLanguageText("LauncherBackupResetDone"), GetLanguageText("LauncherSettingsTitle"), MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show(string.Format(GetLanguageText("LauncherBackupError"), ex.Message), GetLanguageText("LauncherSettingsTitle"), MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void OpenDataFolderButton_Click(object sender, RoutedEventArgs e)
        {
            OpenLauncherFolder(LauncherDataDirectory);
        }

        private void OpenInstancesFolderButton_Click(object sender, RoutedEventArgs e)
        {
            OpenLauncherFolder(InstancesDirectory);
        }

        private void OpenLauncherFolder(string path)
        {
            try
            {
                Directory.CreateDirectory(path);
                Process.Start(new ProcessStartInfo
                {
                    FileName = path,
                    UseShellExecute = true
                });
            }
            catch (Exception ex)
            {
                MessageBox.Show(
                    string.Format(GetLanguageText("LauncherOpenFolderError"), ex.Message),
                    GetLanguageText("LauncherSettingsTitle"),
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
        }

        private void UpdateServersPage()
        {
            _servers.Sort((a, b) =>
                StringComparer.CurrentCultureIgnoreCase.Compare(a.Name, b.Name));

            ServerInstanceComboBox.ItemsSource = null;
            ServerInstanceComboBox.ItemsSource = _installedInstances;
            ServerInstanceComboBox.SelectedItem =
                _installedInstances.FirstOrDefault(item => item.Id == _selectedInstanceId)
                ?? _installedInstances.FirstOrDefault();
            ServerInstanceComboBox.IsEnabled = _installedInstances.Count > 0;

            ServersListPanel.Children.Clear();
            ServersEmptyText.Visibility = _servers.Count == 0
                ? Visibility.Visible : Visibility.Collapsed;

            foreach (MinecraftServer server in _servers)
            {
                Border card = new Border
                {
                    Background = new System.Windows.Media.SolidColorBrush(
                        System.Windows.Media.Color.FromRgb(32, 54, 56)),
                    CornerRadius = new CornerRadius(12),
                    Padding = new Thickness(16),
                    Margin = new Thickness(0, 0, 0, 10)
                };
                StackPanel content = new StackPanel();
                content.Children.Add(new TextBlock
                {
                    Text = server.Name,
                    Foreground = new System.Windows.Media.SolidColorBrush(
                        System.Windows.Media.Color.FromRgb(165, 232, 212)),
                    FontSize = 16,
                    FontWeight = FontWeights.Bold,
                    TextWrapping = TextWrapping.Wrap
                });
                content.Children.Add(new TextBlock
                {
                    Text = $"{server.Address}:{server.Port}",
                    Foreground = new System.Windows.Media.SolidColorBrush(
                        System.Windows.Media.Color.FromRgb(160, 189, 184)),
                    FontSize = 12,
                    Margin = new Thickness(0, 5, 0, 12)
                });

                Grid actions = new Grid();
                actions.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                actions.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
                actions.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                actions.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
                actions.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                Button connect = CreateServerActionButton("ServerConnectButton", true);
                connect.Tag = server;
                connect.Click += ConnectServerButton_Click;
                Grid.SetColumn(connect, 0);
                actions.Children.Add(connect);

                Button edit = CreateServerActionButton("ServerEditButton", false);
                edit.Tag = server;
                edit.Click += EditServerButton_Click;
                Grid.SetColumn(edit, 2);
                actions.Children.Add(edit);

                Button delete = CreateServerActionButton("ServerDeleteButton", false);
                delete.Tag = server;
                delete.Click += DeleteServerButton_Click;
                Grid.SetColumn(delete, 4);
                actions.Children.Add(delete);

                content.Children.Add(actions);
                card.Child = content;
                ServersListPanel.Children.Add(card);
            }
        }

        private Button CreateServerActionButton(string resourceKey, bool primary)
        {
            return new Button
            {
                Content = GetLanguageText(resourceKey),
                Height = 38,
                MinWidth = primary ? 0 : 82,
                Padding = new Thickness(12, 6, 12, 6),
                Background = new System.Windows.Media.SolidColorBrush(
                    primary
                        ? System.Windows.Media.Color.FromRgb(255, 166, 77)
                        : System.Windows.Media.Color.FromRgb(41, 70, 72)),
                Foreground = new System.Windows.Media.SolidColorBrush(
                    primary
                        ? System.Windows.Media.Color.FromRgb(69, 35, 13)
                        : System.Windows.Media.Color.FromRgb(66, 205, 181)),
                BorderBrush = new System.Windows.Media.SolidColorBrush(
                    System.Windows.Media.Color.FromRgb(66, 205, 181)),
                BorderThickness = primary ? new Thickness(0) : new Thickness(1),
                FontWeight = FontWeights.SemiBold,
                Cursor = System.Windows.Input.Cursors.Hand
            };
        }

        private void AddServerButton_Click(object sender, RoutedEventArgs e)
        {
            MinecraftServer? server = ShowServerEditorDialog(null);
            if (server == null)
                return;

            _servers.Add(server);
            SaveServers();
            UpdateServersPage();
        }

        private void EditServerButton_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as Button)?.Tag is not MinecraftServer current)
                return;

            MinecraftServer? updated = ShowServerEditorDialog(current);
            if (updated == null)
                return;

            int index = _servers.FindIndex(item => item.Id == current.Id);
            if (index < 0)
                return;

            _servers[index] = updated;
            SaveServers();
            UpdateServersPage();
        }

        private void DeleteServerButton_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as Button)?.Tag is not MinecraftServer server)
                return;

            MessageBoxResult answer = MessageBox.Show(
                string.Format(GetLanguageText("ServerDeleteConfirm"), server.Name),
                GetLanguageText("ServersPageTitle"),
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);
            if (answer != MessageBoxResult.Yes)
                return;

            _servers.RemoveAll(item => item.Id == server.Id);
            SaveServers();
            UpdateServersPage();
        }

        private async void ConnectServerButton_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as Button)?.Tag is not MinecraftServer server)
                return;

            if (ServerInstanceComboBox.SelectedItem is not InstalledMinecraftInstance instance)
            {
                MessageBox.Show(
                    GetLanguageText("ServerSelectInstance"),
                    GetLanguageText("ServersPageTitle"),
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
                return;
            }

            await LaunchInstanceAsync(instance, server);
        }

        private void SaveServers()
        {
            try
            {
                ServerRepository.SaveAll(ServersFilePath, _servers);
            }
            catch (Exception ex)
            {
                MessageBox.Show(
                    GetLanguageText("ServersSaveError") + "\n\n" + ex.Message,
                    GetLanguageText("ServersPageTitle"),
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
        }

        private MinecraftServer? ShowServerEditorDialog(MinecraftServer? existing)
        {
            MinecraftServer result = existing == null
                ? new MinecraftServer()
                : new MinecraftServer
                {
                    Id = existing.Id,
                    Name = existing.Name,
                    Address = existing.Address,
                    Port = existing.Port
                };

            Window dialog = new Window
            {
                Title = GetLanguageText(existing == null ? "ServerAddTitle" : "ServerEditTitle"),
                Owner = this,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                SizeToContent = SizeToContent.WidthAndHeight,
                ResizeMode = ResizeMode.NoResize,
                Background = new System.Windows.Media.SolidColorBrush(
                    System.Windows.Media.Color.FromRgb(23, 31, 34)),
                Foreground = System.Windows.Media.Brushes.White
            };

            StackPanel panel = new StackPanel { Width = 360, Margin = new Thickness(22) };
            TextBox nameBox = CreateServerEditorTextBox(result.Name);
            TextBox addressBox = CreateServerEditorTextBox(result.Address);
            TextBox portBox = CreateServerEditorTextBox(result.Port.ToString());

            void AddField(string labelKey, TextBox input)
            {
                panel.Children.Add(new TextBlock
                {
                    Text = GetLanguageText(labelKey),
                    Foreground = new System.Windows.Media.SolidColorBrush(
                        System.Windows.Media.Color.FromRgb(165, 232, 212)),
                    FontWeight = FontWeights.SemiBold,
                    Margin = new Thickness(0, 8, 0, 6)
                });
                panel.Children.Add(input);
            }

            AddField("ServerNameLabel", nameBox);
            AddField("ServerAddressLabel", addressBox);
            AddField("ServerPortLabel", portBox);

            StackPanel buttons = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 18, 0, 0)
            };
            Button save = new Button
            {
                Content = GetLanguageText("Save"),
                Width = 110,
                Height = 38,
                Margin = new Thickness(0, 0, 8, 0),
                Background = new System.Windows.Media.SolidColorBrush(
                    System.Windows.Media.Color.FromRgb(255, 166, 77)),
                Foreground = new System.Windows.Media.SolidColorBrush(
                    System.Windows.Media.Color.FromRgb(69, 35, 13)),
                BorderThickness = new Thickness(0),
                FontWeight = FontWeights.Bold
            };
            save.Click += (_, _) =>
            {
                string name = nameBox.Text.Trim();
                string address = addressBox.Text.Trim().Trim('[', ']');
                if (string.IsNullOrWhiteSpace(name) ||
                    !IsValidServerAddress(address) ||
                    !int.TryParse(portBox.Text.Trim(), out int port) ||
                    port < 1 || port > 65535)
                {
                    MessageBox.Show(
                        GetLanguageText("ServerInvalidInput"),
                        GetLanguageText("ServersPageTitle"),
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);
                    return;
                }

                result.Name = name;
                result.Address = address;
                result.Port = port;
                dialog.DialogResult = true;
            };
            Button cancel = new Button
            {
                Content = GetLanguageText("Cancel"),
                Width = 100,
                Height = 38,
                Background = new System.Windows.Media.SolidColorBrush(
                    System.Windows.Media.Color.FromRgb(41, 70, 72)),
                Foreground = new System.Windows.Media.SolidColorBrush(
                    System.Windows.Media.Color.FromRgb(66, 205, 181)),
                BorderBrush = new System.Windows.Media.SolidColorBrush(
                    System.Windows.Media.Color.FromRgb(66, 205, 181))
            };
            cancel.Click += (_, _) => dialog.DialogResult = false;
            buttons.Children.Add(save);
            buttons.Children.Add(cancel);
            panel.Children.Add(buttons);
            dialog.Content = panel;

            return dialog.ShowDialog() == true ? result : null;
        }

        private TextBox CreateServerEditorTextBox(string value)
        {
            return new TextBox
            {
                Text = value,
                Height = 40,
                Padding = new Thickness(10, 7, 10, 7),
                Background = new System.Windows.Media.SolidColorBrush(
                    System.Windows.Media.Color.FromRgb(41, 70, 72)),
                Foreground = new System.Windows.Media.SolidColorBrush(
                    System.Windows.Media.Color.FromRgb(255, 166, 77)),
                BorderBrush = new System.Windows.Media.SolidColorBrush(
                    System.Windows.Media.Color.FromRgb(66, 205, 181))
            };
        }

        private static bool IsValidServerAddress(string address)
        {
            if (string.IsNullOrWhiteSpace(address) ||
                address.Any(char.IsWhiteSpace) ||
                address.Contains('/') || address.Contains('\\'))
                return false;

            return Uri.CheckHostName(address) != UriHostNameType.Unknown;
        }

        private void UpdateModsList()
        {
            ModsListPanel.Children.Clear();

            InstalledMinecraftInstance? instance =
                _installedInstances.FirstOrDefault(item => item.Id == _selectedInstanceId);

            if (instance == null)
            {
                ModsInstanceNameText.Text = GetLanguageText("ModsNoInstanceSelected");
                ModsEmptyText.Text = GetLanguageText("ModsNoInstanceSelected");
                ModsEmptyText.Visibility = Visibility.Visible;
                return;
            }

            ModsInstanceNameText.Text = string.Format(
                GetLanguageText("ModsSelectedInstanceFormat"),
                instance.DisplayName);

            string gameDirectory = string.IsNullOrWhiteSpace(instance.GameDirectory)
                ? Path.Combine(instance.Directory, ".minecraft")
                : Path.GetFullPath(instance.GameDirectory);
            string modsDirectory = Path.Combine(gameDirectory, "mods");

            if (!Directory.Exists(modsDirectory))
            {
                ModsEmptyText.Text = GetLanguageText("ModsEmpty");
                ModsEmptyText.Visibility = Visibility.Visible;
                return;
            }

            List<ModFileInfo> mods = ModManagerService.GetMods(modsDirectory);
            ModsEmptyText.Visibility = mods.Count == 0
                ? Visibility.Visible : Visibility.Collapsed;
            ModsEmptyText.Text = GetLanguageText("ModsEmpty");

            foreach (ModFileInfo mod in mods)
            {
                Border item = new Border
                {
                    Background = new System.Windows.Media.SolidColorBrush(
                        System.Windows.Media.Color.FromRgb(32, 54, 56)),
                    CornerRadius = new CornerRadius(8),
                    Padding = new Thickness(14, 10, 14, 10),
                    Margin = new Thickness(0, 0, 0, 8)
                };

                StackPanel content = new StackPanel();
                CheckBox modToggle = new CheckBox
                {
                    Content = mod.DisplayName,
                    IsChecked = mod.IsEnabled,
                    Foreground = new System.Windows.Media.SolidColorBrush(
                        System.Windows.Media.Color.FromRgb(165, 232, 212)),
                    FontSize = 14,
                    FontWeight = FontWeights.SemiBold,
                    Margin = new Thickness(0, 0, 0, 4),
                    VerticalContentAlignment = VerticalAlignment.Center
                };
                modToggle.Checked += (_, _) => ToggleModEnabled(mod, true);
                modToggle.Unchecked += (_, _) => ToggleModEnabled(mod, false);
                content.Children.Add(modToggle);
                content.Children.Add(new TextBlock
                {
                    Text = string.Format(
                        GetLanguageText("ModInfoFormat"),
                        mod.Version,
                        mod.Loader,
                        mod.IsEnabled
                            ? GetLanguageText("ModEnabledStatus")
                            : GetLanguageText("ModDisabledStatus")),
                    Foreground = new System.Windows.Media.SolidColorBrush(
                        System.Windows.Media.Color.FromRgb(160, 189, 184)),
                    FontSize = 11,
                    Margin = new Thickness(22, 0, 0, 0),
                    TextWrapping = TextWrapping.Wrap
                });

                Button deleteModButton = new Button
                {
                    Content = GetLanguageText("DeleteModButton"),
                    Background = new System.Windows.Media.SolidColorBrush(
                        System.Windows.Media.Color.FromRgb(255, 166, 77)),
                    Foreground = new System.Windows.Media.SolidColorBrush(
                        System.Windows.Media.Color.FromRgb(23, 31, 34)),
                    BorderThickness = new Thickness(0),
                    Padding = new Thickness(12, 6, 12, 6),
                    Margin = new Thickness(22, 8, 0, 0),
                    HorizontalAlignment = HorizontalAlignment.Left,
                    Cursor = System.Windows.Input.Cursors.Hand
                };
                deleteModButton.Click += (_, _) => DeleteMod(mod, modsDirectory);
                content.Children.Add(deleteModButton);

                item.Child = content;
                ModsListPanel.Children.Add(item);
            }
        }

        private void ToggleModEnabled(ModFileInfo mod, bool enabled)
        {
            try
            {
                ModManagerService.SetEnabled(mod.FilePath, enabled);
                UpdateModsList();
            }
            catch (Exception ex)
            {
                MessageBox.Show(
                    GetLanguageText("ModToggleError") + "\n\n" + ex.Message,
                    GetLanguageText("ModsPageTitle"),
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                UpdateModsList();
            }
        }

        private void DeleteMod(ModFileInfo mod, string modsDirectory)
        {
            if (MessageBox.Show(
                string.Format(GetLanguageText("DeleteModConfirm"), mod.DisplayName),
                GetLanguageText("ModsPageTitle"),
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning) != MessageBoxResult.Yes)
                return;

            try
            {
                ModManagerService.DeleteMod(mod.FilePath, modsDirectory);
                UpdateModsList();
            }
            catch (Exception ex)
            {
                MessageBox.Show(
                    GetLanguageText("DeleteModError") + "\n\n" + ex.Message,
                    GetLanguageText("ModsPageTitle"),
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
        }

        private void AddModButton_Click(object sender, RoutedEventArgs e)
        {
            InstalledMinecraftInstance? instance =
                _installedInstances.FirstOrDefault(item => item.Id == _selectedInstanceId);

            if (instance == null)
            {
                MessageBox.Show(
                    GetLanguageText("ModsNoInstanceSelected"),
                    GetLanguageText("ModsPageTitle"),
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
                return;
            }

            try
            {
                string instancesRoot = Path.GetFullPath(InstancesDirectory)
                    .TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
                string instanceDirectory = Path.GetFullPath(instance.Directory);
                if (!instanceDirectory.StartsWith(
                    instancesRoot, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Invalid instance directory.");

                OpenFileDialog dialog = new OpenFileDialog
                {
                    Title = GetLanguageText("AddModDialogTitle"),
                    Filter = "JAR mod files (*.jar)|*.jar",
                    CheckFileExists = true,
                    Multiselect = false
                };

                if (dialog.ShowDialog(this) != true)
                    return;

                ModCompatibilityResult compatibility =
                    ModCompatibilityService.Check(
                        dialog.FileName,
                        instance.MinecraftVersion,
                        instance.Loader);

                string compatibilityDetails = string.Format(
                    GetLanguageText("ModCompatibilityDetails"),
                    string.IsNullOrWhiteSpace(compatibility.DetectedLoader)
                        ? GetLanguageText("ModCompatibilityUnknownValue")
                        : compatibility.DetectedLoader,
                    string.IsNullOrWhiteSpace(compatibility.MinecraftRequirement)
                        ? GetLanguageText("ModCompatibilityUnknownValue")
                        : compatibility.MinecraftRequirement,
                    instance.Loader,
                    instance.MinecraftVersion);

                if (compatibility.Status == ModCompatibilityStatus.Incompatible)
                {
                    if (MessageBox.Show(
                        string.Format(
                            GetLanguageText("ModCompatibilityIncompatible"),
                            compatibilityDetails) +
                            "\\n\\n" + GetLanguageText("ModCompatibilityAddAnyway"),
                        GetLanguageText("ModCompatibilityTitle"),
                        MessageBoxButton.YesNo,
                        MessageBoxImage.Warning) != MessageBoxResult.Yes)
                        return;
                }
                else if (compatibility.Status == ModCompatibilityStatus.Unknown &&
                    MessageBox.Show(
                        string.Format(
                            GetLanguageText("ModCompatibilityUnknown"),
                            compatibilityDetails),
                        GetLanguageText("ModCompatibilityTitle"),
                        MessageBoxButton.YesNo,
                        MessageBoxImage.Warning) != MessageBoxResult.Yes)
                    return;

                string gameDirectory = string.IsNullOrWhiteSpace(instance.GameDirectory)
                    ? Path.Combine(instanceDirectory, ".minecraft")
                    : Path.GetFullPath(instance.GameDirectory);
                string modsDirectory = Path.Combine(gameDirectory, "mods");
                Directory.CreateDirectory(modsDirectory);

                string destination = Path.Combine(
                    modsDirectory, Path.GetFileName(dialog.FileName));
                if (File.Exists(destination))
                {
                    MessageBox.Show(
                        GetLanguageText("ModAlreadyExists"),
                        GetLanguageText("ModsPageTitle"),
                        MessageBoxButton.OK,
                        MessageBoxImage.Information);
                    return;
                }

                File.Copy(dialog.FileName, destination);
                UpdateModsList();

                MessageBox.Show(
                    GetLanguageText("AddModSuccess"),
                    GetLanguageText("ModsPageTitle"),
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show(
                    GetLanguageText("AddModError") + "\n\n" + ex.Message,
                    GetLanguageText("ModsPageTitle"),
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
        }

        private void UpdateInstalledInstanceCards()
        {
            if (InstalledInstancesCardsPanel == null || InstancesEmptyText == null)
                return;

            InstalledInstancesCardsPanel.Children.Clear();
            InstancesEmptyText.Visibility = _installedInstances.Count == 0
                ? Visibility.Visible : Visibility.Collapsed;

            foreach (InstalledMinecraftInstance instance in _installedInstances)
            {
                bool isSelected = instance.Id == _selectedInstanceId;
                Border card = new Border
                {
                    Background = new System.Windows.Media.SolidColorBrush(
                        isSelected
                            ? System.Windows.Media.Color.FromRgb(41, 70, 72)
                            : System.Windows.Media.Color.FromRgb(32, 54, 56)),
                    BorderBrush = new System.Windows.Media.SolidColorBrush(
                        isSelected
                            ? System.Windows.Media.Color.FromRgb(255, 166, 77)
                            : System.Windows.Media.Color.FromRgb(66, 205, 181)),
                    BorderThickness = new Thickness(isSelected ? 2 : 1),
                    CornerRadius = new CornerRadius(12),
                    Padding = new Thickness(16),
                    Margin = new Thickness(0, 0, 0, 12)
                };

                Grid content = new Grid();
                content.ColumnDefinitions.Add(new ColumnDefinition
                {
                    Width = new GridLength(76)
                });
                content.ColumnDefinitions.Add(new ColumnDefinition
                {
                    Width = new GridLength(1, GridUnitType.Star)
                });

                Border iconFrame = new Border
                {
                    Width = 64,
                    Height = 64,
                    CornerRadius = new CornerRadius(8),
                    Background = new System.Windows.Media.SolidColorBrush(
                        System.Windows.Media.Color.FromRgb(23, 31, 34)),
                    ClipToBounds = true,
                    HorizontalAlignment = HorizontalAlignment.Left,
                    VerticalAlignment = VerticalAlignment.Top,
                    Child = CreateInstanceIcon(instance)
                };
                Grid.SetColumn(iconFrame, 0);

                StackPanel info = new StackPanel();
                TextBlock name = new TextBlock
                {
                    Text = instance.Name,
                    Foreground = System.Windows.Media.Brushes.White,
                    FontSize = 17,
                    FontWeight = FontWeights.SemiBold,
                    TextWrapping = TextWrapping.Wrap
                };
                string loaderDisplayName = string.IsNullOrWhiteSpace(instance.LoaderVersion)
                    ? instance.Loader
                    : $"{instance.Loader} {instance.LoaderVersion}";
                TextBlock details = new TextBlock
                {
                    Text = string.Format(
                        GetLanguageText("InstanceCardDetails"),
                        instance.MinecraftVersion, loaderDisplayName),
                    Foreground = new System.Windows.Media.SolidColorBrush(
                        System.Windows.Media.Color.FromRgb(160, 189, 184)),
                    FontSize = 12,
                    Margin = new Thickness(0, 6, 0, 10),
                    TextWrapping = TextWrapping.Wrap
                };
                Button select = new Button
                {
                    Content = GetLanguageText("OpenInstanceFolder"),
                    Tag = instance.Id,
                    Background = new System.Windows.Media.SolidColorBrush(
                        System.Windows.Media.Color.FromRgb(41, 70, 72)),
                    Foreground = new System.Windows.Media.SolidColorBrush(
                        System.Windows.Media.Color.FromRgb(255, 166, 77)),
                    BorderThickness = new Thickness(0),
                    Padding = new Thickness(12, 8, 12, 8),
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    Cursor = System.Windows.Input.Cursors.Hand
                };
                select.Click += (_, _) =>
                {
                    SelectInstance(instance.Id);
                    OpenInstanceFolder(instance);
                };

                // Clicking anywhere on the card selects it; double-click launches it.
                card.MouseLeftButtonDown += async (_, e) =>
                {
                    if (e.ClickCount == 2)
                    {
                        e.Handled = true;
                        await LaunchInstanceAsync(instance);
                    }
                    else
                    {
                        SelectInstance(instance.Id);
                    }
                };

                ContextMenu iconMenu = new ContextMenu();
                MenuItem openFolderMenuItem = new MenuItem
                {
                    Header = GetLanguageText("OpenInstanceFolder"),
                    Tag = instance.Id
                };
                openFolderMenuItem.Click += (_, _) => OpenInstanceFolder(instance);
                MenuItem openGameFolderMenuItem = new MenuItem
                {
                    Header = GetLanguageText("OpenGameFolder"),
                    Tag = instance.Id
                };
                openGameFolderMenuItem.Click += (_, _) => OpenGameFolder(instance);
                MenuItem renameMenuItem = new MenuItem
                {
                    Header = GetLanguageText("RenameInstance"),
                    Tag = instance.Id
                };
                renameMenuItem.Click += RenameInstance_Click;
                MenuItem changeMenuItem = new MenuItem
                {
                    Header = GetLanguageText("ChangeInstanceIcon"),
                    Tag = instance.Id
                };
                changeMenuItem.Click += ChangeInstanceIcon_Click;
                MenuItem duplicateMenuItem = new MenuItem
                {
                    Header = GetLanguageText("DuplicateInstance"),
                    Tag = instance.Id
                };
                duplicateMenuItem.Click += DuplicateInstance_Click;
                MenuItem exportMenuItem = new MenuItem
                {
                    Header = GetLanguageText("ExportInstance"),
                    Tag = instance.Id
                };
                exportMenuItem.Click += ExportInstance_Click;
                iconMenu.Items.Add(openFolderMenuItem);
                iconMenu.Items.Add(openGameFolderMenuItem);
                MenuItem changeLoaderMenuItem = new MenuItem
                {
                    Header = GetUpdateLoaderText("menu"),
                    Tag = instance.Id
                };
                changeLoaderMenuItem.Click += ChangeInstanceLoader_Click;
                iconMenu.Items.Add(changeLoaderMenuItem);
                iconMenu.Items.Add(renameMenuItem);
                iconMenu.Items.Add(duplicateMenuItem);
                iconMenu.Items.Add(exportMenuItem);
                iconMenu.Items.Add(changeMenuItem);
                MenuItem deleteMenuItem = new MenuItem
                {
                    Header = GetLanguageText("DeleteInstance"),
                    Tag = instance.Id
                };
                deleteMenuItem.Click += DeleteInstance_Click;
                iconMenu.Items.Add(deleteMenuItem);
                iconFrame.ContextMenu = iconMenu;

                info.Children.Add(name);
                info.Children.Add(details);
                info.Children.Add(select);
                Grid.SetColumn(info, 1);
                content.Children.Add(iconFrame);
                content.Children.Add(info);
                card.Child = content;
                InstalledInstancesCardsPanel.Children.Add(card);
            }
        }

        private async void ChangeInstanceLoader_Click(object sender, RoutedEventArgs e)
        {
            if (_installationRunning ||
                sender is not FrameworkElement element ||
                element.Tag is not string instanceId)
                return;

            if (_activeGameProcesses.Any(process => !process.HasExited))
            {
                MessageBox.Show(
                    GetUpdateLoaderText("game_running"),
                    GetUpdateLoaderText("title"),
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
                return;
            }

            InstalledMinecraftInstance? instance =
                _installedInstances.FirstOrDefault(item => item.Id == instanceId);
            if (instance == null)
                return;

            _installationRunning = true;
            UpdateInstallButtonState();

            try
            {
                List<LoaderOption> availableOptions =
                    await LoaderCompatibilityService.GetOptionsAsync(instance.MinecraftVersion);

                List<LoaderOption> loaderOptions = availableOptions
                    .Where(option =>
                        new[] { "Vanilla", "Forge", "NeoForge", "Fabric", "Quilt" }
                            .Contains(option.Engine, StringComparer.OrdinalIgnoreCase) &&
                        (string.Equals(option.Engine, "Vanilla", StringComparison.OrdinalIgnoreCase) ||
                         !string.IsNullOrWhiteSpace(option.Version)))
                    .ToList();

                if (loaderOptions.Count == 0)
                    throw new InvalidOperationException(GetUpdateLoaderText("versions_missing"));

                int currentOptionIndex = loaderOptions.FindIndex(option =>
                    string.Equals(option.Engine, instance.Loader, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(option.Version, instance.LoaderVersion, StringComparison.OrdinalIgnoreCase));

                ComboBox loaderSelector = new ComboBox
                {
                    ItemsSource = loaderOptions,
                    DisplayMemberPath = nameof(LoaderOption.DisplayName),
                    SelectedIndex = currentOptionIndex >= 0 ? currentOptionIndex : 0,
                    MinWidth = 300,
                    Margin = new Thickness(0, 8, 0, 16)
                };

                Button confirmButton = new Button
                {
                    Content = GetUpdateLoaderText("select"),
                    MinWidth = 110,
                    Padding = new Thickness(12, 6, 12, 6),
                    HorizontalAlignment = HorizontalAlignment.Right,
                    IsDefault = true
                };

                string currentLoaderDisplay = string.IsNullOrWhiteSpace(instance.LoaderVersion)
                    ? instance.Loader
                    : instance.Loader + " — " + instance.LoaderVersion;

                Window selectionWindow = new Window
                {
                    Title = GetUpdateLoaderText("title"),
                    Owner = this,
                    WindowStartupLocation = WindowStartupLocation.CenterOwner,
                    SizeToContent = SizeToContent.WidthAndHeight,
                    ResizeMode = ResizeMode.NoResize,
                    Background = new System.Windows.Media.SolidColorBrush(
                        System.Windows.Media.Color.FromRgb(32, 54, 56)),
                    Foreground = System.Windows.Media.Brushes.White,
                    Content = new StackPanel
                    {
                        Margin = new Thickness(20),
                        Children =
                        {
                            new TextBlock
                            {
                                Text = string.Format(
                                    GetUpdateLoaderText("current"),
                                    currentLoaderDisplay),
                                TextWrapping = TextWrapping.Wrap,
                                Margin = new Thickness(0, 0, 0, 8)
                            },
                            loaderSelector,
                            confirmButton
                        }
                    }
                };

                confirmButton.Click += (_, _) => selectionWindow.DialogResult = true;

                if (selectionWindow.ShowDialog() != true ||
                    loaderSelector.SelectedItem is not LoaderOption selectedLoader)
                    return;

                if (string.Equals(selectedLoader.Engine, instance.Loader, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(selectedLoader.Version, instance.LoaderVersion, StringComparison.OrdinalIgnoreCase))
                    return;

                string targetLoaderDisplay = string.IsNullOrWhiteSpace(selectedLoader.Version)
                    ? selectedLoader.Engine
                    : selectedLoader.Engine + " — " + selectedLoader.Version;

                string confirmation = string.Format(
                    GetUpdateLoaderText("confirm"),
                    currentLoaderDisplay,
                    targetLoaderDisplay);

                if (MessageBox.Show(
                    confirmation,
                    GetUpdateLoaderText("title"),
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Warning,
                    MessageBoxResult.No) != MessageBoxResult.Yes)
                    return;

                string gameDirectory = string.IsNullOrWhiteSpace(instance.GameDirectory)
                    ? Path.Combine(instance.Directory, ".minecraft")
                    : Path.GetFullPath(instance.GameDirectory);

                if (!Directory.Exists(gameDirectory))
                    throw new DirectoryNotFoundException(
                        GetUpdateLoaderText("game_missing"));

                string launchVersion = await LoaderInstallationService.ChangeAsync(
                    gameDirectory,
                    instance.MinecraftVersion,
                    instance.Loader,
                    selectedLoader);

                InstanceRepository.SaveLoaderUpdate(
                    instance.Directory,
                    selectedLoader.Engine,
                    selectedLoader.Version,
                    launchVersion);

                instance.Loader = selectedLoader.Engine;
                instance.LoaderVersion = selectedLoader.Version;
                instance.LaunchVersion = launchVersion;
                UpdateInstalledInstanceCards();
                UpdateInstalledVersionsText();
                ShowSelectedInstanceDetails(instance);

                MessageBox.Show(
                    string.Format(
                        GetUpdateLoaderText("success"),
                        targetLoaderDisplay),
                    GetUpdateLoaderText("title"),
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show(
                    GetUpdateLoaderText("failed") + "\n\n" + ex.Message,
                    GetUpdateLoaderText("title"),
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
            finally
            {
                _installationRunning = false;
                UpdateInstallButtonState();
            }
        }

        private static string GetUpdateLoaderText(string key)
        {
            bool isEnglish = LanguageService.CurrentLanguage.StartsWith(
                "en", StringComparison.OrdinalIgnoreCase);
            bool isGerman = LanguageService.CurrentLanguage.StartsWith(
                "de", StringComparison.OrdinalIgnoreCase);

            return key switch
            {
                "menu" => isEnglish ? "Change loader" :
                    isGerman ? "Loader wechseln" : "Сменить загрузчик",
                "title" => isEnglish ? "Change Minecraft loader" :
                    isGerman ? "Minecraft-Loader wechseln" : "Смена загрузчика Minecraft",
                "current" => isEnglish ? "Current loader: {0}. Select the target loader and version:" :
                    isGerman ? "Aktueller Loader: {0}. Ziel-Loader und Version auswählen:" :
                    "Текущий загрузчик: {0}. Выберите новый загрузчик и его версию:",
                "select" => isEnglish ? "Continue" : isGerman ? "Weiter" : "Продолжить",
                "confirm" => isEnglish
                    ? "Change the loader from {0} to {1}? Existing mods, configuration, shader packs and worlds will not be intentionally deleted. Some mods may no longer be compatible."
                    : isGerman
                        ? "Loader von {0} zu {1} wechseln? Vorhandene Mods, Konfigurationen, Shaderpacks und Welten werden nicht absichtlich gelöscht. Einige Mods sind möglicherweise nicht mehr kompatibel."
                        : "Сменить загрузчик с {0} на {1}? Существующие моды, настройки, шейдеры и миры намеренно удаляться не будут. Некоторые моды могут стать несовместимыми.",
                "versions_missing" => isEnglish ? "No loader options were found for this Minecraft version." :
                    isGerman ? "Keine Loader-Optionen für diese Minecraft-Version gefunden." :
                    "Не удалось получить варианты загрузчиков для этой версии Minecraft.",
                "game_missing" => isEnglish ? "The instance game directory was not found." :
                    isGerman ? "Das Spielverzeichnis der Instanz wurde nicht gefunden." :
                    "Папка игры этой сборки не найдена.",
                "busy" => isEnglish ? "Wait until the current installation or loader change is complete before launching Minecraft." :
                    isGerman ? "Warten Sie, bis die aktuelle Installation oder der Loaderwechsel abgeschlossen ist, bevor Sie Minecraft starten." :
                    "Дождитесь завершения текущей установки или смены загрузчика перед запуском Minecraft.",
                "game_running" => isEnglish ? "Close all Minecraft processes before changing the loader." :
                    isGerman ? "Schließen Sie alle Minecraft-Prozesse, bevor Sie den Loader wechseln." :
                    "Перед сменой загрузчика закройте все запущенные процессы Minecraft.",
                "success" => isEnglish ? "The loader was changed to {0}." :
                    isGerman ? "Der Loader wurde zu {0} geändert." :
                    "Загрузчик изменён на {0}.",
                "failed" => isEnglish ? "Changing the Minecraft loader failed." :
                    isGerman ? "Der Wechsel des Minecraft-Loaders ist fehlgeschlagen." :
                    "Не удалось сменить загрузчик Minecraft.",
                _ => key
            };
        }

        private static Image CreateInstanceIcon(InstalledMinecraftInstance instance)
        {
            Image image = new Image
            {
                Width = 64,
                Height = 64,
                Stretch = System.Windows.Media.Stretch.UniformToFill
            };

            if (!string.IsNullOrWhiteSpace(instance.IconPath) &&
                File.Exists(instance.IconPath))
            {
                try
                {
                    BitmapImage bitmap = new BitmapImage();
                    bitmap.BeginInit();
                    bitmap.CacheOption = BitmapCacheOption.OnLoad;
                    bitmap.DecodePixelWidth = 192;
                    bitmap.UriSource = new Uri(instance.IconPath, UriKind.Absolute);
                    bitmap.EndInit();
                    bitmap.Freeze();
                    image.Source = bitmap;
                }
                catch (Exception)
                {
                    image.Source = null;
                }
            }

            return image;
        }

        private void RenameInstance_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not FrameworkElement element || element.Tag is not string instanceId)
                return;
            RenameInstance(instanceId);
        }

        private void RenameInstance(string instanceId)
        {
            InstalledMinecraftInstance? instance =
                _installedInstances.FirstOrDefault(item => item.Id == instanceId);
            if (instance == null) return;

            TextBox nameInput = new TextBox
            {
                Text = instance.Name, MinWidth = 280, FontSize = 15,
                Padding = new Thickness(9, 7, 9, 7),
                Background = System.Windows.Media.Brushes.White,
                Foreground = System.Windows.Media.Brushes.Black,
                BorderBrush = new System.Windows.Media.SolidColorBrush(
                    System.Windows.Media.Color.FromRgb(66, 205, 181))
            };
            Window dialog = new Window
            {
                Title = GetLanguageText("RenameInstanceTitle"),
                Width = 390, Height = 190,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Owner = this, ResizeMode = ResizeMode.NoResize,
                Background = new System.Windows.Media.SolidColorBrush(
                    System.Windows.Media.Color.FromRgb(32, 54, 56)),
                Foreground = System.Windows.Media.Brushes.White,
                ShowInTaskbar = false
            };
            Button saveButton = new Button
            {
                Content = GetLanguageText("Save"), Width = 105,
                Padding = new Thickness(10, 7, 10, 7),
                Margin = new Thickness(0, 0, 8, 0), IsDefault = true
            };
            Button cancelButton = new Button
            {
                Content = GetLanguageText("Cancel"), Width = 105,
                Padding = new Thickness(10, 7, 10, 7), IsCancel = true
            };
            saveButton.Click += (_, _) => dialog.DialogResult = true;

            StackPanel panel = new StackPanel { Margin = new Thickness(18) };
            panel.Children.Add(new TextBlock
            {
                Text = GetLanguageText("RenameInstancePrompt"),
                Foreground = new System.Windows.Media.SolidColorBrush(
                    System.Windows.Media.Color.FromRgb(165, 232, 212)),
                Margin = new Thickness(0, 0, 0, 10), TextWrapping = TextWrapping.Wrap
            });
            panel.Children.Add(nameInput);
            StackPanel buttons = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 15, 0, 0)
            };
            buttons.Children.Add(saveButton);
            buttons.Children.Add(cancelButton);
            panel.Children.Add(buttons);
            dialog.Content = panel;
            dialog.Loaded += (_, _) => { nameInput.Focus(); nameInput.SelectAll(); };

            if (dialog.ShowDialog() != true) return;
            string newName = nameInput.Text.Trim();
            if (string.IsNullOrWhiteSpace(newName))
            {
                MessageBox.Show(GetLanguageText("RenameInstanceEmpty"),
                    GetLanguageText("RenameInstanceTitle"),
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            try
            {
                string metadataPath = Path.Combine(instance.Directory, "instance.json");
                JsonObject metadata = JsonNode.Parse(File.ReadAllText(metadataPath))
                    as JsonObject ?? throw new InvalidDataException("Invalid instance metadata.");
                metadata["Name"] = newName;
                File.WriteAllText(metadataPath, metadata.ToJsonString(
                    new JsonSerializerOptions { WriteIndented = true }));
                instance.Name = newName;
                instance.DisplayName = $"{newName}  ·  " +
                    (instance.Id.Length > 6 ? instance.Id[..6] : instance.Id);
                UpdateInstalledInstanceCards();
                ShowSelectedInstanceDetails(instance);
            }
            catch (Exception ex)
            {
                MessageBox.Show(GetLanguageText("RenameInstanceError") + "\n\n" + ex.Message,
                    GetLanguageText("RenameInstanceTitle"),
                    MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private async void DuplicateInstance_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not FrameworkElement element ||
                element.Tag is not string instanceId)
                return;

            await DuplicateInstanceAsync(instanceId);
        }

        private async Task DuplicateInstanceAsync(string instanceId)
        {
            InstalledMinecraftInstance? source =
                _installedInstances.FirstOrDefault(item => item.Id == instanceId);
            if (source == null || !_duplicatingInstanceIds.Add(instanceId))
                return;

            try
            {
                string defaultName = source.Name + GetLanguageText("DuplicateNameSuffix");
                TextBox nameInput = new TextBox
                {
                    Text = defaultName,
                    MinWidth = 280,
                    FontSize = 15,
                    Padding = new Thickness(9, 7, 9, 7),
                    Background = System.Windows.Media.Brushes.White,
                    Foreground = System.Windows.Media.Brushes.Black,
                    BorderBrush = new System.Windows.Media.SolidColorBrush(
                        System.Windows.Media.Color.FromRgb(66, 205, 181))
                };

                Window dialog = new Window
                {
                    Title = GetLanguageText("DuplicateInstanceTitle"),
                    Width = 410,
                    Height = 200,
                    WindowStartupLocation = WindowStartupLocation.CenterOwner,
                    Owner = this,
                    ResizeMode = ResizeMode.NoResize,
                    Background = new System.Windows.Media.SolidColorBrush(
                        System.Windows.Media.Color.FromRgb(32, 54, 56)),
                    Foreground = System.Windows.Media.Brushes.White,
                    ShowInTaskbar = false
                };

                Button createButton = new Button
                {
                    Content = GetLanguageText("DuplicateInstance"),
                    Width = 125,
                    Padding = new Thickness(10, 7, 10, 7),
                    Margin = new Thickness(0, 0, 8, 0),
                    IsDefault = true
                };
                Button cancelButton = new Button
                {
                    Content = GetLanguageText("Cancel"),
                    Width = 105,
                    Padding = new Thickness(10, 7, 10, 7),
                    IsCancel = true
                };
                createButton.Click += (_, _) => dialog.DialogResult = true;

                StackPanel panel = new StackPanel { Margin = new Thickness(18) };
                panel.Children.Add(new TextBlock
                {
                    Text = GetLanguageText("DuplicateInstancePrompt"),
                    Foreground = new System.Windows.Media.SolidColorBrush(
                        System.Windows.Media.Color.FromRgb(165, 232, 212)),
                    Margin = new Thickness(0, 0, 0, 10),
                    TextWrapping = TextWrapping.Wrap
                });
                panel.Children.Add(nameInput);

                StackPanel buttons = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    Margin = new Thickness(0, 15, 0, 0)
                };
                buttons.Children.Add(createButton);
                buttons.Children.Add(cancelButton);
                panel.Children.Add(buttons);
                dialog.Content = panel;
                dialog.Loaded += (_, _) =>
                {
                    nameInput.Focus();
                    nameInput.SelectAll();
                };

                if (dialog.ShowDialog() != true)
                    return;

                string duplicateName = nameInput.Text.Trim();
                if (string.IsNullOrWhiteSpace(duplicateName))
                {
                    MessageBox.Show(
                        GetLanguageText("RenameInstanceEmpty"),
                        GetLanguageText("DuplicateInstanceTitle"),
                        MessageBoxButton.OK,
                        MessageBoxImage.Information);
                    return;
                }

                string instancesRoot = Path.GetFullPath(InstancesDirectory);
                string sourceDirectory = Path.GetFullPath(source.Directory);
                string? sourceParent = Path.GetDirectoryName(sourceDirectory);
                if (!string.Equals(
                    sourceParent?.TrimEnd(Path.DirectorySeparatorChar),
                    instancesRoot.TrimEnd(Path.DirectorySeparatorChar),
                    StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidDataException("Invalid source instance directory.");
                }

                string sourceMetadataPath = Path.Combine(sourceDirectory, "instance.json");
                if (!File.Exists(sourceMetadataPath))
                    throw new FileNotFoundException("Instance metadata was not found.", sourceMetadataPath);

                string newId = Guid.NewGuid().ToString("N");
                string destinationDirectory = Path.Combine(instancesRoot, newId);
                Directory.CreateDirectory(instancesRoot);

                try
                {
                    await Task.Run(() => CopyInstanceDirectory(sourceDirectory, destinationDirectory));

                    string destinationMetadataPath =
                        Path.Combine(destinationDirectory, "instance.json");
                    JsonObject metadata = JsonNode.Parse(
                        await File.ReadAllTextAsync(destinationMetadataPath)) as JsonObject
                        ?? throw new InvalidDataException("Invalid duplicated instance metadata.");

                    // Imported legacy instances may point to a shared external .minecraft.
                    // Give the duplicate its own game directory instead of preserving that link.
                    string sourceGameDirectory = Path.GetFullPath(source.GameDirectory);
                    string sourceGameRelative = Path.GetRelativePath(sourceDirectory, sourceGameDirectory);
                    bool gameIsInsideSource =
                        sourceGameRelative != "." &&
                        !Path.IsPathRooted(sourceGameRelative) &&
                        !sourceGameRelative.Equals("..", StringComparison.Ordinal) &&
                        !sourceGameRelative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) &&
                        !sourceGameRelative.StartsWith(".." + Path.AltDirectorySeparatorChar, StringComparison.Ordinal);
                    if (!gameIsInsideSource)
                    {
                        if (!Directory.Exists(sourceGameDirectory))
                            throw new DirectoryNotFoundException("The source Minecraft game directory was not found.");
                        string isolatedGameDirectory = Path.Combine(destinationDirectory, ".minecraft");
                        await Task.Run(() => CopyInstanceDirectory(sourceGameDirectory, isolatedGameDirectory));
                        metadata["GameDirectory"] = ".minecraft";
                    }

                    metadata["Id"] = newId;
                    metadata["Name"] = duplicateName;
                    await File.WriteAllTextAsync(
                        destinationMetadataPath,
                        metadata.ToJsonString(new JsonSerializerOptions
                        {
                            WriteIndented = true
                        }));

                    UpdateInstalledVersionsText();
                    InstalledMinecraftInstance? duplicate =
                        _installedInstances.FirstOrDefault(item => item.Id == newId);
                    if (duplicate != null)
                        SelectInstance(duplicate.Id);

                    MessageBox.Show(
                        GetLanguageText("DuplicateInstanceSuccess"),
                        GetLanguageText("DuplicateInstanceTitle"),
                        MessageBoxButton.OK,
                        MessageBoxImage.Information);
                }
                catch
                {
                    if (Directory.Exists(destinationDirectory))
                        Directory.Delete(destinationDirectory, true);
                    throw;
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(
                    GetLanguageText("DuplicateInstanceError") + "\n\n" + ex.Message,
                    GetLanguageText("DuplicateInstanceTitle"),
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
            finally
            {
                _duplicatingInstanceIds.Remove(instanceId);
            }
        }

        private static void CopyInstanceDirectory(string source, string destination)
        {
            DirectoryInfo sourceInfo = new DirectoryInfo(source);
            if ((sourceInfo.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("Symbolic links are not supported in instance folders.");

            Directory.CreateDirectory(destination);

            foreach (FileInfo file in sourceInfo.GetFiles())
            {
                if ((file.Attributes & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidDataException("Symbolic links are not supported in instance folders.");

                // Ignore unfinished downloads; they are not valid instance content.
                if (file.Name.EndsWith(".download", StringComparison.OrdinalIgnoreCase))
                    continue;

                file.CopyTo(Path.Combine(destination, file.Name), false);
            }

            foreach (DirectoryInfo directory in sourceInfo.GetDirectories())
            {
                if ((directory.Attributes & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidDataException("Symbolic links are not supported in instance folders.");

                CopyInstanceDirectory(
                    directory.FullName,
                    Path.Combine(destination, directory.Name));
            }
        }

        private async void ExportInstance_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not FrameworkElement element ||
                element.Tag is not string instanceId)
                return;

            InstalledMinecraftInstance? instance =
                _installedInstances.FirstOrDefault(item => item.Id == instanceId);
            if (instance == null)
                return;

            string safeName = string.Join("_",
                instance.Name.Split(Path.GetInvalidFileNameChars(),
                    StringSplitOptions.RemoveEmptyEntries));
            if (string.IsNullOrWhiteSpace(safeName))
                safeName = "OLBINOS-Modpack";

            SaveFileDialog dialog = new SaveFileDialog
            {
                Title = GetLanguageText("ExportInstance"),
                Filter = "OLBINOS Modpack (*.zip)|*.zip",
                DefaultExt = ".zip",
                AddExtension = true,
                OverwritePrompt = true,
                FileName = safeName + ".zip"
            };

            if (dialog.ShowDialog(this) != true)
                return;

            try
            {
                await InstanceArchiveService.ExportAsync(instance, dialog.FileName);
                MessageBox.Show(
                    GetLanguageText("ExportInstanceSuccess"),
                    GetLanguageText("ExportInstance"),
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show(
                    GetLanguageText("ExportInstanceError") + "\\n\\n" + ex.Message,
                    GetLanguageText("ExportInstance"),
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
        }

        private void DeleteInstance_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not FrameworkElement element ||
                element.Tag is not string instanceId)
                return;

            DeleteInstance(instanceId);
        }

        private void DeleteInstance(string instanceId)
        {
            InstalledMinecraftInstance? instance =
                _installedInstances.FirstOrDefault(item => item.Id == instanceId);
            if (instance == null)
                return;

            if (_duplicatingInstanceIds.Contains(instanceId))
            {
                MessageBox.Show(
                    GetLanguageText("DeleteInstanceBusy"),
                    GetLanguageText("DeleteInstance"),
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
                return;
            }

            MessageBoxResult confirmation = MessageBox.Show(
                string.Format(GetLanguageText("DeleteInstanceConfirm"), instance.Name),
                GetLanguageText("DeleteInstance"),
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning,
                MessageBoxResult.No);

            if (confirmation != MessageBoxResult.Yes)
                return;

            try
            {
                string instancesRoot = Path.GetFullPath(InstancesDirectory);
                string instanceDirectory = Path.GetFullPath(instance.Directory);
                string? parent = Path.GetDirectoryName(instanceDirectory);

                if (!string.Equals(
                    parent?.TrimEnd(Path.DirectorySeparatorChar),
                    instancesRoot.TrimEnd(Path.DirectorySeparatorChar),
                    StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidDataException("Invalid instance directory.");
                }

                // Send the complete instance to the Windows Recycle Bin, not permanent deletion.
                FileSystem.DeleteDirectory(
                    instanceDirectory,
                    UIOption.OnlyErrorDialogs,
                    RecycleOption.SendToRecycleBin);

                UpdateInstalledVersionsText();
            }
            catch (Exception ex)
            {
                MessageBox.Show(
                    GetLanguageText("DeleteInstanceError") + "\n\n" + ex.Message,
                    GetLanguageText("DeleteInstance"),
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
        }

        private void ChangeInstanceIcon_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not FrameworkElement element ||
                element.Tag is not string instanceId)
                return;

            ChangeInstanceIcon(instanceId);
        }

        private void ChangeInstanceIcon(string instanceId)
        {
            InstalledMinecraftInstance? instance =
                _installedInstances.FirstOrDefault(item => item.Id == instanceId);
            if (instance == null)
                return;

            OpenFileDialog dialog = new OpenFileDialog
            {
                Title = GetLanguageText("ChooseInstanceIcon"),
                Filter = "Изображения (*.png;*.jpg;*.jpeg;*.bmp)|*.png;*.jpg;*.jpeg;*.bmp",
                CheckFileExists = true,
                Multiselect = false
            };

            if (dialog.ShowDialog(this) != true)
                return;

            try
            {
                FileInfo sourceInfo = new FileInfo(dialog.FileName);
                if (sourceInfo.Length > 15 * 1024 * 1024)
                    throw new InvalidDataException(
                        GetLanguageText("InstanceIconTooLarge"));

                BitmapImage validation = new BitmapImage();
                validation.BeginInit();
                validation.CacheOption = BitmapCacheOption.OnLoad;
                validation.DecodePixelWidth = 192;
                validation.UriSource = new Uri(dialog.FileName, UriKind.Absolute);
                validation.EndInit();
                validation.Freeze();

                string extension = Path.GetExtension(dialog.FileName).ToLowerInvariant();
                string destination = Path.Combine(
                    instance.Directory, "instance-icon" + extension);

                foreach (string oldIcon in Directory.GetFiles(
                    instance.Directory, "instance-icon.*"))
                {
                    File.Delete(oldIcon);
                }

                File.Copy(dialog.FileName, destination, true);
                instance.IconPath = destination;

                UpdateInstalledInstanceCards();
            }
            catch (Exception ex)
            {
                MessageBox.Show(
                    GetLanguageText("InstanceIconError") + "\n\n" + ex.Message,
                    GetLanguageText("InstanceIconErrorTitle"),
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
        }

        private void InstanceCardSelect_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not FrameworkElement element ||
                element.Tag is not string instanceId)
                return;

            SelectInstance(instanceId);
        }

        private void SelectInstance(string instanceId)
        {
            _selectedInstanceId = instanceId;
            InstalledMinecraftInstance? selected =
                _installedInstances.FirstOrDefault(item => item.Id == instanceId);

            if (selected != null)
            {
                InstalledInstancesComboBox.SelectedItem = selected;
                ShowSelectedInstanceDetails(selected);
            }

            UpdateInstalledInstanceCards();
        }

        private void OpenInstanceFolder(InstalledMinecraftInstance instance)
        {
            try
            {
                if (!Directory.Exists(instance.Directory))
                {
                    throw new DirectoryNotFoundException("Папка экземпляра не найдена.");
                }

                Process.Start(new ProcessStartInfo
                {
                    FileName = instance.Directory,
                    UseShellExecute = true
                });
            }
            catch (Exception ex)
            {
                MessageBox.Show(
                    GetLanguageText("OpenInstanceFolderError") + "\n\n" + ex.Message,
                    GetLanguageText("InstanceIconErrorTitle"),
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
        }

        private void OpenGameFolder(InstalledMinecraftInstance instance)
        {
            try
            {
                string gameDirectory = string.IsNullOrWhiteSpace(instance.GameDirectory)
                    ? Path.Combine(instance.Directory, ".minecraft")
                    : Path.GetFullPath(instance.GameDirectory);

                if (!Directory.Exists(gameDirectory))
                {
                    throw new DirectoryNotFoundException(
                        GetLanguageText("OpenGameFolderMissing"));
                }

                Process.Start(new ProcessStartInfo
                {
                    FileName = gameDirectory,
                    UseShellExecute = true
                });
            }
            catch (Exception ex)
            {
                MessageBox.Show(
                    GetLanguageText("OpenGameFolderError") + "\n\n" + ex.Message,
                    GetLanguageText("InstanceIconErrorTitle"),
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
        }

        private async Task LaunchInstanceAsync(InstalledMinecraftInstance instance, MinecraftServer? server = null)
        {
            if (_installationRunning)
            {
                MessageBox.Show(
                    GetUpdateLoaderText("busy"),
                    GetUpdateLoaderText("title"),
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
                return;
            }

            GameConsoleWindow? gameConsole = null;
            try
            {
                string root = Path.GetFullPath(InstancesDirectory) +
                    Path.DirectorySeparatorChar;
                string instanceDirectory = Path.GetFullPath(instance.Directory);
                if (!instanceDirectory.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Недопустимый путь сборки.");

                string gameDirectory = string.IsNullOrWhiteSpace(instance.GameDirectory)
                    ? Path.Combine(instanceDirectory, ".minecraft")
                    : Path.GetFullPath(instance.GameDirectory);
                if (!Directory.Exists(gameDirectory))
                    throw new DirectoryNotFoundException("Папка установленной игры не найдена.");

                string launchVersion = string.IsNullOrWhiteSpace(instance.LaunchVersion)
                    ? instance.MinecraftVersion
                    : instance.LaunchVersion;

                // Run a read-only mod check before authentication or game installation.
                // The user can cancel here without changing the instance.
                ModPreflightReport modReport;
                bool modScanSucceeded = true;
                try
                {
                    string modsDirectory = Path.Combine(gameDirectory, "mods");
                    modReport = ModPreflightService.Scan(
                        modsDirectory,
                        instance.MinecraftVersion,
                        instance.Loader,
                        instance.LoaderVersion);
                }
                catch (Exception scanException)
                {
                    MessageBoxResult scanDecision = MessageBox.Show(
                        "Не удалось выполнить проверку модов.\n\n" +
                        scanException.Message +
                        "\n\nПродолжить запуск без проверки?",
                        GetLanguageText("LaunchModeTitle"),
                        MessageBoxButton.YesNo,
                        MessageBoxImage.Warning);

                    if (scanDecision != MessageBoxResult.Yes)
                        return;

                    modScanSucceeded = false;
                    modReport = new ModPreflightReport();
                }

                if (modScanSucceeded)
                {
                    ModPreflightDialog preflightDialog = new ModPreflightDialog(
                        modReport,
                        instance.Name)
                    {
                        Owner = this
                    };

                    if (preflightDialog.ShowDialog() != true)
                        return;
                }

                string mode = ShowLaunchModeDialog();
                if (string.IsNullOrEmpty(mode))
                    return;

                CmlLib.Core.Auth.MSession session;
                if (mode == "offline")
                {
                    string username = Microsoft.VisualBasic.Interaction.InputBox(
                        GetLanguageText("OfflineUsernamePrompt"),
                        GetLanguageText("OfflineUsernameTitle"),
                        Environment.UserName);
                    username = username.Trim();
                    if (string.IsNullOrWhiteSpace(username))
                        return;
                    if (username.Length > 16 ||
                        !username.All(ch => char.IsLetterOrDigit(ch) || ch == '_'))
                    {
                        MessageBox.Show(
                            GetLanguageText("OfflineUsernameInvalid"),
                            GetLanguageText("LaunchModeTitle"),
                            MessageBoxButton.OK,
                            MessageBoxImage.Warning);
                        return;
                    }
                    session = CmlLib.Core.Auth.MSession.GetOfflineSession(username);
                }
                else
                {
                    var loginHandler = JELoginHandlerBuilder.BuildDefault();
                    session = await loginHandler.Authenticate();
                }

                var launcher = new MinecraftLauncher(new MinecraftPath(gameDirectory));
                await launcher.InstallAsync(launchVersion);

                string javaPath = _javaSettings.JavaPath;
                if (string.IsNullOrWhiteSpace(javaPath))
                    javaPath = launcher.GetDefaultJavaPath() ?? "";
                if (string.IsNullOrWhiteSpace(javaPath) || !File.Exists(javaPath))
                    throw new InvalidOperationException(GetLanguageText("JavaRequiredForLaunch"));

                var extraJvmArguments = MLaunchOption.DefaultExtraJvmArguments
                    .Concat(_javaSettings.ExtraJvmArguments
                        .Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                        .Select(argument => new MArgument(argument.Trim())))
                    .ToArray();

                var process = await launcher.BuildProcessAsync(launchVersion, new MLaunchOption
                {
                    Session = session,
                    JavaPath = javaPath,
                    MinimumRamMb = _javaSettings.MinimumRamMb,
                    MaximumRamMb = _javaSettings.MaximumRamMb,
                    ExtraJvmArguments = extraJvmArguments,
                    GameLauncherName = "OLBINOS-Laun4",
                    GameLauncherVersion = "1",
                    ServerIp = server?.Address,
                    ServerPort = server?.Port ?? 25565
                });

                // Capture Java output in the launcher instead of opening a separate Windows console.
                // Closing the log window only hides it; it never terminates Minecraft.
                process.StartInfo.UseShellExecute = false;
                process.StartInfo.CreateNoWindow = true;
                process.StartInfo.WindowStyle = ProcessWindowStyle.Hidden;
                process.StartInfo.RedirectStandardOutput = true;
                process.StartInfo.RedirectStandardError = true;
                process.StartInfo.StandardOutputEncoding = Encoding.UTF8;
                process.StartInfo.StandardErrorEncoding = Encoding.UTF8;

                var console = new GameConsoleWindow(instance.Name);
                gameConsole = console;
                _gameConsoleWindows.Add(console);
                console.Closed += (_, _) => _gameConsoleWindows.Remove(console);
                console.Show();

                process.OutputDataReceived += (_, args) =>
                {
                    if (args.Data != null)
                        console.AppendOutput(args.Data, false);
                };
                process.ErrorDataReceived += (_, args) =>
                {
                    if (args.Data != null)
                        console.AppendOutput(args.Data, true);
                };
                process.EnableRaisingEvents = true;
                process.Exited += (_, _) =>
                {
                    Dispatcher.Invoke(() =>
                    {
                        console.AppendOutput(
                            $"[OLBINOS] Minecraft завершил работу. Код выхода: {process.ExitCode}",
                            process.ExitCode != 0);
                        _activeGameProcesses.Remove(process);
                        console.NotifyGameExited();
                    });
                };

                if (!process.Start())
                    throw new InvalidOperationException("Не удалось запустить процесс Minecraft.");

                _activeGameProcesses.Add(process);
                process.BeginOutputReadLine();
                process.BeginErrorReadLine();
            }
            catch (Exception ex)
            {
                if (gameConsole != null)
                {
                    gameConsole.NotifyGameExited();
                    gameConsole.Close();
                }

                if (_notificationSettings.NotifyOnErrors)
                {
                    MessageBox.Show(
                        ex.Message,
                        instance.Name,
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);
                }
            }
        }

        private string ShowLaunchModeDialog()
        {
            string selectedMode = "";
            Window dialog = new Window
            {
                Title = GetLanguageText("LaunchModeTitle"),
                Owner = this,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                SizeToContent = SizeToContent.WidthAndHeight,
                ResizeMode = ResizeMode.NoResize,
                Background = new System.Windows.Media.SolidColorBrush(
                    System.Windows.Media.Color.FromRgb(23, 31, 34)),
                Foreground = System.Windows.Media.Brushes.White
            };

            StackPanel panel = new StackPanel
            {
                Width = 340,
                Margin = new Thickness(22)
            };
            panel.Children.Add(new TextBlock
            {
                Text = GetLanguageText("LaunchModePrompt"),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 16),
                Foreground = System.Windows.Media.Brushes.White,
                FontSize = 14
            });

            void AddChoice(string labelKey, string mode)
            {
                Button button = new Button
                {
                    Content = GetLanguageText(labelKey),
                    Tag = mode,
                    Height = 42,
                    Margin = new Thickness(0, 4, 0, 4),
                    Padding = new Thickness(12, 6, 12, 6),
                    Background = new System.Windows.Media.SolidColorBrush(
                        System.Windows.Media.Color.FromRgb(41, 70, 72)),
                    Foreground = new System.Windows.Media.SolidColorBrush(
                        System.Windows.Media.Color.FromRgb(255, 166, 77)),
                    BorderThickness = new Thickness(0),
                    FontWeight = FontWeights.SemiBold,
                    Cursor = System.Windows.Input.Cursors.Hand
                };
                button.Click += (_, _) =>
                {
                    selectedMode = mode;
                    dialog.DialogResult = true;
                };
                panel.Children.Add(button);
            }

            AddChoice("LaunchWithMicrosoft", "microsoft");
            AddChoice("LaunchOffline", "offline");

            Button cancel = new Button
            {
                Content = GetLanguageText("Cancel"),
                Height = 36,
                Margin = new Thickness(0, 10, 0, 0),
                Background = System.Windows.Media.Brushes.Transparent,
                Foreground = System.Windows.Media.Brushes.White,
                BorderBrush = new System.Windows.Media.SolidColorBrush(
                    System.Windows.Media.Color.FromRgb(66, 205, 181))
            };
            cancel.Click += (_, _) => dialog.DialogResult = false;
            panel.Children.Add(cancel);

            dialog.Content = panel;
            dialog.ShowDialog();
            return selectedMode;
        }

        private async void ImportLocalMinecraft_Click(object sender, RoutedEventArgs e)
        {
            string source = ShowImportSourceDialog();
            if (source == "zip")
            {
                OpenFileDialog archiveDialog = new OpenFileDialog
                {
                    Title = GetLanguageText("ImportArchiveTitle"),
                    Filter = "OLBINOS Modpack (*.zip)|*.zip|ZIP archive (*.zip)|*.zip",
                    CheckFileExists = true,
                    Multiselect = false
                };
                if (archiveDialog.ShowDialog(this) != true)
                    return;

                try
                {
                    await InstanceArchiveService.ImportAsync(
                        archiveDialog.FileName, InstancesDirectory);
                    UpdateInstalledVersionsText();
                    MessageBox.Show(
                        GetLanguageText("ImportArchiveSuccess"),
                        GetLanguageText("ImportMinecraftTitle"),
                        MessageBoxButton.OK,
                        MessageBoxImage.Information);
                }
                catch (Exception ex)
                {
                    MessageBox.Show(
                        GetLanguageText("ImportArchiveError") + "\n\n" + ex.Message,
                        GetLanguageText("ImportMinecraftTitle"),
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);
                }
                return;
            }

            if (source == "folder")
                ImportLocalMinecraftFolder_Click(sender, e);
        }

        private string ShowImportSourceDialog()
        {
            string selectedSource = "";
            Window dialog = new Window
            {
                Title = GetLanguageText("ImportMinecraftTitle"),
                Owner = this,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                SizeToContent = SizeToContent.WidthAndHeight,
                ResizeMode = ResizeMode.NoResize,
                Background = new System.Windows.Media.SolidColorBrush(
                    System.Windows.Media.Color.FromRgb(23, 31, 34)),
                Foreground = System.Windows.Media.Brushes.White
            };

            StackPanel panel = new StackPanel { Width = 340, Margin = new Thickness(22) };
            panel.Children.Add(new TextBlock
            {
                Text = GetLanguageText("ImportSourcePrompt"),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 14),
                Foreground = System.Windows.Media.Brushes.White,
                FontSize = 14
            });

            void AddChoice(string key, string value)
            {
                Button button = new Button
                {
                    Content = GetLanguageText(key),
                    Height = 42,
                    Margin = new Thickness(0, 4, 0, 4),
                    Padding = new Thickness(12, 6, 12, 6),
                    Background = new System.Windows.Media.SolidColorBrush(
                        System.Windows.Media.Color.FromRgb(41, 70, 72)),
                    Foreground = new System.Windows.Media.SolidColorBrush(
                        System.Windows.Media.Color.FromRgb(66, 205, 181)),
                    BorderThickness = new Thickness(0),
                    FontWeight = FontWeights.SemiBold,
                    Cursor = System.Windows.Input.Cursors.Hand
                };
                button.Click += (_, _) =>
                {
                    selectedSource = value;
                    dialog.DialogResult = true;
                };
                panel.Children.Add(button);
            }

            AddChoice("ImportZipChoice", "zip");
            AddChoice("ImportFolderChoice", "folder");

            Button cancel = new Button
            {
                Content = GetLanguageText("Cancel"),
                Height = 36,
                Margin = new Thickness(0, 10, 0, 0),
                Background = System.Windows.Media.Brushes.Transparent,
                Foreground = System.Windows.Media.Brushes.White,
                BorderBrush = new System.Windows.Media.SolidColorBrush(
                    System.Windows.Media.Color.FromRgb(66, 205, 181))
            };
            cancel.Click += (_, _) => dialog.DialogResult = false;
            panel.Children.Add(cancel);

            dialog.Content = panel;
            dialog.ShowDialog();
            return selectedSource;
        }

        private async void ImportLocalMinecraftFolder_Click(object sender, RoutedEventArgs e)
        {
            // Открываем стандартную папку Minecraft, но принимаем также
            // папку отдельной версии или каталог versions.
            string defaultMinecraft = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                ".minecraft");
            var picker = new Microsoft.Win32.OpenFolderDialog
            {
                Title = GetLanguageText("ImportMinecraftFolderTitle"),
                Multiselect = false,
                InitialDirectory = Directory.Exists(defaultMinecraft)
                    ? defaultMinecraft
                    : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
            };

            if (picker.ShowDialog(this) != true)
                return;

            string selectedDirectory = Path.GetFullPath(picker.FolderName);
            string gameDirectory = selectedDirectory;
            string versionsDirectory = Path.Combine(gameDirectory, "versions");
            string[] selectedVersionFolders = Array.Empty<string>();

            // Пользователь мог выбрать непосредственно папку versions.
            if (string.Equals(Path.GetFileName(selectedDirectory), "versions",
                    StringComparison.OrdinalIgnoreCase) &&
                Directory.Exists(selectedDirectory))
            {
                gameDirectory = Directory.GetParent(selectedDirectory)?.FullName
                    ?? selectedDirectory;
                versionsDirectory = selectedDirectory;
            }
            // Или одну конкретную папку версии с её JSON-файлом.
            else if (File.Exists(Path.Combine(selectedDirectory,
                         Path.GetFileName(selectedDirectory) + ".json")) &&
                     string.Equals(Path.GetFileName(
                         Directory.GetParent(selectedDirectory)?.FullName ?? ""),
                         "versions", StringComparison.OrdinalIgnoreCase))
            {
                versionsDirectory = Directory.GetParent(selectedDirectory)!.FullName;
                gameDirectory = Directory.GetParent(versionsDirectory)!.FullName;
                selectedVersionFolders = new[] { selectedDirectory };
            }
            // Или корень лаунчера, внутри которого лежит .minecraft.
            else if (!Directory.Exists(versionsDirectory))
            {
                string nestedMinecraft = Path.Combine(selectedDirectory, ".minecraft");
                if (Directory.Exists(Path.Combine(nestedMinecraft, "versions")))
                {
                    gameDirectory = nestedMinecraft;
                    versionsDirectory = Path.Combine(gameDirectory, "versions");
                }
            }

            if (!Directory.Exists(versionsDirectory))
            {
                MessageBox.Show(
                    GetLanguageText("ImportMinecraftFolderInvalid"),
                    GetLanguageText("ImportMinecraftTitle"),
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                return;
            }

            int imported = 0;
            try
            {
                UpdateInstalledVersionsText();
                IEnumerable<string> versionDirectories =
                    selectedVersionFolders.Length > 0
                        ? selectedVersionFolders
                        : Directory.GetDirectories(versionsDirectory);

                foreach (string versionDirectory in versionDirectories)
                {
                    string profileName = Path.GetFileName(versionDirectory);
                    string jsonPath = Path.Combine(versionDirectory, profileName + ".json");
                    if (!File.Exists(jsonPath))
                        continue;

                    string versionId;
                    using (JsonDocument profile = JsonDocument.Parse(
                        await File.ReadAllTextAsync(jsonPath)))
                    {
                        versionId = GetJsonString(profile.RootElement, "id");
                    }
                    if (string.IsNullOrWhiteSpace(versionId))
                        versionId = profileName;

                    bool alreadyImported = _installedInstances.Any(existing =>
                        string.Equals(existing.GameDirectory, gameDirectory,
                            StringComparison.OrdinalIgnoreCase) &&
                        string.Equals(existing.LaunchVersion, versionId,
                            StringComparison.OrdinalIgnoreCase));
                    if (alreadyImported)
                        continue;

                    string lower = versionId.ToLowerInvariant();
                    string loader = lower.Contains("neoforge") ? "NeoForge" :
                        lower.Contains("forge") ? "Forge" :
                        lower.Contains("fabric") ? "Fabric" :
                        lower.Contains("quilt") ? "Quilt" : "Vanilla";

                    string id = Guid.NewGuid().ToString("N");
                    string instanceDirectory = Path.Combine(InstancesDirectory, id);
                    string isolatedGameDirectory = Path.Combine(instanceDirectory, ".minecraft");
                    Directory.CreateDirectory(instanceDirectory);

                    try
                    {
                        // Each imported profile receives a complete private copy.
                        // The selected source folder is never modified or linked.
                        await Task.Run(() => CopyInstanceDirectory(gameDirectory, isolatedGameDirectory));

                        var metadata = new
                        {
                            Id = id,
                            Name = versionId,
                            MinecraftVersion = versionId,
                            Loader = loader,
                            LoaderVersion = "",
                            LaunchVersion = versionId,
                            GameDirectory = ".minecraft",
                            IsImported = true,
                            Installed = DateTime.UtcNow
                        };
                        await File.WriteAllTextAsync(
                            Path.Combine(instanceDirectory, "instance.json"),
                            JsonSerializer.Serialize(metadata,
                                new JsonSerializerOptions { WriteIndented = true }));
                        imported++;
                    }
                    catch
                    {
                        if (Directory.Exists(instanceDirectory))
                            Directory.Delete(instanceDirectory, true);
                        throw;
                    }
                }

                UpdateInstalledVersionsText();
                MessageBox.Show(
                    imported > 0
                        ? string.Format(GetLanguageText("ImportMinecraftSuccess"), imported)
                        : GetLanguageText("ImportMinecraftNothing"),
                    GetLanguageText("ImportMinecraftTitle"),
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show(
                    GetLanguageText("ImportMinecraftError") + "\n\n" + ex.Message,
                    GetLanguageText("ImportMinecraftTitle"),
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
        }

        private void UpdateInstalledVersionsText()
        {
            if (InstalledInstancesComboBox == null)
                return;

            _updatingInstalledInstances = true;
            try
            {
                string? previousId =
                    (InstalledInstancesComboBox.SelectedItem
                        as InstalledMinecraftInstance)?.Id;

                _installedInstances.Clear();
                _installedInstances.AddRange(
                    InstanceRepository.LoadAll(InstancesDirectory));

                _installedInstances.Sort((a, b) =>
                    StringComparer.CurrentCultureIgnoreCase.Compare(
                        a.DisplayName, b.DisplayName));

                InstalledInstancesComboBox.ItemsSource = null;
                InstalledInstancesComboBox.ItemsSource = _installedInstances;

                InstalledInstancesComboBox.IsEnabled =
                    _installedInstances.Count > 0;

                InstalledMinecraftInstance? selected =
                    _installedInstances.FirstOrDefault(
                        item => item.Id == previousId)
                    ?? _installedInstances.FirstOrDefault();

                InstalledInstancesComboBox.SelectedItem = selected;
                _selectedInstanceId = selected?.Id;
                UpdateInstalledInstanceCards();

                if (selected == null)
                {
                    SelectedInstanceDetailsText.Text =
                        GetLanguageText("NoInstalledInstances");
                }
                else
                {
                    ShowSelectedInstanceDetails(selected);
                }
            }
            finally
            {
                _updatingInstalledInstances = false;
            }
        }

        private void InstalledInstancesComboBox_SelectionChanged(
            object sender, SelectionChangedEventArgs e)
        {
            if (_updatingInstalledInstances)
                return;

            if (InstalledInstancesComboBox.SelectedItem
                is InstalledMinecraftInstance instance)
            {
                ShowSelectedInstanceDetails(instance);
            }
        }

        private void ShowSelectedInstanceDetails(
            InstalledMinecraftInstance instance)
        {
            string loaderDetails = string.IsNullOrWhiteSpace(instance.LoaderVersion)
                ? instance.Loader
                : $"{instance.Loader} {instance.LoaderVersion}";

            SelectedInstanceDetailsText.Text = string.Format(
                GetLanguageText("InstanceDetailsFormat"),
                instance.MinecraftVersion,
                loaderDetails,
                instance.Id.Length > 8 ? instance.Id[..8] : instance.Id);
        }
    }

}
