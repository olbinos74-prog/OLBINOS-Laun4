using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using OLBINOS.Laun4.Services;

namespace OLBINOS.Laun4
{
    /// <summary>
    /// Read-only pre-launch summary for the selected instance's enabled JAR mods.
    /// </summary>
    public sealed class ModPreflightDialog : Window
    {
        public ModPreflightDialog(ModPreflightReport report, string instanceName)
        {
            if (report == null)
                throw new ArgumentNullException(nameof(report));

            (string title, string subtitle, string modsLabel, string disabledLabel,
                string noMods, string continueLabel, string cancelLabel,
                string dependencyHeading, string dependencyNote, string shaderNote) = GetTexts();

            Title = title;
            Width = 720;
            Height = 590;
            MinWidth = 560;
            MinHeight = 420;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ResizeMode = ResizeMode.CanResize;
            Background = Brush("#171F22");
            Foreground = Brushes.White;
            ShowInTaskbar = false;

            StackPanel content = new StackPanel
            {
                Margin = new Thickness(24)
            };

            content.Children.Add(new TextBlock
            {
                Text = instanceName,
                FontSize = 21,
                FontWeight = FontWeights.Bold,
                Foreground = Brush("#A5E8D4"),
                Margin = new Thickness(0, 0, 0, 5)
            });

            content.Children.Add(new TextBlock
            {
                Text = subtitle,
                FontSize = 13,
                Foreground = Brush("#B8C8C5"),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 16)
            });

            int incompatible = report.Mods.Count(mod =>
                mod.Issue == ModPreflightIssue.Incompatible);
            int invalid = report.InvalidArchiveCount;
            int unknown = report.UnknownCount;
            int duplicates = report.DuplicateIdCount;

            Border summary = new Border
            {
                Background = Brush("#203638"),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(14),
                Margin = new Thickness(0, 0, 0, 12)
            };

            StackPanel summaryPanel = new StackPanel();
            summaryPanel.Children.Add(new TextBlock
            {
                Text = string.Format(modsLabel, report.Mods.Count, incompatible, invalid, unknown, duplicates),
                Foreground = Brushes.White,
                TextWrapping = TextWrapping.Wrap,
                FontWeight = FontWeights.SemiBold
            });
            summaryPanel.Children.Add(new TextBlock
            {
                Text = string.Format(disabledLabel, report.DisabledModCount),
                Foreground = Brush("#A5E8D4"),
                Margin = new Thickness(0, 7, 0, 0)
            });
            summary.Child = summaryPanel;
            content.Children.Add(summary);

            ScrollViewer scroll = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                MinHeight = 120,
                MaxHeight = 330
            };

            StackPanel modList = new StackPanel();
            if (report.Mods.Count == 0)
            {
                modList.Children.Add(new TextBlock
                {
                    Text = noMods,
                    Foreground = Brush("#A5E8D4"),
                    Margin = new Thickness(4, 12, 4, 12)
                });
            }
            else
            {
                foreach (ModPreflightEntry mod in report.Mods)
                    modList.Children.Add(CreateModRow(mod));
            }

            if (report.DependencyReport.Findings.Count > 0)
            {
                modList.Children.Add(new TextBlock
                {
                    Text = dependencyHeading,
                    Foreground = Brush("#A5E8D4"),
                    FontWeight = FontWeights.Bold,
                    Margin = new Thickness(4, 12, 4, 7)
                });

                foreach (ModDependencyFinding finding in report.DependencyReport.Findings)
                    modList.Children.Add(CreateDependencyRow(finding));
            }

            scroll.Content = modList;
            content.Children.Add(scroll);

