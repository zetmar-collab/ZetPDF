using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;

namespace ZetPDF.App.Services;

/// <summary>Powiadomienie Windows przez ikonę w zasobniku (Windows 10/11 pokazuje je jak zwykłe powiadomienie); ikona znika po chwili.</summary>
internal static class TrayNotification
{
    private const int Add = 0, Modify = 1, Delete = 2;
    private const int HasIcon = 0x2, HasTip = 0x4, HasInfo = 0x10;
    private const int InfoIcon = 0x1, WarningIcon = 0x2;
    private static DispatcherTimer? _remove;

    public static void Show(Window? owner, string title, string text, bool warning)
    {
        if (owner is null) return;
        var handle = new WindowInteropHelper(owner).Handle;
        if (handle == IntPtr.Zero) return;
        var data = new NotifyIconData
        {
            Size = Marshal.SizeOf<NotifyIconData>(), Window = handle, Id = 1, Flags = HasIcon | HasTip | HasInfo,
            Icon = LoadIcon(IntPtr.Zero, warning ? 32515 : 32512), // ikony systemowe: ostrzeżenie / aplikacja
            Tip = "ZetPDF", InfoTitle = Cut(title, 63), Info = Cut(text, 255), InfoFlags = warning ? WarningIcon : InfoIcon,
        };
        if (!Shell_NotifyIcon(Modify, ref data)) Shell_NotifyIcon(Add, ref data);
        _remove?.Stop();
        _remove = new DispatcherTimer { Interval = TimeSpan.FromSeconds(12) };
        _remove.Tick += (_, _) =>
        {
            _remove.Stop();
            Shell_NotifyIcon(Delete, ref data);
        };
        _remove.Start();
    }

    private static string Cut(string s, int max) => s.Length <= max ? s : s[..max];

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NotifyIconData
    {
        public int Size;
        public IntPtr Window;
        public int Id, Flags, CallbackMessage;
        public IntPtr Icon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Tip;
        public int State, StateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string Info;
        public int Version;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string InfoTitle;
        public int InfoFlags;
        public Guid Guid;
        public IntPtr BalloonIcon;
    }

    [DllImport("shell32", CharSet = CharSet.Unicode, EntryPoint = "Shell_NotifyIconW")]
    private static extern bool Shell_NotifyIcon(int message, ref NotifyIconData data);

    [DllImport("user32", EntryPoint = "LoadIconW")]
    private static extern IntPtr LoadIcon(IntPtr instance, IntPtr name);
}
