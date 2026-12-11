using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;

namespace Kuronuri.App.Themes
{
    /// <summary>
    /// Light / dark switching (ARCHITECTURE §11.7). The first merged dictionary of the application resources is the
    /// palette; replacing it re-colours everything that uses DynamicResource.
    /// </summary>
    public static class ThemeManager
    {
        public const string Light = "light", Dark = "dark";

        public static string Current { get; private set; } = Light;

        public static event EventHandler? Changed;

        public static void Apply(string theme)
        {
            theme = theme == Dark ? Dark : Light;
            var app = Application.Current;
            var palette = new ResourceDictionary { Source = new Uri("pack://application:,,,/Kuronuri;component/Themes/" + (theme == Dark ? "Dark" : "Light") + ".xaml") };
            if (app.Resources.MergedDictionaries.Count > 0) app.Resources.MergedDictionaries[0] = palette;
            else app.Resources.MergedDictionaries.Add(palette);
            Current = theme;
            foreach (Window w in app.Windows) ApplyTitleBar(w);
            Changed?.Invoke(null, EventArgs.Empty);
        }

        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [DllImport("dwmapi", PreserveSig = true)]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

        private const int DWMWA_USE_IMMERSIVE_DARK_MODE_OLD = 19, DWMWA_USE_IMMERSIVE_DARK_MODE = 20;

