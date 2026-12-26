
using System;
using System.IO;
using System.Windows;

namespace OLBINOS.Laun4.Services
{
    public static class LanguageService
    {
        // Папка для хранения настроек лаунчера
        private static readonly string SettingsDirectory =
            Path.Combine(
                Environment.GetFolderPath(
                    Environment.SpecialFolder.ApplicationData),
                "OLBINOS-Laun4");

        // Файл с сохранённым языком
        private static readonly string LanguageFile =
            Path.Combine(SettingsDirectory, "language.txt");

        // Текущий выбранный язык
        public static string CurrentLanguage { get; private set; }
            = "ru-RU";

        // Проверка доступных языков
        private static bool IsSupported(string language)
        {
            return language == "ru-RU"
                || language == "en-US"
                || language == "de-DE";
        }

        // Загрузка сохранённого языка при запуске
        public static void Initialize()
        {
            string language = "ru-RU";

            try
            {
                if (File.Exists(LanguageFile))
                {
                    string savedLanguage =
                        File.ReadAllText(LanguageFile).Trim();

                    if (IsSupported(savedLanguage))
                    {
                        language = savedLanguage;
                    }
                }
            }
            catch
            {
                // Если настройки недоступны, используем русский
                language = "ru-RU";
            }

            ApplyLanguage(language);
        }

        // Изменение языка во время работы программы
        public static void ChangeLanguage(string language)
        {
            if (!IsSupported(language))
            {
                throw new ArgumentException(
                    "Неподдерживаемый язык.",
                    nameof(language));
            }

            ApplyLanguage(language);
            SaveLanguage(language);
        }

        // Подключение выбранного языкового словаря
        private static void ApplyLanguage(string language)
        {
            ResourceDictionary dictionary =
                new ResourceDictionary
                {
                    Source = new Uri(
                        $"Localization/Languages/{language}.xaml",
                        UriKind.Relative)
                };

            var dictionaries =
                Application.Current.Resources.MergedDictionaries;

            int languageIndex = -1;

            for (int i = 0; i < dictionaries.Count; i++)
            {
                string? source =
                    dictionaries[i].Source?.OriginalString;

                if (source != null &&
                    source.Contains(
                        "Localization/Languages/",
                        StringComparison.OrdinalIgnoreCase))
                {
                    languageIndex = i;
                    break;
                }
            }

            if (languageIndex >= 0)
            {
                dictionaries[languageIndex] = dictionary;
            }
            else
            {
                dictionaries.Insert(0, dictionary);
            }

            CurrentLanguage = language;
        }

        // Сохранение выбранного языка на компьютере
        private static void SaveLanguage(string language)
        {
            try
            {
                Directory.CreateDirectory(SettingsDirectory);

                File.WriteAllText(LanguageFile, language);
            }
            catch
            {
                // Ошибка сохранения не должна закрывать лаунчер
            }
        }
    }
}