            content.Children.Add(new TextBlock
            {
                Text = string.Format(
                    dependencyNote,
                    report.DependencyReport.BlockingIssueCount,
                    report.DependencyReport.WarningCount) +
                    Environment.NewLine + shaderNote,
                Foreground = Brush("#91A7A2"),
                FontSize = 11,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 12, 0, 0)
            });

            StackPanel buttons = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 18, 0, 0)
            };

            Button cancel = CreateButton(cancelLabel, "#294648", "#FFFFFF");
            cancel.Margin = new Thickness(0, 0, 10, 0);
            cancel.Click += (_, _) => DialogResult = false;

            Button proceed = CreateButton(continueLabel, "#FFA64D", "#45230D");
            proceed.FontWeight = FontWeights.Bold;
            proceed.Click += (_, _) => DialogResult = true;

            buttons.Children.Add(cancel);
            buttons.Children.Add(proceed);
            content.Children.Add(buttons);

            Content = content;
        }

        private Border CreateDependencyRow(ModDependencyFinding finding)
        {
            bool blocking =
                finding.Issue == ModDependencyIssue.MissingRequired ||
                finding.Issue == ModDependencyIssue.VersionMismatch ||
                finding.Issue == ModDependencyIssue.BreaksPresent ||
                finding.Issue == ModDependencyIssue.IncompatiblePresent;

            string status = blocking ? "BLOCKING" : "WARNING";
            string statusColor = blocking ? "#FF7777" : "#E8C66A";
            string owner = string.IsNullOrWhiteSpace(finding.OwnerModId)
                ? "Instance"
                : finding.OwnerModId;

            StackPanel details = new StackPanel();
            details.Children.Add(new TextBlock
            {
                Text = owner + " → " + finding.TargetModId,
                Foreground = Brushes.White,
                FontWeight = FontWeights.SemiBold,
                TextWrapping = TextWrapping.Wrap
            });
            details.Children.Add(new TextBlock
            {
                Text = finding.Details,
                Foreground = Brush("#B8C8C5"),
                FontSize = 11,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 4, 0, 0)
            });

            Border row = new Border
            {
                Background = Brush("#203638"),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(12, 9, 12, 9),
                Margin = new Thickness(0, 0, 0, 7)
            };

            Grid grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.Children.Add(details);

            TextBlock statusText = new TextBlock
            {
                Text = status,
                Foreground = Brush(statusColor),
                FontSize = 11,
                FontWeight = FontWeights.Bold,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(12, 1, 0, 0)
            };
            Grid.SetColumn(statusText, 1);
            grid.Children.Add(statusText);
            row.Child = grid;
            return row;
        }

        private Border CreateModRow(ModPreflightEntry mod)
        {
            string status;
            string statusColor;

            if (mod.Issue == ModPreflightIssue.InvalidArchive)
            {
                status = "INVALID ARCHIVE";
                statusColor = "#FF7777";
            }
            else if (mod.Issue == ModPreflightIssue.Incompatible)
            {
                status = "INCOMPATIBLE";
                statusColor = "#FF7777";
            }
            else if (mod.HasDuplicateId)
            {
                status = "DUPLICATE ID";
                statusColor = "#FFA64D";
            }
            else if (mod.Issue == ModPreflightIssue.UnknownCompatibility)
            {
                status = "UNKNOWN";
                statusColor = "#E8C66A";
            }
            else
            {
                status = "OK";
                statusColor = "#66D6B8";
            }

            StackPanel details = new StackPanel();
            details.Children.Add(new TextBlock
            {
                Text = mod.DisplayName,
                Foreground = Brushes.White,
                FontWeight = FontWeights.SemiBold,
                TextWrapping = TextWrapping.Wrap
            });

            if (!string.IsNullOrWhiteSpace(mod.ModId))
            {
                details.Children.Add(new TextBlock
                {
                    Text = mod.ModId,
                    Foreground = Brush("#91A7A2"),
                    FontSize = 11,
                    Margin = new Thickness(0, 2, 0, 0)
                });
            }

            if (!string.IsNullOrWhiteSpace(mod.Details))
            {
                details.Children.Add(new TextBlock
                {
                    Text = mod.Details,
                    Foreground = Brush("#B8C8C5"),
                    FontSize = 11,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 4, 0, 0)
                });
            }

            Border row = new Border
            {
                Background = Brush("#203638"),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(12, 9, 12, 9),
                Margin = new Thickness(0, 0, 0, 7)
            };

            Grid grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            grid.Children.Add(details);

            TextBlock statusText = new TextBlock
            {
                Text = status,
                Foreground = Brush(statusColor),
                FontSize = 11,
                FontWeight = FontWeights.Bold,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(12, 1, 0, 0)
            };
            Grid.SetColumn(statusText, 1);
            grid.Children.Add(statusText);

            row.Child = grid;
            return row;
        }

        private static Button CreateButton(string text, string background, string foreground)
        {
            return new Button
            {
                Content = text,
                MinWidth = 112,
                Height = 38,
                Padding = new Thickness(14, 5, 14, 5),
                Background = Brush(background),
                Foreground = Brush(foreground),
                BorderThickness = new Thickness(0),
                Cursor = System.Windows.Input.Cursors.Hand
            };
        }

        private static SolidColorBrush Brush(string color) =>
            new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));

        private static (string Title, string Subtitle, string ModsLabel, string DisabledLabel,
            string NoMods, string ContinueLabel, string CancelLabel,
            string DependencyHeading, string DependencyNote, string ShaderNote) GetTexts()
        {
            return LanguageService.CurrentLanguage switch
            {
                "en-US" => (
                    "Pre-launch mod check",
                    "Read-only check of enabled JAR files. No files will be changed.",
                    "JAR mods: {0} · incompatible: {1} · unreadable: {2} · unknown: {3} · duplicate IDs: {4}",
                    "Disabled mods: {0}",
                    "No enabled JAR mods were found in this instance.",
                    "Continue to launch",
                    "Cancel",
                    "Dependency findings: {0} blocking · {1} warnings.",
                    "Dependency check",
                    "Shader packs are checked separately and are not included here."),
                "de-DE" => (
                    "Mod-Prüfung vor dem Start",
                    "Schreibgeschützte Prüfung aktiver JAR-Dateien. Es werden keine Dateien geändert.",
                    "JAR-Mods: {0} · inkompatibel: {1} · unlesbar: {2} · unbekannt: {3} · doppelte IDs: {4}",
                    "Deaktivierte Mods: {0}",
                    "Keine aktiven JAR-Mods in dieser Instanz gefunden.",
                    "Trotzdem starten",
                    "Abbrechen",
                    "Abhängigkeiten: {0} blockierend · {1} Warnungen.",
                    "Abhängigkeitsprüfung",
                    "Shader-Pakete werden separat geprüft und sind hier nicht enthalten."),
                _ => (
                    "Проверка модов перед запуском",
                    "Проверка JAR-файлов без изменений. Файлы не будут установлены, удалены или отключены.",
                    "JAR-моды: {0} · несовместимые: {1} · нечитаемые: {2} · неизвестно: {3} · повтор ID: {4}",
                    "Отключённые моды: {0}",
                    "В этой сборке не найдено активных JAR-модов.",
                    "Всё равно запустить",
                    "Отмена",
                    "Зависимости: блокирующих проблем — {0}, предупреждений — {1}.",
                    "Проверка зависимостей",
                    "Шейдеры проверяются отдельно и здесь не учитываются.")
            };
        }
    }
}
