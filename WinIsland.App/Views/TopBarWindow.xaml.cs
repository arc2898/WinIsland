using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Extensions.Logging;
using WinIsland.App.Interop;
using WinIsland.App.Shell;
using WinIsland.App.ViewModels;
using WinIsland.Core.Models;

namespace WinIsland.App.Views;

/// <summary>What the shell or the system told the bar window that the controller should act on.</summary>
public enum BarSignal
{
    /// <summary>The shell says something may have changed the bar's room (taskbar moved, another bar came or went).</summary>
    ShellPositionChanged,
    /// <summary>A fullscreen app took the screen: the bar must get out of its way.</summary>
    FullscreenAppStarted,
    /// <summary>The fullscreen app is gone.</summary>
    FullscreenAppEnded,
    /// <summary>Resolution, monitors or DPI changed.</summary>
    DisplayChanged,
    /// <summary>Explorer restarted and forgot every app bar.</summary>
    ExplorerRestarted,
}

/// <summary>
/// The translucent bar along the top of the screen. A layered window like the island (the same mechanism that is
/// known to work), registered with the shell as an app bar so that it owns its strip of the screen. It only shows and
/// places things; the controller decides where it goes.
/// </summary>
public partial class TopBarWindow : Window
{
    private const int WM_ACTIVATE = 0x0006, WM_WINDOWPOSCHANGED = 0x0047, WM_DISPLAYCHANGE = 0x007E, WM_DPICHANGED = 0x02E0;

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern uint RegisterWindowMessageW(string name);

    private readonly IntPtr _hwnd;
    private readonly AppBar _appBar;
    private readonly ILogger<TopBarWindow> _log;
    private readonly uint _taskbarCreated;
    private ScreenRect _rect;

    public TopBarWindow(TopBarViewModel vm, ILogger<TopBarWindow> log)
    {
        InitializeComponent();
        DataContext = vm;
        _log = log;

        _hwnd = new WindowInteropHelper(this).EnsureHandle();
        WindowNative.MakeToolWindowNoActivate(_hwnd);

        _appBar = new AppBar(_hwnd, log);
        _taskbarCreated = RegisterWindowMessageW("TaskbarCreated");
        HwndSource.FromHwnd(_hwnd)?.AddHook(WndProc);
    }

    /// <summary>The shell or the system has news for the controller. Raised on the UI thread, from inside the window procedure.</summary>
    public event EventHandler<BarSignal>? Signalled;

    /// <summary>True while the shell holds a strip of the screen for this window.</summary>
    public bool IsReserving => _appBar.IsRegistered;

    /// <summary>Claims the strip along the top of the monitor; returns what the shell approved, or null if it refused.</summary>
    public ScreenRect? ReserveTop(ScreenRect monitorBounds, int heightPx) => _appBar.ReserveTop(monitorBounds, heightPx);

    /// <summary>Gives the strip back; maximized windows get the room again.</summary>
    public void ReleaseSpace() => _appBar.Remove();

    /// <summary>Explorer restarted: its list of app bars is empty, so the next reservation registers again.</summary>
    public void ForgetShellRegistration() => _appBar.Forget();

    /// <summary>Shows the bar (if it is not shown yet) and puts it exactly on <paramref name="rect"/>, physical pixels.</summary>
    public void ShowAt(ScreenRect rect)
    {
        _rect = rect;
        if (!IsVisible) Show();
        WindowNative.MoveAndSize(_hwnd, rect);      // Show() can reset the native position
    }

    /// <summary>Moves a shown bar; nothing happens when it is already there.</summary>
    public void MoveTo(ScreenRect rect)
    {
        if (rect == _rect) return;
        _rect = rect;
        WindowNative.MoveAndSize(_hwnd, rect);
    }

    public void HideBar()
    {
        if (IsVisible) Hide();
    }

    public void BringToTopmost() => WindowNative.BringToTopmost(_hwnd);
    public void SendToBottom() => WindowNative.SendToBottom(_hwnd);

    /// <summary>One line for the log: what WPF believes plus what Windows reports for the window.</summary>
    public string Describe() => $"visible={IsVisible} reserving={IsReserving} {WindowNative.Describe(_hwnd)}";

    /// <summary>Colours and translucency from the settings and the theme.</summary>
    public void ApplyAppearance(AppSettings s)
    {
        bool dark = Appearance.IsDark(s.Theme);
        var background = dark ? Color.FromRgb(0x1C, 0x1C, 0x1E) : Color.FromRgb(0xF3, 0xF3, 0xF3);
        background.A = (byte)Math.Round(255 * Math.Clamp(s.TopBarOpacity, 0.2, 1.0));

        Bar.Background = new SolidColorBrush(background);
        Bar.BorderBrush = new SolidColorBrush(dark ? Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x1F, 0x00, 0x00, 0x00));
        System.Windows.Documents.TextElement.SetForeground(Bar,
            new SolidColorBrush(dark ? Colors.White : Color.FromRgb(0x1B, 0x1B, 0x1B)));
    }

    /// <summary>The width in DIPs that the middle of the bar keeps free for the island's pill.</summary>
    public void SetCenterReserve(double dips) => CenterColumn.Width = new GridLength(Math.Max(0, dips));

    protected override void OnClosed(EventArgs e)
    {
        _appBar.Remove();
        base.OnClosed(e);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        try
        {
            if ((uint)msg == _appBar.CallbackMessage)
            {
                switch ((int)wParam.ToInt64())
                {
                    case AppBar.NotifyPosChanged:
                        Signalled?.Invoke(this, BarSignal.ShellPositionChanged);
                        break;
                    case AppBar.NotifyFullscreenApp:
                        Signalled?.Invoke(this, lParam != IntPtr.Zero ? BarSignal.FullscreenAppStarted : BarSignal.FullscreenAppEnded);
                        break;
                }
                handled = true;
                return IntPtr.Zero;
            }

            if ((uint)msg == _taskbarCreated)
            {
                Signalled?.Invoke(this, BarSignal.ExplorerRestarted);
                return IntPtr.Zero;
            }

            switch (msg)
            {
                case WM_DISPLAYCHANGE:
                case WM_DPICHANGED:
                    Signalled?.Invoke(this, BarSignal.DisplayChanged);
                    break;
                case WM_WINDOWPOSCHANGED:
                    _appBar.WindowPosChanged();
                    break;
                case WM_ACTIVATE:
                    _appBar.Activate();
                    break;
            }
        }
        catch (Exception ex)
        {
            // a window procedure must not throw: the message is simply left to the default handling
            _log.LogError(ex, "Handling window message 0x{Message:X} in the top bar failed", msg);
        }
        return IntPtr.Zero;
    }

    /// <summary>The Control Center button: opens (or closes) the panel. The bar itself never takes the focus.</summary>
    private void OnControlCenterClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        e.Handled = true;
        WinIsland.App.ControlCenter.ControlCenterController.Current?.Toggle();
    }
}
