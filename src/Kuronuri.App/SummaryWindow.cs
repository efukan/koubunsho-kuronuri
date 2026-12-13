using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Kuronuri.App
{
    /// <summary>
    /// 不開示箇所のまとめ (ARCHITECTURE §11.11): the redactions grouped by reason, shown as plain text with a button that saves
    /// it as a .txt file. The text is not selectable, so nothing goes through the clipboard (§13).
    /// </summary>
    public sealed class SummaryWindow : Window
    {
        public SummaryWindow(string text, Func<bool> save)
        {
            Title = "不開示箇所のまとめ";
            Width = 560; Height = Math.Min(640, SystemParameters.WorkArea.Height * 0.85);
            MinWidth = 380; MinHeight = 300;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ShowInTaskbar = false;
            FontFamily = (FontFamily)Application.Current.FindResource("UiFont");
            Themes.ThemeManager.Attach(this);

            var root = new DockPanel { Margin = new Thickness(16) };
            var note = new TextBlock
            {
                Text = "黒塗りした箇所を理由ごとにまとめました。決定通知書の作成や、庁内での確認に使えます。テキストファイルに保存して、文書作成ソフトに貼り付けられます。",
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 10),
            };
            note.SetResourceReference(TextBlock.ForegroundProperty, "Text.Secondary");
            DockPanel.SetDock(note, Dock.Top);
            root.Children.Add(note);

            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
            var saveButton = new Button { Content = "テキストファイルに保存…", Padding = new Thickness(14, 5, 14, 5), Margin = new Thickness(0, 0, 8, 0) };
            if (Application.Current.TryFindResource("AccentButton") is Style accent) saveButton.Style = accent;
            saveButton.Click += (s, e) => { if (save()) Close(); };
            var close = new Button { Content = "閉じる", Padding = new Thickness(14, 5, 14, 5), MinWidth = 88, IsCancel = true };
            close.Click += (s, e) => Close();
            buttons.Children.Add(saveButton);
            buttons.Children.Add(close);
            DockPanel.SetDock(buttons, Dock.Bottom);
            root.Children.Add(buttons);

            var body = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, FontSize = 13, Margin = new Thickness(12) };
            var frame = new Border { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4) };
            frame.SetResourceReference(Border.BorderBrushProperty, "Stroke.Control");
            frame.SetResourceReference(Border.BackgroundProperty, "Bg.Layer");
            frame.Child = new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            root.Children.Add(frame);

            Content = root;
        }
    }
}
