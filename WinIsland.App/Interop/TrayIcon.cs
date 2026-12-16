using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using Microsoft.Extensions.Logging;
using WinIsland.Core;

namespace WinIsland.App.Interop;

public sealed record TrayMenuItem(string? Text, Action? Click, bool Checked = false)
{
    public static TrayMenuItem Separator { get; } = new(null, null);
}

/// <summary>
/// Notification-area icon without WinForms: Shell_NotifyIcon plus a native pop-up menu. UI thread only.
/// Left click toggles the island, right click opens the menu.
/// </summary>
public sealed class TrayIcon : IDisposable
{
    private const int WM_TRAY = 0x8000 + 1;           // WM_APP + 1
    private const int WM_LBUTTONUP = 0x0202, WM_RBUTTONUP = 0x0205, WM_NULL = 0;
    private const uint NIM_ADD = 0, NIM_DELETE = 2;
    private const uint NIF_MESSAGE = 0x1, NIF_ICON = 0x2, NIF_TIP = 0x4;
    private const uint MF_STRING = 0x0, MF_CHECKED = 0x8, MF_SEPARATOR = 0x800;
    private const uint TPM_RIGHTBUTTON = 0x2, TPM_BOTTOMALIGN = 0x20, TPM_RETURNCMD = 0x100;
    private const uint ICON_VERSION = 0x00030000;
    private const int SM_CXSMICON = 49;
    private const int IDI_APPLICATION = 32512;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NOTIFYICONDATA
    {
        public int cbSize;
        public IntPtr hWnd;
        public uint uID;
        public uint uFlags;
        public uint uCallbackMessage;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string szTip;
        public uint dwState;
        public uint dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string szInfo;
        public uint uVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string szInfoTitle;
        public uint dwInfoFlags;
        public Guid guidItem;
        public IntPtr hBalloonIcon;
    }

    [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X, Y; }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern bool Shell_NotifyIconW(uint message, ref NOTIFYICONDATA data);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern uint RegisterWindowMessageW(string name);
    [DllImport("user32.dll")] private static extern IntPtr CreatePopupMenu();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool AppendMenuW(IntPtr menu, uint flags, UIntPtr id, string? text);
    [DllImport("user32.dll")] private static extern int TrackPopupMenu(IntPtr menu, uint flags, int x, int y, int reserved, IntPtr hwnd, IntPtr rect);
    [DllImport("user32.dll")] private static extern bool DestroyMenu(IntPtr menu);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool PostMessageW(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out POINT point);
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll")] private static extern bool DestroyIcon(IntPtr icon);
    [DllImport("user32.dll")] private static extern IntPtr LoadIconW(IntPtr instance, IntPtr name);
    [DllImport("user32.dll")]
    private static extern IntPtr CreateIconFromResourceEx(byte[] bits, uint size, bool icon, uint version, int cx, int cy, uint flags);

    private readonly ILogger<TrayIcon> _log;
    private readonly Func<IReadOnlyList<TrayMenuItem>> _menu;
    private readonly Action _onLeftClick;
    private readonly string _tooltip;
    private readonly HwndSource _source;
    private readonly uint _taskbarCreated;
    private IntPtr _icon;
    private bool _ownsIcon;
    private bool _added;
    private bool _disposed;

    public TrayIcon(ILogger<TrayIcon> log, string tooltip, Func<IReadOnlyList<TrayMenuItem>> menu, Action onLeftClick)
    {
        _log = log;
        _tooltip = tooltip;
        _menu = menu;
        _onLeftClick = onLeftClick;
        _taskbarCreated = RegisterWindowMessageW("TaskbarCreated");

        _source = new HwndSource(new HwndSourceParameters("WinIsland.Tray") { ParentWindow = new IntPtr(-3), WindowStyle = 0 });
        _source.AddHook(WndProc);
        (_icon, _ownsIcon) = LoadAppIcon();
    }

    public void Show()
    {
        if (_added || _disposed) return;
        var data = NewData();
        _added = Shell_NotifyIconW(NIM_ADD, ref data);
        if (!_added) _log.LogWarning("Could not add the tray icon");
    }

    private NOTIFYICONDATA NewData() => new()
    {
        cbSize = Marshal.SizeOf<NOTIFYICONDATA>(),
        hWnd = _source.Handle,
        uID = 1,
        uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP,
        uCallbackMessage = WM_TRAY,
        hIcon = _icon,
        szTip = _tooltip,
        szInfo = "",
        szInfoTitle = ""
    };

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_TRAY)
        {
            handled = true;
            int mouse = (int)(lParam.ToInt64() & 0xFFFF);
            try
            {
                if (mouse == WM_LBUTTONUP) _onLeftClick();
                else if (mouse == WM_RBUTTONUP) ShowMenu();
            }
            catch (Exception ex) { _log.LogError(ex, "Tray action failed"); }
        }
        else if (_taskbarCreated != 0 && (uint)msg == _taskbarCreated)
        {
            _added = false;      // Explorer restarted: the icon is gone, add it again
            Show();
        }
        return IntPtr.Zero;
    }

    private void ShowMenu()
    {
        var items = _menu();
        IntPtr menu = CreatePopupMenu();
        try
        {
            for (int i = 0; i < items.Count; i++)
            {
                var item = items[i];
                if (item.Text is null) AppendMenuW(menu, MF_SEPARATOR, UIntPtr.Zero, null);
                else AppendMenuW(menu, MF_STRING | (item.Checked ? MF_CHECKED : 0), (UIntPtr)(uint)(i + 1), item.Text);
            }

            GetCursorPos(out var p);
            SetForegroundWindow(_source.Handle);     // required, or the menu does not close when you click elsewhere
            int chosen = TrackPopupMenu(menu, TPM_RETURNCMD | TPM_RIGHTBUTTON | TPM_BOTTOMALIGN, p.X, p.Y, 0, _source.Handle, IntPtr.Zero);
            PostMessageW(_source.Handle, WM_NULL, IntPtr.Zero, IntPtr.Zero);

            if (chosen > 0 && chosen <= items.Count) items[chosen - 1].Click?.Invoke();
        }
        finally { DestroyMenu(menu); }
    }

    // The .ico is embedded; pick the entry closest to the size the tray wants and let Windows build the HICON.
    private static (IntPtr Icon, bool Owned) LoadAppIcon()
    {
        try
        {
            using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("WinIsland.ico");
            if (stream is not null)
            {
                var bytes = new byte[stream.Length];
                int read = 0;
                while (read < bytes.Length)
                {
                    int n = stream.Read(bytes, read, bytes.Length - read);
                    if (n <= 0) break;
                    read += n;
                }

                int wanted = Math.Max(16, GetSystemMetrics(SM_CXSMICON));
                if (IconImagePicker.TryPick(bytes, wanted, out var image, out int size))
                {
                    IntPtr icon = CreateIconFromResourceEx(image, (uint)image.Length, true, ICON_VERSION, size, size, 0);
                    if (icon != IntPtr.Zero) return (icon, true);
                }
            }
        }
        catch (Exception) { /* fall through to the stock icon */ }

        return (LoadIconW(IntPtr.Zero, new IntPtr(IDI_APPLICATION)), false);   // shared: never destroyed
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        if (_added)
        {
            var data = NewData();
            Shell_NotifyIconW(NIM_DELETE, ref data);
        }
        if (_ownsIcon && _icon != IntPtr.Zero) DestroyIcon(_icon);
        _source.Dispose();
    }
}
