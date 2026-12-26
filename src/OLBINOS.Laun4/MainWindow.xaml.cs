вот конкретно фаил в котором мы должны были сделать изменения увидел какие? 
using System;
using System.Collections.Generic;
using System.IO;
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
        private static readonly HttpClient Http = new HttpClient();

        private const string VersionManifestUrl =
            "https://piston-meta.mojang.com/mc/game/version_manifest_v2.json";

        // Защита от переключения языка до загрузки окна
        private bool _languageSelectorReady = false;

        // Состояние загрузки версий
        private string _versionStatusKey = "VersionWaiting";
        private int _loadedVersionCount = 0;
        private bool _versionsLoaded = false;

        // Номер последнего запроса подробной информации
        private int _versionDetailsRequestId = 0;

        public MainWindow()
        {
            // Загружаем сохранённый язык до создания интерфейса
            LanguageService.Initialize();

            InitializeComponent();

            // Подключаем обработчик выбора версии Minecraft
            VersionComboBox.SelectionChanged +=
                VersionComboBox_SelectionChanged;
        }

        // Получение перевода из активного языкового словаря
        private string GetLanguageText(string key)
        {
            return Application.Current.TryFindResource(key)?.ToString()
                ?? key;
        }

        // Обновление статуса загрузки версий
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

        // Выполняется после загрузки главного окна
        private async void Window_Loaded(object sender, RoutedEventArgs e)
        {
            // Восстанавливаем сохранённый язык
            if (FindName("LanguageComboBox") is ComboBox languageComboBox)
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

        // Обработка выбора языка
        private void LanguageComboBox_SelectionChanged(
            object sender,
            SelectionChangedEventArgs e)
        {
            if (!_languageSelectorReady)
                return;

            if (sender is not ComboBox selector)
                return;

            if (selector.SelectedItem is not ComboBoxItem item)
                return;

            string? selectedLanguage = item.Content?.ToString();

            string language = selectedLanguage switch
            {
                "RU" => "ru-RU",
                "EN" => "en-US",
                "DE" => "de-DE",
                _ => "ru-RU"
            };

            // Применяем и сохраняем выбранный язык
            if (language != LanguageService.CurrentLanguage)
            {
                LanguageService.ChangeLanguage(language);
                UpdateVersionStatusText();
            }
        }

        // Обработка выбора версии Minecraft
        private async void VersionComboBox_SelectionChanged(
            object sender,
            SelectionChangedEventArgs e)
        {
            if (!_versionsLoaded)
                return;

            await LoadSelectedMinecraftVersionDetailsAsync();
        }

        // Получение официального списка версий Minecraft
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

                if (root.ValueKind != JsonValueKind.Object
                    || !root.TryGetProperty(
                        "versions", out JsonElement versionsElement)
                    || versionsElement.ValueKind != JsonValueKind.Array)
                {
                    throw new InvalidDataException(
                        "В официальном манифесте отсутствует список версий.");
                }

                List<MinecraftVersion> versions = new();

                foreach (JsonElement version in versionsElement.EnumerateArray())
                {
                    if (version.ValueKind != JsonValueKind.Object)
                        continue;

                    string id = GetJsonString(version, "id");
                    string type = GetJsonString(version, "type");
                    string jsonUrl = GetJsonString(version, "url");

                    if (string.IsNullOrWhiteSpace(id)
                        || !Uri.TryCreate(
                            jsonUrl, UriKind.Absolute, out Uri? parsedUrl)
                        || parsedUrl.Scheme != Uri.UriSchemeHttps)
                    {
                        continue;
                    }

                    // Технические названия типов версий не переводим
                    string typeName = type switch
                    {
                        "release" => "Release",
                        "snapshot" => "Snapshot",
                        "old_beta" => "Old Beta",
                        "old_alpha" => "Old Alpha",
                        _ => type
                    };

                    versions.Add(new MinecraftVersion
                    {
                        Id = id,
                        Type = type,
                        DisplayName = $"{id}  —  {typeName}",
                        JsonUrl = jsonUrl
                    });
                }

                if (versions.Count == 0)
                {
                    throw new InvalidDataException(
                        "В манифесте не найдено подходящих версий Minecraft.");
                }

                VersionComboBox.ItemsSource = versions;

                VersionComboBox.DisplayMemberPath =
                    nameof(MinecraftVersion.DisplayName);

                VersionComboBox.SelectedIndex = 0;
                VersionComboBox.IsEnabled = true;

                _loadedVersionCount = versions.Count;
                _versionsLoaded = true;
                _versionStatusKey = "VersionCountFormat";

                UpdateVersionStatusText();

                // Получаем подробную информацию первой версии
                await LoadSelectedMinecraftVersionDetailsAsync();
            }
            catch (Exception ex)
            {
                _versionStatusKey = "VersionLoadFailed";
                _versionsLoaded = false;

                UpdateVersionStatusText();

                MessageBox.Show(
                    GetLanguageText("VersionErrorMessage") +
                    "\n\n" +
                    GetLanguageText("CheckInternet") +
                    "\n\n" +
                    GetLanguageText("ErrorDetails") + ex.Message,
                    GetLanguageText("VersionErrorTitle"),
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
        }

        // Безопасное получение текстового значения из JSON
        private static string GetJsonString(
            JsonElement element,
            string propertyName)
        {
            if (!element.TryGetProperty(
                propertyName, out JsonElement value))
            {
                return "";
            }

            return value.ValueKind == JsonValueKind.String
                ? value.GetString() ?? ""
                : "";
        }

        // Получение подробной информации выбранной версии Minecraft
        private async Task LoadSelectedMinecraftVersionDetailsAsync()
        {
            if (VersionComboBox.SelectedItem
                is not MinecraftVersion selectedVersion)
            {
                return;
            }

            // Каждый новый запрос получает собственный номер
            int requestId = ++_versionDetailsRequestId;

            try
            {
                VersionStatusText.Text =
                    $"Получение данных Minecraft {selectedVersion.Id}...";

                string json =
                    await Http.GetStringAsync(selectedVersion.JsonUrl);

                // Игнорируем устаревший ответ
                if (requestId != _versionDetailsRequestId)
                    return;

                using JsonDocument document =
                    JsonDocument.Parse(json);

                JsonElement root = document.RootElement;

                if (root.ValueKind != JsonValueKind.Object)
                {
                    throw new InvalidDataException(
                        "JSON версии имеет неправильную структуру.");
                }

                string jsonId = GetJsonString(root, "id");

                if (string.IsNullOrWhiteSpace(jsonId)
                    || jsonId != selectedVersion.Id)
                {
                    throw new InvalidDataException(
                        "Идентификатор полученной версии не совпадает с выбранным.");
                }

                // Читаем главный класс запуска
                string mainClass = "";

                if (root.TryGetProperty(
                    "mainClass", out JsonElement mainClassElement)
                    && mainClassElement.ValueKind == JsonValueKind.String)
                {
                    mainClass = mainClassElement.GetString() ?? "";
                }

                // Читаем требуемую версию Java
                int? javaMajorVersion = null;

                if (root.TryGetProperty(
                    "javaVersion", out JsonElement javaElement)
                    && javaElement.ValueKind == JsonValueKind.Object
                    && javaElement.TryGetProperty(
                        "majorVersion", out JsonElement majorElement)
                    && majorElement.TryGetInt32(out int major)
                    && major > 0)
                {
                    javaMajorVersion = major;
                }

                // Проверяем список библиотек
                int libraryCount = 0;

                if (root.TryGetProperty(
                    "libraries", out JsonElement libraries))
                {
                    if (libraries.ValueKind != JsonValueKind.Array)
                    {
                        throw new InvalidDataException(
                            "Список библиотек имеет неправильный формат.");
                    }

                    libraryCount = libraries.GetArrayLength();
                }

                // Читаем данные клиентского файла
                string clientDownloadUrl = "";
                string clientSha1 = "";
                long? clientSize = null;

                if (root.TryGetProperty(
                    "downloads", out JsonElement downloads)
                    && downloads.ValueKind == JsonValueKind.Object
                    && downloads.TryGetProperty(
                        "client", out JsonElement client)
                    && client.ValueKind == JsonValueKind.Object)
                {
                    clientDownloadUrl =
                        GetJsonString(client, "url");

                    clientSha1 =
                        GetJsonString(client, "sha1");

                    if (client.TryGetProperty(
                        "size", out JsonElement sizeElement)
                        && sizeElement.TryGetInt64(out long size)
                        && size >= 0)
                    {
                        clientSize = size;
                    }
                }

                // Сохраняем полученные данные
                selectedVersion.MainClass = mainClass;
                selectedVersion.JavaMajorVersion = javaMajorVersion;
                selectedVersion.LibraryCount = libraryCount;
                selectedVersion.ClientDownloadUrl = clientDownloadUrl;
                selectedVersion.ClientSha1 = clientSha1;
                selectedVersion.ClientSize = clientSize;

                // Проверяем, достаточно ли данных для будущей установки
                bool hasMainClass =
                    !string.IsNullOrWhiteSpace(mainClass);

                bool hasClientUrl =
                    Uri.TryCreate(
                        clientDownloadUrl,
                        UriKind.Absolute,
                        out Uri? clientUri)
                    && clientUri.Scheme == Uri.UriSchemeHttps;

                bool hasSha1 =
                    clientSha1.Length == 40
                    && clientSha1.All(Uri.IsHexDigit);

                bool hasClientSize =
                    clientSize.HasValue && clientSize.Value > 0;

                if (!hasMainClass)
                {
                    VersionStatusText.Text =
                        $"Minecraft {jsonId}: отсутствует MainClass.";
                }
                else if (!hasClientUrl)
                {
                    VersionStatusText.Text =
                        $"Minecraft {jsonId}: отсутствует ссылка клиентского файла.";
                }
                else if (!hasSha1 || !hasClientSize)
                {
                    VersionStatusText.Text =
                        $"Minecraft {jsonId}: данные клиентского файла неполные.";
                }
                else
                {
                    VersionStatusText.Text =
                        $"Minecraft {jsonId} | " +
                        $"Java: {javaMajorVersion?.ToString() ?? "не указана"} | " +
                        $"Библиотек: {libraryCount} | " +
                        "Данные JSON проверены.";
                }
            }
            catch (Exception ex)
            {
                // Не показываем ошибку устаревшего запроса
                if (requestId != _versionDetailsRequestId)
                    return;

                VersionStatusText.Text =
                    $"Ошибка получения данных Minecraft {selectedVersion.Id}.";

                MessageBox.Show(
                    "Не удалось получить подробную информацию выбранной версии.\n\n" +
                    ex.Message,
                    "Ошибка JSON Minecraft",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
        }
    }

    // Модель версии Minecraft
    public class MinecraftVersion
    {
        public string Id { get; set; } = "";

        public string Type { get; set; } = "";

        public string DisplayName { get; set; } = "";

        // Адрес JSON с подробной информацией о версии
        public string JsonUrl { get; set; } = "";

        // Главный класс запуска Minecraft
        public string MainClass { get; set; } = "";

        // Требуемая основная версия Java
        public int? JavaMajorVersion { get; set; }

        // Количество библиотек версии
        public int LibraryCount { get; set; }

        // Адрес клиентского файла Minecraft
        public string ClientDownloadUrl { get; set; } = "";

        // Контрольная сумма клиентского файла
        public string ClientSha1 { get; set; } = "";

        // Размер клиентского файла
        public long? ClientSize { get; set; }
    }
