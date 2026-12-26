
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

        public MainWindow()
        {
            // Загружаем сохранённый язык до создания интерфейса
            LanguageService.Initialize();

            InitializeComponent();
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
            }
        }

        // Получение официального списка версий Minecraft
        private async Task LoadMinecraftVersionsAsync()
        {
            VersionStatusText.Text =
                "Получение официального списка версий...";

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

                    if (string.IsNullOrWhiteSpace(id))
                        continue;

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
                        DisplayName = $"{id}  —  {typeName}"
                    });
                }

                VersionComboBox.ItemsSource = versions;

                VersionComboBox.DisplayMemberPath =
                    nameof(MinecraftVersion.DisplayName);

                VersionComboBox.SelectedIndex = 0;
                VersionComboBox.IsEnabled = versions.Count > 0;

                VersionStatusText.Text =
                    $"Получено официальных версий: {versions.Count}";
            }
            catch (Exception ex)
            {
                VersionStatusText.Text =
                    "Не удалось получить список версий Minecraft.";

                MessageBox.Show(
                    "Не удалось загрузить официальный список версий Minecraft.\n\n" +
                    "Проверь подключение к интернету и попробуй снова.\n\n" +
                    "Подробности: " + ex.Message,
                    "Ошибка загрузки",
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
    }
}

