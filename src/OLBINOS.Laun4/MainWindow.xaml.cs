
using System;
using System.Collections.Generic;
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

                JsonElement versionsElement =
                    document.RootElement.GetProperty("versions");

                List<MinecraftVersion> versions = new();

                foreach (JsonElement version in versionsElement.EnumerateArray())
                {
                    string id =
                        version.GetProperty("id").GetString() ?? "";

                    string type =
                        version.GetProperty("type").GetString() ?? "";

                    string jsonUrl =
                        version.GetProperty("url").GetString() ?? "";

                    if (string.IsNullOrWhiteSpace(id)
                        || string.IsNullOrWhiteSpace(jsonUrl))
                        continue;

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

                VersionComboBox.ItemsSource = versions;

                VersionComboBox.DisplayMemberPath =
                    nameof(MinecraftVersion.DisplayName);

                VersionComboBox.SelectedIndex = 0;
                VersionComboBox.IsEnabled = versions.Count > 0;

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

        // Получение подробной информации выбранной версии Minecraft
        private async Task LoadSelectedMinecraftVersionDetailsAsync()
        {
            if (VersionComboBox.SelectedItem is not MinecraftVersion selectedVersion)
                return;

            try
            {
                VersionStatusText.Text =
                    $"Получение данных Minecraft {selectedVersion.Id}...";

                string json =
                    await Http.GetStringAsync(selectedVersion.JsonUrl);

                using JsonDocument document =
                    JsonDocument.Parse(json);

                JsonElement root = document.RootElement;

                string jsonId =
                    root.GetProperty("id").GetString() ?? "";

                if (jsonId != selectedVersion.Id)
                {
                    throw new InvalidOperationException(
                        "Идентификатор полученной версии не совпадает с выбранным.");
                }

                selectedVersion.MainClass =
                    root.TryGetProperty("mainClass", out JsonElement mainClassElement)
                    ? mainClassElement.GetString() ?? ""
                    : "";

                if (root.TryGetProperty("javaVersion", out JsonElement javaElement)
                    && javaElement.TryGetProperty(
                        "majorVersion", out JsonElement majorElement)
                    && majorElement.TryGetInt32(out int major))
                {
                    selectedVersion.JavaMajorVersion = major;
                }

                if (root.TryGetProperty("libraries", out JsonElement libraries)
                    && libraries.ValueKind == JsonValueKind.Array)
                {
                    selectedVersion.LibraryCount =
                        libraries.GetArrayLength();
                }

                if (root.TryGetProperty("downloads", out JsonElement downloads)
                    && downloads.TryGetProperty(
                        "client", out JsonElement client))
                {
                    selectedVersion.ClientDownloadUrl =
                        client.TryGetProperty("url", out JsonElement urlElement)
                        ? urlElement.GetString() ?? ""
                        : "";

                    selectedVersion.ClientSha1 =
                        client.TryGetProperty("sha1", out JsonElement shaElement)
                        ? shaElement.GetString() ?? ""
                        : "";

                    if (client.TryGetProperty(
                        "size", out JsonElement sizeElement)
                        && sizeElement.TryGetInt64(out long size))
                    {
                        selectedVersion.ClientSize = size;
                    }
                }

                VersionStatusText.Text =
                    $"Minecraft {jsonId} | " +
                    $"Java: {selectedVersion.JavaMajorVersion?.ToString() ?? "не указана"} | " +
                    $"Библиотек: {selectedVersion.LibraryCount} | JSON прочитан успешно.";
            }
            catch (Exception ex)
            {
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
}
