using System;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace OLBINOS.Laun4
{
    /// <summary>
    /// In-launcher Minecraft console. Hiding/closing this window never stops the game.
    /// </summary>
    public sealed class GameConsoleWindow : Window
    {
        private readonly RichTextBox _output;
        private bool _gameExited;
        private static readonly Regex ErrorPattern = new(
            @"\b(error|fatal|exception|crash|failed|failure)\b",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex WarningPattern = new(
            @"\b(warn|warning)\b",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        public GameConsoleWindow(string instanceName)
        {
            Title = $"OLBINOS — {instanceName} | Console";
            Width = 980;
            Height = 650;
            MinWidth = 640;
            MinHeight = 360;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Background = new SolidColorBrush(Color.FromRgb(23, 31, 34));
            Foreground = Brushes.White;

            _output = new RichTextBox
            {
                IsReadOnly = true,
                IsDocumentEnabled = false,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                Background = new SolidColorBrush(Color.FromRgb(12, 17, 19)),
                Foreground = new SolidColorBrush(Color.FromRgb(220, 228, 226)),
                BorderThickness = new Thickness(0),
                Padding = new Thickness(12),
                FontFamily = new FontFamily("Consolas"),
                FontSize = 12.5,
                Document = new FlowDocument { PagePadding = new Thickness(0) }
            };

            Content = _output;

            // While Minecraft is running, closing the view only hides it.
            // After the game exits, the window may close normally.
            Closing += (_, args) =>
            {
                if (_gameExited)
                    return;

                args.Cancel = true;
                Hide();
            };

            AppendOutput($"[OLBINOS] Консоль запущена для сборки: {instanceName}", false);
        }

        public void NotifyGameExited()
        {
            _gameExited = true;

            // A hidden console must not keep the WPF application alive.
            if (!IsVisible)
                Close();
        }

        public void AppendOutput(string line, bool standardError)
        {
            if (string.IsNullOrEmpty(line))
                return;

            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(new Action(() => AppendOutput(line, standardError)));
                return;
            }

            Brush color = standardError
                ? new SolidColorBrush(Color.FromRgb(255, 105, 97))
                : ErrorPattern.IsMatch(line)
                    ? new SolidColorBrush(Color.FromRgb(255, 105, 97))
                    : WarningPattern.IsMatch(line)
                        ? new SolidColorBrush(Color.FromRgb(255, 196, 87))
                        : line.Contains("Mod List:", StringComparison.OrdinalIgnoreCase) ||
                          line.Contains("ModLauncher", StringComparison.OrdinalIgnoreCase)
                            ? new SolidColorBrush(Color.FromRgb(66, 205, 181))
                            : new SolidColorBrush(Color.FromRgb(220, 228, 226));

            _output.Document.Blocks.Add(new Paragraph(new Run(line) { Foreground = color })
            {
                Margin = new Thickness(0),
                LineHeight = 16
            });

            while (_output.Document.Blocks.Count > 5000)
                _output.Document.Blocks.Remove(_output.Document.Blocks.FirstBlock);

            _output.ScrollToEnd();
        }
    }
}