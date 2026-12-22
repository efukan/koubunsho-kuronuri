using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Kuronuri.Core.Export;
using Kuronuri.Core.Model;

namespace Kuronuri.App
{
    public enum ExportConfirmChoice { Cancel, Create, ReviewUnset, ReviewPartial, ReviewMarks }

    /// <summary>
    /// The one check before a disclosure PDF is created (ARCHITECTURE §11.8): pages, exclusions, items, unset reasons,
    /// half-painted characters, inspection marks and output quality on one screen, instead of a row of message boxes. Built in code; no XAML.
    /// </summary>
    public sealed class ExportConfirmWindow : Window
    {
        public ExportConfirmChoice Choice { get; private set; } = ExportConfirmChoice.Cancel;
        /// <summary>Also save the work to the review PDF after creating (only offered when there is something to save).</summary>
        public bool AlsoSaveReview => _alsoSave?.IsChecked == true;
        private readonly CheckBox? _alsoSave;

        /// <param name="reviewSaveLabel">Text of the "also save the review PDF" box; null hides it (nothing to save).</param>
        public ExportConfirmWindow(ExportPreflight p, RedactionStyle style, int dpi, int jpegQuality, string? reviewSaveLabel)
        {
            Title = "開示用PDFを作成";
            Width = 520;
            SizeToContent = SizeToContent.Height;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ShowInTaskbar = false;
            FontFamily = (FontFamily)Application.Current.FindResource("UiFont");
            FontSize = 13;
            Themes.ThemeManager.Attach(this);
            var iconFont = (FontFamily)Application.Current.FindResource("IconFont");

            var root = new StackPanel { Margin = new Thickness(20, 16, 20, 16) };
            root.Children.Add(new TextBlock { Text = "次の内容で開示用PDFを作成します", FontSize = 17, FontWeight = FontWeights.SemiBold });
            root.Children.Add(Secondary("外部に交付するPDFです。内容を確認してから作成してください。", new Thickness(0, 4, 0, 12)));

            // Summary
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(120) });
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            AddRow(grid, "出力するページ", p.IncludedPages + " ページ（全 " + p.TotalPages + " ページ）");
            AddRow(grid, "除外するページ", p.ExcludedPages.Count == 0 ? "なし" : p.ExcludedPages.Count + " ページ（" + ExportPreflight.FormatPages(p.ExcludedPages) + "）", p.ExcludedPages.Count > 0);
            AddRow(grid, "黒塗り箇所", p.ItemCount + " 件", p.ItemCount == 0);
            AddRow(grid, "理由未設定", p.UnsetCount == 0 ? "なし" : p.UnsetCount + " 件（" + ExportPreflight.FormatPages(p.UnsetPages) + " ページ）", p.UnsetCount > 0);
            // Also says what could not be checked; no row when no output page has an item.
            if (p.Partial == null) AddRow(grid, "塗り半端", "調べられませんでした");
            else if (p.Partial.HasTargets) AddRow(grid, "塗り半端", p.Partial.Describe(), p.PartialCount > 0);
            if (p.Inspection.Total > 0) AddRow(grid, "見直し", p.Inspection.Describe(), p.Inspection.Remaining > 0);
            AddRow(grid, "見た目", style == RedactionStyle.WhiteWithBorder ? "白塗り+黒枠" : "黒塗り");
            AddRow(grid, "画質", dpi + " dpi・JPEG 品質 " + jpegQuality + "（「設定」で変更できます）");
            var card = new Border { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6), Padding = new Thickness(14, 8, 14, 8), Child = grid };
            card.SetResourceReference(Border.BackgroundProperty, "Bg.Layer");
            card.SetResourceReference(Border.BorderBrushProperty, "Stroke.Card");
            root.Children.Add(card);

            // Warnings: what used to be a row of message boxes.
            var warnings = new List<string>();
            if (p.UnsetCount > 0) warnings.Add("理由が設定されていない箇所が " + p.UnsetCount + " 件あります。「未設定の箇所を確認」で順に確認できます（F8 でも同じ）。");
            if (p.PartialCount > 0) warnings.Add("文字の一部だけ塗られている所が " + p.PartialCount + " か所あります（" + ExportPreflight.FormatPages(p.Partial!.SpotPages) + " ページ）。「塗り半端を確認」で順に確認できます（F9 でも同じ）。");
            if (p.Inspection.Remaining > 0) warnings.Add("見直しで「よい」になっていない箇所が " + p.Inspection.Remaining + " 件あります。「見直しの残りを確認」で、拡大して1件ずつ確かめられます。");
            if (p.ItemCount == 0) warnings.Add("黒塗り箇所が1つもありません。全ページがそのまま画像になります。");
            if (p.ExcludedPages.Count > 0) warnings.Add(ExportPreflight.FormatPages(p.ExcludedPages) + " ページを除いて作成します（確認用PDFには残ります）。");
            if (warnings.Count > 0)
            {
                var list = new StackPanel();
                foreach (var w in warnings)
                {
                    var row = new DockPanel { Margin = new Thickness(0, 2, 0, 2) };
                    var icon = new TextBlock { Text = "", FontFamily = iconFont, FontSize = 14, Margin = new Thickness(0, 2, 10, 0), VerticalAlignment = VerticalAlignment.Top };
                    icon.SetResourceReference(TextBlock.ForegroundProperty, "InfoBar.Warning.Icon");
                    DockPanel.SetDock(icon, Dock.Left);
                    row.Children.Add(icon);
                    row.Children.Add(new TextBlock { Text = w, TextWrapping = TextWrapping.Wrap });
                    list.Children.Add(row);
                }
                var box = new Border { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6), Padding = new Thickness(12, 8, 12, 8), Margin = new Thickness(0, 12, 0, 0), Child = list };
                box.SetResourceReference(Border.BackgroundProperty, "InfoBar.Warning.Bg");
                box.SetResourceReference(Border.BorderBrushProperty, "Stroke.Control");
                root.Children.Add(box);
            }

            root.Children.Add(Secondary("作成後、黒塗りの下の文字や情報が残っていないことを自動で検証します。検索で見つからない文字（画像の中の文字など）もあるため、全ページを目視でも確認してください。",
                new Thickness(0, 12, 0, 0)));

            if (reviewSaveLabel != null)
            {
                _alsoSave = new CheckBox
                {
                    Content = new TextBlock { Text = reviewSaveLabel, TextWrapping = TextWrapping.Wrap }, IsChecked = true, Margin = new Thickness(0, 12, 0, 0),
                    ToolTip = "作成した後で、黒塗り箇所と理由を確認用PDFに保存します（後で続きを作業したり、庁内で確認したりするため）",
                };
                root.Children.Add(_alsoSave);
            }

            // Buttons: the ways to look at what was warned about, then (on their own row) create / cancel.
            var checks = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
            Button? review = null;
            if (p.UnsetCount > 0)
            {
                review = new Button { Content = "未設定の箇所を確認", Padding = new Thickness(12, 4, 12, 4), Margin = new Thickness(8, 4, 0, 0) };
                review.Click += (s, e) => Finish(ExportConfirmChoice.ReviewUnset);
                checks.Children.Add(review);
            }
            Button? partial = null;
            if (p.PartialCount > 0)
            {
                partial = new Button { Content = "塗り半端を確認", Padding = new Thickness(12, 4, 12, 4), Margin = new Thickness(8, 4, 0, 0) };
                partial.Click += (s, e) => Finish(ExportConfirmChoice.ReviewPartial);
                checks.Children.Add(partial);
            }
            Button? marks = null;
            if (p.Inspection.Remaining > 0)
            {
                marks = new Button { Content = "見直しの残りを確認", Padding = new Thickness(12, 4, 12, 4), Margin = new Thickness(8, 4, 0, 0) };
                marks.Click += (s, e) => Finish(ExportConfirmChoice.ReviewMarks);
                checks.Children.Add(marks);
            }
            // With a warning, Enter does not create at once: the warning has to be read first.
            var create = new Button { Content = "保存先を選んで作成…", Padding = new Thickness(14, 4, 14, 4), Margin = new Thickness(0, 0, 8, 0), IsDefault = !p.HasWarnings };
            create.SetResourceReference(StyleProperty, "AccentButton");
            create.Click += (s, e) => Finish(ExportConfirmChoice.Create);
            var cancel = new Button { Content = "キャンセル", MinWidth = 88, Padding = new Thickness(12, 4, 12, 4), IsCancel = true };
            buttons.Children.Add(create);
            buttons.Children.Add(cancel);
            if (checks.Children.Count > 0) root.Children.Add(checks);
            root.Children.Add(buttons);

            Content = root;
            Loaded += (s, e) => (p.HasWarnings ? (review ?? partial ?? marks ?? cancel) : create).Focus();
        }

        private void Finish(ExportConfirmChoice choice)
        {
            Choice = choice;
            DialogResult = choice != ExportConfirmChoice.Cancel;
        }

        private static TextBlock Secondary(string text, Thickness margin)
        {
            var t = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Margin = margin, FontSize = 12 };
            t.SetResourceReference(TextBlock.ForegroundProperty, "Text.Secondary");
            return t;
        }

        private static void AddRow(Grid g, string label, string value, bool warn = false)
        {
            int r = g.RowDefinitions.Count;
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var l = new TextBlock { Text = label, Margin = new Thickness(0, 3, 8, 3) };
            l.SetResourceReference(TextBlock.ForegroundProperty, "Text.Secondary");
            var v = new TextBlock { Text = value, Margin = new Thickness(0, 3, 0, 3), TextWrapping = TextWrapping.Wrap };
            if (warn) { v.FontWeight = FontWeights.SemiBold; v.SetResourceReference(TextBlock.ForegroundProperty, "Text.Warn"); }
            Grid.SetRow(l, r); Grid.SetRow(v, r); Grid.SetColumn(v, 1);
            g.Children.Add(l); g.Children.Add(v);
        }
    }
}
