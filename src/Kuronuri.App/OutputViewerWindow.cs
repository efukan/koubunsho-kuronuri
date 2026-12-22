using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Kuronuri.Core.Export;
using Kuronuri.Core.Pdfium;
using Kuronuri.Core.Rendering;

namespace Kuronuri.App
{
    /// <summary>
    /// Read-only view of a disclosure PDF just created (ARCHITECTURE §11.8 「開いて確認」). It opens beside the work in
    /// progress instead of replacing it. The file is opened read-only through the PDFium worker; pages are rendered to
    /// a fixed width when they scroll into view and kept in this window's own cache, which goes with the window.
    /// Built in code; no XAML.
    /// </summary>
    public sealed class OutputViewerWindow : Window
    {
        private const double PageWidthDip = 760;
        private readonly PdfiumWorker _worker;
        private readonly string _path;
        private readonly TextBlock _status;
        private readonly ItemsControl _pages;
        private readonly CancellationTokenSource _cts = new CancellationTokenSource();
        private PdfDoc? _doc;
        private PageRenderService? _svc;

        public OutputViewerWindow(PdfiumWorker worker, string path)
        {
            _worker = worker; _path = path;
            Title = "開示用PDFの確認（閲覧のみ） - " + Path.GetFileName(path);
            // Fits the work area (1366×768 and scaled screens): the title bar must stay on the screen.
            var work = SystemParameters.WorkArea;
            Width = Math.Max(480, Math.Min(860, work.Width * 0.9));
            Height = Math.Max(360, Math.Min(900, work.Height * 0.92));
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            FontFamily = (FontFamily)Application.Current.FindResource("UiFont");
            FontSize = 13;
            Themes.ThemeManager.Attach(this);

            var head = new Border { Padding = new Thickness(14, 8, 14, 8), BorderThickness = new Thickness(0, 0, 0, 1) };
            head.SetResourceReference(Border.BackgroundProperty, "Bg.Bar");
            head.SetResourceReference(Border.BorderBrushProperty, "Stroke.Divider");
            var headText = new StackPanel();
            headText.Children.Add(new TextBlock { Text = "外部に交付する開示用PDFです（このウィンドウでは編集できません）", FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
            _status = new TextBlock { Text = "開いています…", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0), FontSize = 12 };
            _status.SetResourceReference(TextBlock.ForegroundProperty, "Text.Secondary");
            headText.Children.Add(_status);
            head.Child = headText;
            DockPanel.SetDock(head, Dock.Top);

            _pages = new ItemsControl { ItemTemplate = PageTemplate(), Margin = new Thickness(0, 12, 0, 12) };
            _pages.ItemsPanel = new ItemsPanelTemplate(new FrameworkElementFactory(typeof(VirtualizingStackPanel)));
            VirtualizingPanel.SetIsVirtualizing(_pages, true);
            VirtualizingPanel.SetScrollUnit(_pages, ScrollUnit.Pixel);
            ScrollViewer.SetCanContentScroll(_pages, true);
            _pages.Template = ScrollingTemplate();
            // The wheel scrolls by pixels here: the virtualizing panel left alone did not move on the wheel (checked on the
            // real window), while the scroll bar worked.
            _pages.PreviewMouseWheel += (s, e) =>
            {
                if (_pages.Template.FindName(ScrollName, _pages) is not ScrollViewer sv) return;
                sv.ScrollToVerticalOffset(sv.VerticalOffset - e.Delta);
                e.Handled = true;
            };

            var dock = new DockPanel();
            dock.Children.Add(head);
            dock.Children.Add(_pages);
            var bg = new Border { Child = dock };
            bg.SetResourceReference(Border.BackgroundProperty, "Bg.Canvas");
            Content = bg;

            Loaded += async (s, e) => await LoadAsync();
            Closed += (s, e) => Release();
        }

        /// <summary>Closes the windows that show this file: they hold it open, so it could not be written again, and what
        /// they show is about to be replaced. The file is let go on the worker before any job queued after this.</summary>
        public static void CloseFor(Window owner, string path)
        {
            foreach (var w in owner.OwnedWindows.OfType<OutputViewerWindow>().ToList())
                if (string.Equals(w._path, path, StringComparison.OrdinalIgnoreCase) || SavePathGuard.SameFile(w._path, path)) w.Close();
        }

        private async Task LoadAsync()
        {
            List<PageVM> pages;
            try
            {
                double scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
                pages = await _worker.Run(() =>
                {
                    _doc = PdfDoc.FromFile(_path);   // read-only, FileShare.Read
                    _svc = new PageRenderService(_worker, _doc, new PageBitmapCache(160L << 20, 48), new PageBitmapCache(1, 1));
                    var list = new List<PageVM>();
                    int n = _doc.PageCount;
                    for (int i = 0; i < n; i++)
                    {
                        _cts.Token.ThrowIfCancellationRequested();
                        using var page = _doc.LoadPage(i);
                        list.Add(new PageVM(i, n, page.Width, page.Height, scale, () => _svc, _cts.Token));
                    }
                    return list;
                }, _cts.Token);
            }
            catch (Exception ex) when (ex is PdfLoadException || ex is IOException || ex is UnauthorizedAccessException || ex is OperationCanceledException || ex is ObjectDisposedException)
            {
                if (!_cts.IsCancellationRequested) _status.Text = "開示用PDFを開けませんでした。ファイルが移動・削除されていないか確認してください。";
                return;
            }
            if (_cts.IsCancellationRequested) return;
            _pages.ItemsSource = pages;
            _status.Text = pages.Count + " ページ。黒塗りの下の文字や情報が残っていないことは作成時に自動で確認済みです。黒塗りの位置・ページの向き・除いたページを目で確認してください。";
        }

        private void Release()
        {
            _cts.Cancel();
            // On the worker, after the job that opens the file: closing the window before that job has finished must not
            // leave the file open.
            _ = _worker.Run(() =>
            {
                _svc?.Dispose(); _doc?.Dispose();
                _svc = null; _doc = null;
            }).ContinueWith(t => { var _ = t.Exception; }, TaskScheduler.Default);
        }

        private static DataTemplate PageTemplate()
        {
            var panel = new FrameworkElementFactory(typeof(StackPanel));
            panel.SetValue(MarginProperty, new Thickness(0, 0, 0, 14));
            panel.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
            var card = new FrameworkElementFactory(typeof(Border));
            card.SetValue(Border.BackgroundProperty, Brushes.White);
            card.SetValue(Border.BorderThicknessProperty, new Thickness(1));
            card.SetResourceReference(Border.BorderBrushProperty, "Stroke.Card");
            var img = new FrameworkElementFactory(typeof(Image));
            img.SetBinding(Image.SourceProperty, new System.Windows.Data.Binding(nameof(PageVM.Image)));
            img.SetBinding(WidthProperty, new System.Windows.Data.Binding(nameof(PageVM.WidthDip)));
            img.SetBinding(HeightProperty, new System.Windows.Data.Binding(nameof(PageVM.HeightDip)));
            img.SetValue(Image.StretchProperty, Stretch.Fill);
            card.AppendChild(img);
            panel.AppendChild(card);
            var label = new FrameworkElementFactory(typeof(TextBlock));
            label.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding(nameof(PageVM.Label)));
            label.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
            label.SetValue(MarginProperty, new Thickness(0, 4, 0, 0));
            label.SetResourceReference(TextBlock.ForegroundProperty, "Text.Secondary");
            panel.AppendChild(label);
            return new DataTemplate { VisualTree = panel };
        }

