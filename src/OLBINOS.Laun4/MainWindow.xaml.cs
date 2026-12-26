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
using Microsoft.Win32;
using OLBINOS.Laun4.Services;
using OLBINOS.Laun4.Models;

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
        private string _versionStatusKey = "VersionWaiting";

        private readonly List<MinecraftVersion> _versions = new();
        private readonly InstanceService _instanceService = new();
        private LauncherInstance? _selectedInstance;

        private Button? _playButton;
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
            RefreshInstancesList();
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

            _playButton.Content = "ИГРАТЬ";
            _playButton.IsEnabled = false;
            _playButton.Click += InstallButton_Click;

            _installedVersionsText = new TextBlock
            {
                Foreground =
                    System.Windows.Media.Brushes.LightGray,
                FontSize = 11,
                TextAlignment = TextAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 10, 0, 0)
            };

            if (LogicalTreeHelper.GetParent(VersionStatusText)
                is StackPanel panel)
            {
                int index = panel.Children.IndexOf(VersionStatusText);

                if (index >= 0)
                    panel.Children.Insert(
                        index + 1, _installedVersionsText);
            }

            UpdateInstalledVersionsText();
        }


        private void HomeButton_Click(object sender, RoutedEventArgs e)
        {
            BuildManagerPanel.Visibility = Visibility.Collapsed;
            HomeContentScroll.Visibility = Visibility.Visible;
        }

        private void MyBuildsButton_Click(object sender, RoutedEventArgs e)
        {
            HomeContentScroll.Visibility = Visibility.Collapsed;
            BuildManagerPanel.Visibility = Visibility.Visible;
            RefreshInstancesList();
        }

        private void RefreshInstancesList()
        {
            if (InstancesListBox == null)
                return;

            var instances = _instanceService.GetAll();
            InstancesListBox.ItemsSource = instances;
            if (_selectedInstance != null)
            {
                _selectedInstance = instances.FirstOrDefault(
                    item => item.Id == _selectedInstance.Id);
                InstancesListBox.SelectedItem = _selectedInstance;
            }
        }

        private void InstancesListBox_SelectionChanged(
            object sender, SelectionChangedEventArgs e)
        {
            _selectedInstance = InstancesListBox.SelectedItem as LauncherInstance;
        }

        private LauncherInstance? ShowCreateInstanceDialog(MinecraftVersion? preferredVersion = null)
        {
            if (_versions.Count == 0)
            {
                MessageBox.Show("Список версий Minecraft ещё не загружен.",
                    "OLBINOS-Laun4", MessageBoxButton.OK, MessageBoxImage.Information);
                return null;
            }

            var dialog = new Window
            {
                Title = "Создать сборку",
                Owner = this,
                Width = 430,
                Height = 330,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                ResizeMode = ResizeMode.NoResize,
                Background = new System.Windows.Media.SolidColorBrush(
                    System.Windows.Media.Color.FromRgb(32, 54, 56))
            };

            var layout = new StackPanel { Margin = new Thickness(22) };
            layout.Children.Add(new TextBlock
            {
                Text = "Название сборки",
                Foreground = System.Windows.Media.Brushes.White,
                Margin = new Thickness(0, 0, 0, 6)
            });

            var nameBox = new TextBox
            {
                Text = "Моя сборка",
                Height = 34,
                FontSize = 15,
                Padding = new Thickness(8),
                Margin = new Thickness(0, 0, 0, 14)
            };
            layout.Children.Add(nameBox);
            layout.Children.Add(new TextBlock
            {
                Text = "Версия Minecraft",
                Foreground = System.Windows.Media.Brushes.White,
                Margin = new Thickness(0, 0, 0, 6)
            });

            var versionBox = new ComboBox
            {
                ItemsSource = _versions,
                DisplayMemberPath = nameof(MinecraftVersion.DisplayName),
                SelectedItem = preferredVersion ?? VersionComboBox.SelectedItem ?? _versions[0],
                Height = 38,
                Margin = new Thickness(0, 0, 0, 14)
            };
            layout.Children.Add(versionBox);
            layout.Children.Add(new TextBlock
            {
                Text = "Загрузчик",
                Foreground = System.Windows.Media.Brushes.White,
                Margin = new Thickness(0, 0, 0, 6)
            });

            var loaderBox = new ComboBox
            {
                ItemsSource = new[] { "Vanilla" },
                SelectedIndex = 0,
                Height = 38,
                Margin = new Thickness(0, 0, 0, 18)
            };
            layout.Children.Add(loaderBox);

            var buttons = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right
            };
            var cancel = new Button
            {
                Content = "Отмена", Padding = new Thickness(14, 7, 14, 7),
                Margin = new Thickness(0, 0, 8, 0)
            };
            cancel.Click += (_, _) => dialog.DialogResult = false;
            var create = new Button
            {
                Content = "Создать", Padding = new Thickness(18, 7, 18, 7),
                Background = new System.Windows.Media.SolidColorBrush(
                    System.Windows.Media.Color.FromRgb(66, 205, 181)),
                FontWeight = FontWeights.Bold
            };
            create.Click += (_, _) =>
            {
                if (string.IsNullOrWhiteSpace(nameBox.Text))
                {
                    MessageBox.Show(dialog, "Введите название сборки.");
                    return;
                }
                if (versionBox.SelectedItem == null)
                {
                    MessageBox.Show(dialog, "Выберите версию Minecraft.");
                    return;
                }
                dialog.DialogResult = true;
            };
            buttons.Children.Add(cancel);
            buttons.Children.Add(create);
            layout.Children.Add(buttons);
            dialog.Content = layout;

            if (dialog.ShowDialog() != true ||
                versionBox.SelectedItem is not MinecraftVersion selectedVersion)
                return null;

            return _instanceService.Create(
                nameBox.Text, selectedVersion.Id,
                loaderBox.SelectedItem?.ToString() ?? "Vanilla",
                selectedVersion.MainClass,
                selectedVersion.JavaMajorVersion);
        }

        private void CreateInstanceButton_Click(object sender, RoutedEventArgs e)
        {
            LauncherInstance? created = ShowCreateInstanceDialog();
            if (created == null)
                return;

            _selectedInstance = created;
            RefreshInstancesList();
            InstancesListBox.SelectedItem = _selectedInstance;
            MessageBox.Show(
                $"Сборка «{created.Name}» создана. Её файлы будут храниться отдельно.",
                "OLBINOS-Laun4", MessageBoxButton.OK, MessageBoxImage.Information);
        }

        private async void InstallInstanceButton_Click(object sender, RoutedEventArgs e)
        {
            if (_selectedInstance == null)
            {
                MessageBox.Show("Сначала выберите сборку или создайте новую.",
                    "Мои сборки", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            MinecraftVersion? version = _versions.FirstOrDefault(
                item => item.Id == _selectedInstance.MinecraftVersion);
            if (version == null)
            {
                MessageBox.Show("Выбранная версия отсутствует в загруженном списке.",
                    "Мои сборки", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            await InstallSelectedInstanceAsync(version, _selectedInstance);
        }

        private void SetInstanceIconButton_Click(object sender, RoutedEventArgs e)
        {
            if (_selectedInstance == null)
            {
                MessageBox.Show("Сначала выберите сборку.", "Мои сборки",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var picker = new OpenFileDialog
            {
                Title = "Выберите изображение сборки",
                Filter = "Изображения|*.png;*.jpg;*.jpeg;*.bmp;*.gif",
                CheckFileExists = true,
                Multiselect = false
            };

            if (picker.ShowDialog(this) != true)
                return;

            try
            {
                _instanceService.SetIcon(_selectedInstance, picker.FileName);
                RefreshInstancesList();
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message, "Не удалось изменить значок",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void ClearInstanceIconButton_Click(object sender, RoutedEventArgs e)
        {
            if (_selectedInstance == null)
                return;

            try
            {
                _instanceService.ClearIcon(_selectedInstance);
                RefreshInstancesList();
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message, "Не удалось сбросить значок",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void DeleteInstanceButton_Click(object sender, RoutedEventArgs e)
        {
            if (_selectedInstance == null)
                return;

            MessageBoxResult answer = MessageBox.Show(
                $"Удалить сборку «{_selectedInstance.Name}» вместе со всеми её мирами и файлами?",
                "Удаление сборки", MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (answer != MessageBoxResult.Yes)
                return;

            _instanceService.Delete(_selectedInstance, true);
            _selectedInstance = null;
            RefreshInstancesList();
            UpdateInstalledVersionsText();
        }

        private async Task InstallSelectedInstanceAsync(
            MinecraftVersion version, LauncherInstance instance)
        {
            if (_installationRunning)
                return;

            _installationRunning = true;
            if (_playButton != null)
                _playButton.IsEnabled = false;

            try
            {
                if (string.IsNullOrWhiteSpace(version.Json) ||
                    string.IsNullOrWhiteSpace(version.ClientDownloadUrl))
                    await LoadSelectedVersionDetailsForInstanceAsync(version);

                await InstallMinecraftAsync(version, instance);
                RefreshInstancesList();
                UpdateInstalledVersionsText();
                MessageBox.Show(
                    $"Minecraft {version.Id} установлен в сборку «{instance.Name}».",
                    "OLBINOS-Laun4", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message, "Ошибка установки",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            finally
            {
                _installationRunning = false;
                if (_playButton != null)
                    _playButton.IsEnabled = _versionsLoaded &&
                        VersionComboBox.SelectedItem is MinecraftVersion selected &&
                        !string.IsNullOrWhiteSpace(selected.ClientDownloadUrl);
            }
        }

        private async Task LoadSelectedVersionDetailsForInstanceAsync(
            MinecraftVersion version)
        {
            string json = await Http.GetStringAsync(version.JsonUrl);
            using JsonDocument document = JsonDocument.Parse(json);
            JsonElement root = document.RootElement;
            if (GetJsonString(root, "id") != version.Id)
                throw new InvalidDataException("Идентификатор версии не совпадает.");
            version.MainClass = GetJsonString(root, "mainClass");
            version.Json = json;
            if (root.TryGetProperty("javaVersion", out JsonElement java) &&
                java.TryGetProperty("majorVersion", out JsonElement majorElement) &&
                majorElement.TryGetInt32(out int major))
                version.JavaMajorVersion = major;
            if (root.TryGetProperty("libraries", out JsonElement libs) &&
                libs.ValueKind == JsonValueKind.Array)
                version.LibraryCount = libs.GetArrayLength();
            if (root.TryGetProperty("downloads", out JsonElement downloads) &&
                downloads.TryGetProperty("client", out JsonElement client))
            {
                version.ClientDownloadUrl = GetJsonString(client, "url");
                version.ClientSha1 = GetJsonString(client, "sha1");
            }
            if (string.IsNullOrWhiteSpace(version.MainClass) ||
                string.IsNullOrWhiteSpace(version.ClientDownloadUrl))
                throw new InvalidDataException("Не удалось получить данные клиента Minecraft.");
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

                if (_playButton != null)
                    _playButton.IsEnabled =
                        !string.IsNullOrWhiteSpace(
                            version.ClientDownloadUrl);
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

            _installationRunning = true;

            if (_playButton != null)
                _playButton.IsEnabled = false;

            try
            {
                await LoadSelectedMinecraftVersionDetailsAsync();

                if (string.IsNullOrWhiteSpace(version.Json) ||
                    string.IsNullOrWhiteSpace(
                        version.ClientDownloadUrl))
                {
                    throw new InvalidDataException(
                        "Данные выбранной версии неполные.");
                }

                LauncherInstance? target = _selectedInstance;
                if (target == null)
                    target = ShowCreateInstanceDialog(version);

                if (target == null)
                    return;

                _selectedInstance = target;
                await InstallMinecraftAsync(version, target);
                RefreshInstancesList();
                UpdateInstalledVersionsText();

                MessageBox.Show(
                    $"Minecraft {version.Id} успешно установлен в сборку «{target.Name}».",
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

                if (_playButton != null)
                {
                    _playButton.IsEnabled =
                        _versionsLoaded &&
                        VersionComboBox.SelectedItem
                            is MinecraftVersion selected &&
                        !string.IsNullOrWhiteSpace(
                            selected.ClientDownloadUrl);
                }
            }
        }

        private async Task InstallMinecraftAsync(
            MinecraftVersion version, LauncherInstance launcherInstance)
        {
            string instance = launcherInstance.InstanceDirectory;
            if (string.IsNullOrWhiteSpace(instance))
                throw new InvalidDataException("У сборки не задана папка экземпляра.");

            string game = launcherInstance.GameDirectory;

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

            // Обновляем метаданные именно выбранной сборки.
            launcherInstance.MinecraftVersion = version.Id;
            launcherInstance.MainClass = version.MainClass;
            launcherInstance.JavaMajorVersion = version.JavaMajorVersion;
            _instanceService.Save(launcherInstance);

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

        private void UpdateInstalledVersionsText()
        {
            if (_installedVersionsText == null)
                return;

            string[] installed = _instanceService.GetAll()
                .Select(item => $"{item.Name} ({item.MinecraftVersion})")
                .ToArray();

            _installedVersionsText.Text =
                installed.Length == 0
                    ? "Установленных сборок пока нет."
                    : "Установленные сборки: " +
                      string.Join(", ", installed);
        }
    }

    // Модель версии Minecraft.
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
