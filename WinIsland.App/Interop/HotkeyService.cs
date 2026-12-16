using System.Runtime.InteropServices;
using System.Windows.Interop;
using Microsoft.Extensions.Logging;
using WinIsland.Core.Interfaces;
using WinIsland.Core.Models;

namespace WinIsland.App.Interop;

/// <summary>
/// System-wide hotkeys through RegisterHotKey on a hidden message-only window. UI thread only.
/// Windows refuses a hotkey that another program already owns; Register then returns null.
/// </summary>
public sealed class HotkeyService : IHotkeyService, IDisposable
{
    private const int WM_HOTKEY = 0x0312;
    private const uint MOD_NOREPEAT = 0x4000;
    private static readonly IntPtr HWND_MESSAGE = new(-3);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint modifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    private readonly ILogger<HotkeyService> _log;
    private readonly HwndSource _source;
    private readonly Dictionary<int, Action> _handlers = new();
    private int _nextId = 1;
    private bool _disposed;

    public HotkeyService(ILogger<HotkeyService> log)
    {
        _log = log;
        _source = new HwndSource(new HwndSourceParameters("WinIsland.Hotkeys")
        {
            ParentWindow = HWND_MESSAGE,
            WindowStyle = 0
        });
        _source.AddHook(WndProc);
    }

    public IDisposable? Register(HotkeyGesture gesture, Action callback)
    {
        if (_disposed) return null;

        int id = _nextId++;
        uint modifiers = (uint)gesture.Modifiers | MOD_NOREPEAT;
        if (!RegisterHotKey(_source.Handle, id, modifiers, (uint)gesture.VirtualKey))
        {
            _log.LogWarning("RegisterHotKey failed for {Gesture} (Win32 error {Error})", gesture, Marshal.GetLastWin32Error());
            return null;
        }

        _handlers[id] = callback;
        return new Registration(this, id);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_HOTKEY && _handlers.TryGetValue(wParam.ToInt32(), out var callback))
        {
            handled = true;
            try { callback(); }
            catch (Exception ex) { _log.LogError(ex, "Hotkey handler failed"); }
        }
        return IntPtr.Zero;
    }

    private void Unregister(int id)
    {
        if (_disposed) return;
        if (_handlers.Remove(id)) UnregisterHotKey(_source.Handle, id);
    }

    public void Dispose()
    {
        if (_disposed) return;
        foreach (var id in _handlers.Keys.ToList()) UnregisterHotKey(_source.Handle, id);
        _handlers.Clear();
        _disposed = true;
        _source.Dispose();
    }

    private sealed class Registration(HotkeyService owner, int id) : IDisposable
    {
        private int _done;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _done, 1) == 0) owner.Unregister(id);
        }
    }
}