        private const string ScrollName = "PART_Scroll";

        private static ControlTemplate ScrollingTemplate()
        {
            var sv = new FrameworkElementFactory(typeof(ScrollViewer), ScrollName);
            sv.SetValue(ScrollViewer.HorizontalScrollBarVisibilityProperty, ScrollBarVisibility.Auto);
            sv.SetValue(ScrollViewer.VerticalScrollBarVisibilityProperty, ScrollBarVisibility.Auto);
            sv.SetValue(ScrollViewer.CanContentScrollProperty, true);
            sv.SetValue(FocusableProperty, false);
            sv.AppendChild(new FrameworkElementFactory(typeof(ItemsPresenter)));
            return new ControlTemplate(typeof(ItemsControl)) { VisualTree = sv };
        }

        /// <summary>One page; the bitmap is requested when the page scrolls into view (virtualized list).</summary>
        private sealed class PageVM : INotifyPropertyChanged
        {
            private readonly Func<PageRenderService?> _svc;
            private readonly CancellationToken _token;
            private readonly RenderKey _key;
            private bool _requested;

            public PageVM(int index, int count, double wPt, double hPt, double dpiScale, Func<PageRenderService?> svc, CancellationToken token)
            {
                _svc = svc; _token = token;
                Label = (index + 1).ToString(CultureInfo.InvariantCulture) + " / " + count.ToString(CultureInfo.InvariantCulture);
                WidthDip = PageWidthDip;
                double h = wPt > 0 && hPt > 0 ? PageWidthDip * hPt / wPt : PageWidthDip;
                HeightDip = double.IsNaN(h) || double.IsInfinity(h) ? PageWidthDip : Math.Max(40, Math.Min(4000, h));
                double s = double.IsNaN(dpiScale) || double.IsInfinity(dpiScale) ? 1 : Math.Max(1, Math.Min(4, dpiScale));
                int w = Math.Max(1, (int)Math.Round(WidthDip * s)), hp = Math.Max(1, (int)Math.Round(HeightDip * s));
                if ((long)w * hp > PageRenderService.FullRenderLimitPixels)
                {
                    double k = Math.Sqrt((double)PageRenderService.FullRenderLimitPixels / ((long)w * hp));
                    w = Math.Max(1, (int)(w * k)); hp = Math.Max(1, (int)(hp * k));
                }
                _key = RenderKey.Full(index, w, hp);
            }

            public string Label { get; }
            public double WidthDip { get; }
            public double HeightDip { get; }

            public ImageSource? Image
            {
                get
                {
                    var svc = _svc();
                    if (svc == null || _token.IsCancellationRequested) return null;
                    var hit = svc.Pages.Get(_key);
                    if (hit != null) { _requested = false; return hit; }
                    if (!_requested)
                    {
                        _requested = true;
                        var sc = TaskScheduler.FromCurrentSynchronizationContext();
                        svc.RenderAsync(_key, _token).ContinueWith(t =>
                        {
                            var _ = t.Exception;
                            _requested = false;
                            if (t.Status == TaskStatus.RanToCompletion) PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Image)));
                        }, sc);
                    }
                    return null;
                }
            }

            public event PropertyChangedEventHandler? PropertyChanged;
        }
    }
}