        /// <summary>Dark title bar in dark mode (Windows 10 2004+ / 11). Silently does nothing elsewhere.</summary>
        public static void ApplyTitleBar(Window w)
        {
            IntPtr hwnd = new WindowInteropHelper(w).Handle;
            if (hwnd == IntPtr.Zero) return;
            int on = Current == Dark ? 1 : 0;
            try
            {
                if (DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref on, sizeof(int)) != 0)
                    DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE_OLD, ref on, sizeof(int));
            }
            catch (DllNotFoundException) { }
            catch (EntryPointNotFoundException) { }
        }

        /// <summary>Call from a window constructor: applies the title bar colour once the handle exists.</summary>
        public static void Attach(Window w)
        {
            w.SourceInitialized += (s, e) => ApplyTitleBar(w);
            w.SetResourceReference(Control.BackgroundProperty, "Bg.Window");
            w.SetResourceReference(Control.ForegroundProperty, "Text.Primary");
        }
    }

    /// <summary>Command-bar button: a Fluent icon and an optional label. With <see cref="IsDropDown"/>, a click opens the ContextMenu.</summary>
    public class IconButton : Button
    {
        public static readonly DependencyProperty IconProperty = DependencyProperty.Register(nameof(Icon), typeof(string), typeof(IconButton), new PropertyMetadata(""));
        public static readonly DependencyProperty LabelProperty = DependencyProperty.Register(nameof(Label), typeof(string), typeof(IconButton), new PropertyMetadata(""));
        public static readonly DependencyProperty IsDropDownProperty = DependencyProperty.Register(nameof(IsDropDown), typeof(bool), typeof(IconButton), new PropertyMetadata(false));
        /// <summary>
        /// Split button: a click runs the command at once, and the ▾ part on the right (PART_Split) opens the ContextMenu
        /// with the related choices. The keyboard runs the command.
        /// </summary>
        public static readonly DependencyProperty IsSplitProperty = DependencyProperty.Register(nameof(IsSplit), typeof(bool), typeof(IconButton), new PropertyMetadata(false));

        /// <summary>Set on the command bar when it is too narrow: labels are hidden (icon only, the tooltip still names the button). Inherited.</summary>
        public static readonly DependencyProperty CompactProperty = DependencyProperty.RegisterAttached("Compact", typeof(bool), typeof(IconButton),
            new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.Inherits));
        /// <summary>Keeps the label even in compact mode (the main action).</summary>
        public static readonly DependencyProperty KeepLabelProperty = DependencyProperty.Register(nameof(KeepLabel), typeof(bool), typeof(IconButton), new PropertyMetadata(false));

        /// <summary>
        /// Set on the command bar for the large layout (ARCHITECTURE §11.7): a bigger icon above a label on every button.
        /// Labels are never hidden in this layout; the bar wraps onto more rows instead. Inherited.
        /// </summary>
        public static readonly DependencyProperty LargeProperty = DependencyProperty.RegisterAttached("Large", typeof(bool), typeof(IconButton),
            new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.Inherits | FrameworkPropertyMetadataOptions.AffectsMeasure));
        /// <summary>Only in the standard layout: in the large one the action is reached from a dropdown instead (so the bar fits on one row).</summary>
        public static readonly DependencyProperty StandardOnlyProperty = DependencyProperty.Register(nameof(StandardOnly), typeof(bool), typeof(IconButton), new PropertyMetadata(false));
        /// <summary>Only in the large layout (a dropdown that gathers buttons shown separately in the standard layout).</summary>
        public static readonly DependencyProperty LargeOnlyProperty = DependencyProperty.Register(nameof(LargeOnly), typeof(bool), typeof(IconButton), new PropertyMetadata(false));
        /// <summary>Shows only the icon in the standard layout (the label appears in the large layout).</summary>
        public static readonly DependencyProperty IconOnlyProperty = DependencyProperty.Register(nameof(IconOnly), typeof(bool), typeof(IconButton), new PropertyMetadata(false));

        public static bool GetCompact(DependencyObject d) => (bool)d.GetValue(CompactProperty);
        public static void SetCompact(DependencyObject d, bool v) => d.SetValue(CompactProperty, v);
        public static bool GetLarge(DependencyObject d) => (bool)d.GetValue(LargeProperty);
        public static void SetLarge(DependencyObject d, bool v) => d.SetValue(LargeProperty, v);
        public bool KeepLabel { get => (bool)GetValue(KeepLabelProperty); set => SetValue(KeepLabelProperty, value); }
        public bool IconOnly { get => (bool)GetValue(IconOnlyProperty); set => SetValue(IconOnlyProperty, value); }
        public bool StandardOnly { get => (bool)GetValue(StandardOnlyProperty); set => SetValue(StandardOnlyProperty, value); }
        public bool LargeOnly { get => (bool)GetValue(LargeOnlyProperty); set => SetValue(LargeOnlyProperty, value); }

        public string Icon { get => (string)GetValue(IconProperty); set => SetValue(IconProperty, value); }
        public string Label { get => (string)GetValue(LabelProperty); set => SetValue(LabelProperty, value); }
        public bool IsDropDown { get => (bool)GetValue(IsDropDownProperty); set => SetValue(IsDropDownProperty, value); }
        public bool IsSplit { get => (bool)GetValue(IsSplitProperty); set => SetValue(IsSplitProperty, value); }

        private bool _pressedOnSplit;   // the mouse went down on the ▾ part of a split button

        protected override void OnPreviewMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            _pressedOnSplit = IsSplit && GetTemplateChild("PART_Split") is UIElement part && part.IsMouseOver;
            base.OnPreviewMouseLeftButtonDown(e);
        }

        protected override void OnClick()
        {
            bool menu = (IsDropDown || _pressedOnSplit) && ContextMenu != null;
            _pressedOnSplit = false;
            if (menu)
            {
                ContextMenu!.PlacementTarget = this;
                ContextMenu.Placement = PlacementMode.Bottom;
                BindCommandTargets(ContextMenu.Items, this);
                ContextMenu.IsOpen = true;
                CommandManager.InvalidateRequerySuggested();
                return;
            }
            base.OnClick();
        }

        private static void BindCommandTargets(ItemCollection items, IInputElement target)
        {
            foreach (var obj in items)
            {
                if (obj is MenuItem mi)
                {
                    if (mi.Command != null && mi.CommandTarget == null) mi.CommandTarget = target;
                    if (mi.Items.Count > 0) BindCommandTargets(mi.Items, target);
                }
            }
        }
    }

    /// <summary>Command-bar toggle (radio group): the tools. The label is shown only in the large layout (<see cref="IconButton.LargeProperty"/>).</summary>
    public class IconRadio : RadioButton
    {
        public static readonly DependencyProperty IconProperty = DependencyProperty.Register(nameof(Icon), typeof(string), typeof(IconRadio), new PropertyMetadata(""));
        public static readonly DependencyProperty LabelProperty = DependencyProperty.Register(nameof(Label), typeof(string), typeof(IconRadio), new PropertyMetadata(""));


        public string Icon { get => (string)GetValue(IconProperty); set => SetValue(IconProperty, value); }
        public string Label { get => (string)GetValue(LabelProperty); set => SetValue(LabelProperty, value); }
    }
}
