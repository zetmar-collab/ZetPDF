using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;

namespace ZetPDF.App.Services;

/// <summary>
/// Stosuje motyw do WSZYSTKICH okien aplikacji, także okien modułów (klasy pochodne od Window, które nie
/// dostają stylu niejawnego "Window"): przy Loaded przypina styl z kluczem typeof(Window) (DynamicResource),
/// ikonę aplikacji i ciemny/jasny pasek tytułu (DWM, Windows 10 20H1+ / 11).
/// </summary>
public static class WindowThemer
{
    private const int DwmUseImmersiveDarkMode = 20;
    private const int DwmUseImmersiveDarkModeOld = 19;
    private static bool _registered;
    private static bool _dark;
    private static BitmapFrame? _icon;

    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    /// <summary>Ikona aplikacji (Assets/ZetPDF.ico) lub null, gdy nie da się jej wczytać.</summary>
    public static BitmapFrame? AppIcon
    {
        get
        {
            if (_icon is not null) return _icon;
            try
            {
                _icon = BitmapFrame.Create(new Uri("pack://application:,,,/ZetPDF;component/Assets/ZetPDF.ico"));
            }
            catch (Exception)
            {
                _icon = null;
            }
            return _icon;
        }
    }

    public static void Register()
    {
        if (_registered) return;
        _registered = true;
        EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent, new RoutedEventHandler(OnWindowLoaded));
    }

    /// <summary>Przygotowuje okno przed pokazaniem (styl, ikona); pasek tytułu po utworzeniu uchwytu.</summary>
    public static void Prepare(Window window)
    {
        if (window.Style is null && window.ReadLocalValue(FrameworkElement.StyleProperty) == DependencyProperty.UnsetValue)
            window.SetResourceReference(FrameworkElement.StyleProperty, typeof(Window));
        if (window.Icon is null && AppIcon is { } icon) window.Icon = icon;
        if (new WindowInteropHelper(window).Handle != IntPtr.Zero) ApplyTitleBar(window, _dark);
        else window.SourceInitialized += (_, _) => ApplyTitleBar(window, _dark);
    }

    public static void ApplyToAllWindows(bool dark)
    {
        _dark = dark;
        if (Application.Current is null) return;
        foreach (Window w in Application.Current.Windows) ApplyTitleBar(w, dark);
    }

    private static void OnWindowLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is not Window w) return;
        if (w is not Fluent.RibbonWindow && w.Style is null && w.ReadLocalValue(FrameworkElement.StyleProperty) == DependencyProperty.UnsetValue)
            w.SetResourceReference(FrameworkElement.StyleProperty, typeof(Window));
        if (w.Icon is null && AppIcon is { } icon) w.Icon = icon;
        ApplyTitleBar(w, _dark);
        if (w is not Fluent.RibbonWindow && WorkArea(w) is { } area) FitToWorkArea(w, area);
    }

    /// <summary>
    /// Przy skalowaniu ekranu 150–200% wysokie okno wystawałoby poza ekran razem z przyciskami. Okno o zmiennym rozmiarze jest zmniejszane,
    /// a gdy to nie wystarcza (stały rozmiar albo większe minimum), pomniejszana jest też jego treść. <paramref name="area"/>: obszar
    /// roboczy monitora w jednostkach WPF.
    /// </summary>
    internal static void FitToWorkArea(Window w, Rect area)
    {
        if (w.WindowState != WindowState.Normal || w.ActualWidth <= 0 || w.ActualHeight <= 0 || (w.ActualWidth <= area.Width && w.ActualHeight <= area.Height)) return;
        bool resizable = w.ResizeMode is ResizeMode.CanResize or ResizeMode.CanResizeWithGrip && w.SizeToContent == SizeToContent.Manual;
        double needWidth = resizable ? Math.Max(w.MinWidth, Math.Min(w.ActualWidth, area.Width)) : w.ActualWidth;
        double needHeight = resizable ? Math.Max(w.MinHeight, Math.Min(w.ActualHeight, area.Height)) : w.ActualHeight;
        double scale = Math.Min(1, Math.Min(area.Width / needWidth, area.Height / needHeight));
        w.MinWidth = Math.Min(w.MinWidth, area.Width);
        w.MinHeight = Math.Min(w.MinHeight, area.Height);
        if (scale < 1 && w.Content is FrameworkElement content && content.LayoutTransform.Value.IsIdentity)
            content.LayoutTransform = new System.Windows.Media.ScaleTransform(scale, scale);
        if (w.SizeToContent == SizeToContent.Manual || resizable)
        {
            w.Width = Math.Min(area.Width, needWidth);
            w.Height = Math.Min(area.Height, needHeight);
        }
        w.MaxWidth = Math.Min(w.MaxWidth, area.Width);
        w.MaxHeight = Math.Min(w.MaxHeight, area.Height);
        w.UpdateLayout();
        w.Left = Math.Clamp(w.Left, area.Left, Math.Max(area.Left, area.Right - w.ActualWidth));
        w.Top = Math.Clamp(w.Top, area.Top, Math.Max(area.Top, area.Bottom - w.ActualHeight));
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo { public int Size; public NativeRect Monitor, Work; public int Flags; }

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, int flags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetMonitorInfoW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);

    private static Rect? WorkArea(Window w)
    {
        const int Nearest = 2;
        var hwnd = new WindowInteropHelper(w).Handle;
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (hwnd == IntPtr.Zero || !GetMonitorInfo(MonitorFromWindow(hwnd, Nearest), ref info)) return null;
        var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(w);
        return new Rect(info.Work.Left / dpi.DpiScaleX, info.Work.Top / dpi.DpiScaleY, (info.Work.Right - info.Work.Left) / dpi.DpiScaleX, (info.Work.Bottom - info.Work.Top) / dpi.DpiScaleY);
    }

    private static void ApplyTitleBar(Window w, bool dark)
    {
        try
        {
            var hwnd = new WindowInteropHelper(w).Handle;
            if (hwnd == IntPtr.Zero) return;
            int value = dark ? 1 : 0;
            if (DwmSetWindowAttribute(hwnd, DwmUseImmersiveDarkMode, ref value, sizeof(int)) != 0)
                DwmSetWindowAttribute(hwnd, DwmUseImmersiveDarkModeOld, ref value, sizeof(int));
        }
        catch (Exception)
        {
            // Starsze systemy bez DWM dark mode – pasek tytułu pozostaje systemowy.
        }
    }
}
