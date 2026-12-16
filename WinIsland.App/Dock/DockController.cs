using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Extensions.Logging;
using WinIsland.App.ControlCenter;
using WinIsland.App.Shell;
using WinIsland.Core.Dock;
using WinIsland.Core.Interfaces;
using WinIsland.Core.Models;

namespace WinIsland.App.Dock;

/// <summary>
/// WinIsland's own dock: a real task manager in macOS clothes that leaves the Windows taskbar alone (hiding it is an
/// opt-in). It lists every app window the way the taskbar groups them (Store apps included), starts and activates apps,
/// shows live previews on hover, keeps minimised windows alive as live tiles that the magic lamp flies into, and runs
/// Stage Manager. Created when the dock is switched on, torn down (windows back, Windows as it was) when it is switched off
/// or the app exits. UI thread only.
/// </summary>
internal sealed partial class DockController
{
    private const int MaxParked = 8;
    private const string TrashParsingName = "shell:::{645FF040-5081-101B-9F08-00AA002F954E}";

    private sealed record Key(bool Enabled, DockMode Mode, bool HideTaskbar, bool Reserve, int Icon, double Magnify, bool Lamp,
        bool Live, bool Stage, string Ignore)
    {
        public static Key From(AppSettings s) => new(s.DockEnabled, s.DockMode, s.AutoHideWindowsTaskbar, s.DockReserveSpace, s.DockIconSize,
            s.DockMagnification, s.DockMagicLamp, s.DockLiveMinimize, s.StageManager, string.Join('|', s.StageIgnoreExes));
    }

    private readonly ISettingsService _settings;
    private readonly IUiDispatcher _ui;
    private readonly ILogger<DockController> _log;
    private readonly Dictionary<IntPtr, ThumbHost> _tiles = new();
    private readonly HashSet<IntPtr> _animating = new();
    private readonly List<IntPtr> _minimizeBatch = new();
    private readonly StableOrder _runningOrder = new(), _tileOrder = new();
    private readonly HoverPreview _hover = new();
    private readonly Dictionary<string, AppGroup> _groups = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, string?> _previousOther = new(StringComparer.OrdinalIgnoreCase);
    private IReadOnlyList<DockItem> _items = Array.Empty<DockItem>();

    private WindowTracker? _tracker;
    private WindowParker? _parker;
    private SystemTweaks? _tweaks;
    private AppIdentityResolver? _identity;
    private PinnedStore? _pins;
    private IconService? _icons;
    private DockWindow? _dock;
    private PreviewWindow? _preview;
    private EdgeAppBar? _bar;
    private StageController? _stage;
    private DispatcherTimer? _hoverTimer, _previewRelease;
    private Key? _applied;
    private bool _started, _hiddenForFullscreen, _refreshing, _refreshQueued, _tileRetry, _firstRefreshDone;
    private int _reservedThickness, _approvedBottom, _iconPx;
    private (int L, int T, int R, int B) _reservedMonitor;
    private IntPtr _foreground;
    private uint _taskbarCreated;

    /// <summary>The running controller, for the Settings page's buttons.</summary>
    public static DockController? Current { get; private set; }

    public DockController(ISettingsService settings, IUiDispatcher ui, ILogger<DockController> log)
    {
        _settings = settings; _ui = ui; _log = log;
    }

    // ---- life cycle -------------------------------------------------------------------------

    public void Start()
    {
        if (_started) return;
        _started = true;
        Current = this;

        // A crash, a kill or an older build may have left windows out of sight, the taskbar hidden or the minimise
        // animation off: put that right first, once, before either controller starts.
        RestoreEverything(_log);
        _tweaks = new SystemTweaks(_log);

        _settings.Changed += (_, _) => _ui.Post(OnSettingsChanged);
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged += OnDisplayChanged;
        Apply();
    }

    /// <summary>Gives everything back: windows, taskbar, animation, reserved strip. Used on exit.</summary>
    public void Stop()
    {
        if (!_started) return;
        _started = false;
        if (Current == this) Current = null;
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged -= OnDisplayChanged;
        Teardown();
    }

    /// <summary><c>WinIsland.exe --restore-all</c> (the uninstaller runs it): undo everything a previous run may have left.</summary>
    public static void RestoreEverything(ILogger? log)
    {
        WindowParker.RestoreFromJournal(log);
        SystemTweaks.RestoreTaskbar(log);
        SystemTweaks.RestoreAnimation(log);
    }

    private void OnSettingsChanged()
    {
        if (!_started) return;
        // "Import the pinned apps again" clears DockSeeded: starting over is what seeds the dock.
        if (Key.From(_settings.Current) != _applied || (!_settings.Current.DockSeeded && _settings.Current.DockMode == DockMode.Own)) Apply();
        else RequestRefresh();
    }

    private void OnDisplayChanged(object? sender, EventArgs e) => _ui.Post(() => { Reposition(force: true); ReconcileTiles(); });

    private void Apply()
    {
        var s = _settings.Current;
        _applied = Key.From(s);
        if (!s.DockEnabled || s.DockMode != DockMode.Own) { Teardown(); return; }

        try
        {
            if (!s.DockSeeded)
            {
                var pins = PinnedStore.ImportTaskbarPins();
                _ = _settings.UpdateAsync(x => x with { DockPinned = pins, DockSeeded = true });
            }
            EnsureCreated();

            _dock!.Configure(s.DockIconSize, s.DockMagnification);
            int px = Math.Clamp((int)Math.Ceiling(s.DockIconSize * Math.Max(1.0, s.DockMagnification) * _dock.DpiScale), 64, 128);
            if (px != _iconPx) { _iconPx = px; _icons!.Clear(); }

            if (s.AutoHideWindowsTaskbar) _tweaks!.HideTaskbar(); else _tweaks!.ShowTaskbar();
            if (s.DockLiveMinimize) _tweaks.DisableMinimizeAnimation(); else _tweaks.RestoreMinimizeAnimation();
            if (!s.DockLiveMinimize) ReleaseParked();
            if (s.StageManager) _stage!.Enable(); else _stage!.Disable();
            if (!s.DockReserveSpace) { _bar?.Remove(); _reservedThickness = 0; }

            _tracker!.Refresh();
            Refresh();
            MemoryTrimmer.Request();
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "The dock could not start; switching it off so Windows is left as it was");
            Teardown();
        }
    }

    private void EnsureCreated()
    {
        if (_dock is not null) return;

        var dispatcher = Application.Current.Dispatcher;
        _parker = new WindowParker(_log);
        _identity = new AppIdentityResolver();
        _pins = new PinnedStore();
        _icons = new IconService(dispatcher);
        _tracker = new WindowTracker(_log, _ui);
        _dock = new DockWindow();
        _dock.Configure(_settings.Current.DockIconSize, _settings.Current.DockMagnification);
        _dock.Show();
        WinIsland.App.Interop.WindowNative.BringToTopmost(_dock.Hwnd);
        _bar = new EdgeAppBar(_dock.Hwnd, Win32.ABE_BOTTOM, "WinIsland.DockBar");
        _stage = new StageController(_tracker, _parker, _log, () => _dock!.DpiScale,
            () => _settings.Current.StageIgnoreExes.ToHashSet(StringComparer.OrdinalIgnoreCase));
        _hoverTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(60) };
        _hoverTimer.Tick += OnHoverTick;

        _taskbarCreated = Win32.RegisterWindowMessage("TaskbarCreated");
        HwndSource.FromHwnd(_dock.Hwnd)?.AddHook(DockHook);

        _icons.Loaded += (key, image) => { _dock?.SetIcon(key, image); _preview?.SetIcon(key, image); };
        _dock.ItemClicked += OnItemClicked;
        _dock.ItemMiddleClicked += OnItemMiddleClicked;
        _dock.ItemMenuRequested += OnItemMenu;
        _dock.HoverChanged += OnHoverChanged;
        _parker.Changed += RequestRefresh;
        _tracker.Changed += RequestRefresh;
        _tracker.MinimizeStarted += OnMinimizeStarted;
        _tracker.ForegroundChanged += OnForeground;
        _tracker.WindowGone += h => { _stage?.OnWindowGone(h); _parker?.Forget(h); _identity?.Forget(h); };
        _tracker.Start();
    }

    private void Teardown()
    {
        try
        {
            _hoverTimer?.Stop();
            _previewRelease?.Stop();
            _stage?.Dispose();
            _parker?.RestoreAll();
            foreach (var t in _tiles.Values) t.Dispose();
            _tiles.Clear();
            _animating.Clear();
            _preview?.Close();
            _bar?.Remove();
            _tracker?.Dispose();
            _icons?.Dispose();
            if (_dock is not null) { HwndSource.FromHwnd(_dock.Hwnd)?.RemoveHook(DockHook); _dock.Close(); }
            _tweaks?.ShowTaskbar();
            _tweaks?.RestoreMinimizeAnimation();
        }
        catch (Exception ex) { _log.LogWarning(ex, "The dock did not shut down cleanly"); }
        finally
        {
            _stage = null; _parker = null; _tracker = null; _dock = null; _bar = null; _preview = null;
            _icons = null; _pins = null; _identity = null; _hoverTimer = null; _previewRelease = null;
            _reservedThickness = 0; _approvedBottom = 0; _iconPx = 0; _firstRefreshDone = false; _hiddenForFullscreen = false;
            _groups.Clear(); _previousOther.Clear(); _items = Array.Empty<DockItem>(); _hover.Reset();
        }
    }

    private IntPtr DockHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int WM_ACTIVATE = 0x0006, WM_WINDOWPOSCHANGED = 0x0047, WM_DISPLAYCHANGE = 0x007E, ABN_POSCHANGED = 1;
        if (_taskbarCreated != 0 && (uint)msg == _taskbarCreated)
        {
            // Explorer restarted and forgot every app bar (ours too).
            _ui.Post(() => { _bar?.Forget(); Reposition(force: true); });
        }
        else if (_bar is not null && (uint)msg == _bar.CallbackMessage)
        {
            // Another bar came, went or moved (the taskbar auto-hid, the top bar changed): the dock steps next to it again.
            if ((int)wParam == ABN_POSCHANGED) _ui.Post(() => Reposition(force: true));
        }
        else if (msg == WM_DISPLAYCHANGE) _ui.Post(() => Reposition(force: true));
        else if (msg == WM_WINDOWPOSCHANGED) _bar?.WindowPosChanged();
        else if (msg == WM_ACTIVATE) _bar?.Activate();
        return IntPtr.Zero;
    }

    // ---- building the dock ------------------------------------------------------------------

    private void RequestRefresh()
    {
        if (_refreshQueued || _dock is null) return;
        _refreshQueued = true;
        Application.Current.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => { _refreshQueued = false; Refresh(); }));
    }

    private void Refresh()
    {
        if (_dock is null || _tracker is null || _parker is null || _identity is null || _pins is null || _icons is null || _refreshing) return;
        _refreshing = true;
        try
        {
            var s = _settings.Current;

            // 1. The windows, each with who it really belongs to.
            var alive = new HashSet<IntPtr>();
            var wins = new List<WindowInfo>();
            int order = 0;
            foreach (var tw in _tracker.Windows)
            {
                var id = _identity.Resolve(tw.Hwnd, tw.ExePath);
                if (id is null) continue;
                alive.Add(tw.Hwnd);
                bool tile = _parker.ReasonOf(tw.Hwnd) == WindowParker.ReasonMinimized;
                int w = 0, h = 0;
                if (tile && _parker.OriginalRectOf(tw.Hwnd) is { } r) { w = r.Width; h = r.Height; }
                wins.Add(new WindowInfo(tw.Hwnd.ToInt64(), id.Aumid, id.ExePath, tw.Title, tw.Minimized && !tile, tile, order++, w, h));
            }
            _identity.Prune(alive);

            // 2. The pinned apps, then everything else grouped the way the taskbar groups it.
            var pinned = new List<PinnedStore.Resolved>();
            foreach (var id in s.DockPinned)
                if (_pins.Resolve(id) is { } r) pinned.Add(r);
            var byPinId = pinned.ToDictionary(p => p.Ref.Id, StringComparer.OrdinalIgnoreCase);
            var (pinnedGroups, otherGroups) = AppGrouper.Group(wins, pinned.Select(p => p.Ref).ToList(), TitleOf);
            var otherByKey = otherGroups.ToDictionary(g => g.Key, StringComparer.OrdinalIgnoreCase);
            var otherOrdered = _runningOrder.Apply(otherGroups.Select(g => g.Key)).Where(otherByKey.ContainsKey).Select(k => otherByKey[k]).ToList();

            TrackRecents(otherGroups);

            // 3. The slots.
            _groups.Clear();
            var apps = new List<DockItem>();
            foreach (var g in pinnedGroups.Concat(otherOrdered))
            {
                _groups[g.Key] = g;
                var icon = g.Pin is not null && byPinId.TryGetValue(g.Pin.Id, out var res) ? res.Icon : IconFor(g);
                apps.Add(new DockItem(DockItemKind.App, g.Key, g.Title)
                {
                    Icon = icon, Running = g.Running, Pinned = g.Pinned, WindowCount = g.Windows.Count,
                    Active = g.Windows.Any(w => w.Handle == _foreground.ToInt64()),
                });
            }

            var recents = new List<DockItem>();
            foreach (var rid in s.DockRecents)
            {
                if (recents.Count >= DockItems.MaxRecents) break;
                var r = _pins.Resolve(rid);
                if (r is null || byPinId.ContainsKey(r.Ref.Id) || wins.Any(r.Ref.Matches)) continue;
                recents.Add(new DockItem(DockItemKind.Recent, r.Ref.Id, r.Ref.Title) { Icon = r.Icon });
            }

            var tiles = new List<DockItem>();
            var tileCandidates = pinnedGroups.Concat(otherGroups).SelectMany(g => g.Windows.Where(w => w.Minimized || w.Parked).Select(w => (g, w))).ToList();
            var tileOrder = _tileOrder.Apply(tileCandidates.Select(t => t.w.Handle.ToString()));
            foreach (var key in tileOrder)
            {
                var (g, w) = tileCandidates.FirstOrDefault(t => t.w.Handle.ToString() == key);
                if (g is null) continue;
                var icon = g.Pin is not null && byPinId.TryGetValue(g.Pin.Id, out var res) ? res.Icon : IconFor(g);
                string title = Win32.GetTitle(new IntPtr(w.Handle));
                tiles.Add(new DockItem(DockItemKind.Tile, key, string.IsNullOrEmpty(title) ? g.Title : title)
                {
                    Icon = icon, Handle = w.Handle, Live = w.Parked, Aspect = w.Height > 0 ? (double)w.Width / w.Height : 1.6,
                });
            }

            var folders = new List<DockItem>();
            string downloads = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
            if (Directory.Exists(downloads))
                folders.Add(new DockItem(DockItemKind.Folder, downloads, "Downloads") { Icon = new IconSpec("folder:" + downloads.ToLowerInvariant(), new[] { downloads }) });
            var trash = new DockItem(DockItemKind.Trash, TrashParsingName, "Recycle Bin") { Icon = new IconSpec("shell:recyclebin", new[] { TrashParsingName }) };

            var controlCenter = s.ShowControlCenterInDock ? new DockItem(DockItemKind.ControlCenter, "control-center", "Control Center") : null;
            var items = DockItems.Build(apps, recents, folders, tiles, trash, controlCenter);
            _items = items;
            bool changed = _dock.SetItems(items, spec => spec is null ? null : _icons.TryGet(spec, _iconPx));

            Reposition();
            ReconcileTiles();
            if (_hover.Shown is { } shown) ShowPreview(shown);
            _firstRefreshDone = true;
            if (changed) MemoryTrimmer.Request();
        }
        catch (Exception ex) { _log.LogWarning(ex, "The dock could not be updated"); }
        finally { _refreshing = false; }
    }

    private string TitleOf(WindowInfo w)
    {
        if (_pins is null) return Path.GetFileNameWithoutExtension(w.ExePath);
        return IsStoreExe(w.ExePath) && !string.IsNullOrEmpty(w.Aumid) ? _pins.AumidTitle(w.Aumid) : _pins.ExeTitle(w.ExePath);
    }

    private static bool IsStoreExe(string exe) => exe.Contains(@"\WindowsApps\", StringComparison.OrdinalIgnoreCase);

    /// <summary>The places to look for an unpinned app's icon, best first (a Store app: its tile; a classic app: its exe).</summary>
    private static IconSpec IconFor(AppGroup g)
    {
        long hwnd = g.Newest?.Handle ?? 0;
        var candidates = new List<string>();
        bool store = g.ExePath is not null && IsStoreExe(g.ExePath);
        string appsFolder = string.IsNullOrEmpty(g.Aumid) ? "" : @"shell:AppsFolder\" + g.Aumid;
        bool hostExe = g.ExePath is null || g.ExePath.EndsWith("ApplicationFrameHost.exe", StringComparison.OrdinalIgnoreCase);
        if (store && appsFolder.Length > 0) candidates.Add(appsFolder);
        if (!hostExe) candidates.Add(g.ExePath!);
        if (!store && appsFolder.Length > 0) candidates.Add(appsFolder);
        string key = store && !string.IsNullOrEmpty(g.Aumid) ? "aumid:" + g.Aumid : "exe:" + (g.ExePath ?? g.Key).ToLowerInvariant();
        return new IconSpec(key, candidates, hwnd);
    }

    /// <summary>An app that was running and is not any more goes to the recent apps (unless it is pinned).</summary>
    private void TrackRecents(IReadOnlyList<AppGroup> others)
    {
        var now = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (var g in others) now[g.Key] = PinnedStore.IdFor(g);

        if (_firstRefreshDone)
        {
            foreach (var (key, id) in _previousOther)
            {
                if (now.ContainsKey(key) || id is null) continue;
                if (_settings.Current.DockPinned.Contains(id, StringComparer.OrdinalIgnoreCase)) continue;
                _ = _settings.UpdateAsync(x => x with { DockRecents = DockItems.PushRecent(x.DockRecents, id) });
            }
        }
        _previousOther = now;
    }

    // ---- placement --------------------------------------------------------------------------

    private static Win32.RECT PrimaryMonitor() => new() { Left = 0, Top = 0, Right = Win32.GetSystemMetrics(0), Bottom = Win32.GetSystemMetrics(1) };

    /// <summary>The top of the Windows taskbar when it sits visibly at the bottom (the dock stands above it), else the screen's bottom.</summary>
    private static int TaskbarTop(Win32.RECT monitor)
    {
        try
        {
            var d = new Win32.APPBARDATA { cbSize = Marshal.SizeOf<Win32.APPBARDATA>() };
            if (Win32.SHAppBarMessage(Win32.ABM_GETTASKBARPOS, ref d) == UIntPtr.Zero) return monitor.Bottom;
            var tray = Win32.FindWindow("Shell_TrayWnd", null);
            var st = new Win32.APPBARDATA { cbSize = Marshal.SizeOf<Win32.APPBARDATA>(), hWnd = tray };
            int state = (int)(ulong)Win32.SHAppBarMessage(Win32.ABM_GETSTATE, ref st);
            if ((state & Win32.ABS_AUTOHIDE) != 0) return monitor.Bottom;
            if (tray == IntPtr.Zero || !Win32.IsWindowVisible(tray)) return monitor.Bottom;
            bool atBottom = d.uEdge == Win32.ABE_BOTTOM && d.rc.Width >= monitor.Width / 2;
            return atBottom ? Math.Clamp(d.rc.Top, monitor.Top, monitor.Bottom) : monitor.Bottom;
        }
        catch { return monitor.Bottom; }
    }

    private void Reposition(bool force = false)
    {
        if (_dock is null || _hiddenForFullscreen) return;
        var s = _settings.Current;
        var monitor = PrimaryMonitor();
        double scale = _dock.DpiScale;
        int gap = (int)Math.Round(8 * scale);

        int limit;
        if (s.DockReserveSpace && _bar is not null)
        {
            // The strip is the pill and a gap above and below it. Ask the shell for it (it stacks it next to the Windows taskbar
            // and the top bar) only when something changed: setting it again and again would shake the other bars.
            int thickness = _dock.PillHeightPx + gap * 2;
            var bounds = (monitor.Left, monitor.Top, monitor.Right, monitor.Bottom);
            if (force || !_bar.IsRegistered || thickness != _reservedThickness || bounds != _reservedMonitor)
            {
                if (_bar.Reserve(monitor, thickness) is { } approved)
                {
                    _approvedBottom = approved.Bottom;
                    _reservedThickness = thickness;
                    _reservedMonitor = bounds;
                    var work = WorkArea();
                    _log.LogInformation("Dock strip {Thickness}px approved at {Top}-{Bottom}; work area is now {Left},{WTop} to {Right},{WBottom} on a {W}x{H} screen",
                        thickness, approved.Top, approved.Bottom, work.Left, work.Top, work.Right, work.Bottom, monitor.Width, monitor.Height);
                }
                else _approvedBottom = TaskbarTop(monitor);
            }
            limit = _approvedBottom > 0 ? _approvedBottom : TaskbarTop(monitor);
        }
        else
        {
            _bar?.Remove();
            _reservedThickness = 0;
            limit = TaskbarTop(monitor);
        }
        _dock.PlaceAtBottom(monitor, limit, gap);
    }

    private static Win32.RECT WorkArea()
    {
        var work = new Win32.RECT();
        Win32.SystemParametersInfoRect(Win32.SPI_GETWORKAREA, 0, ref work, 0);
        return work;
    }

    // ---- live tiles of minimised windows ----------------------------------------------------

    private void ReconcileTiles()
    {
        if (_dock is null) return;
        var live = _hiddenForFullscreen ? new List<DockItem>() : _items
            .Where(i => i.Kind == DockItemKind.Tile && i.Live && !_animating.Contains(new IntPtr(i.Handle))).ToList();
        var wanted = live.Select(i => new IntPtr(i.Handle)).ToHashSet();

        foreach (var gone in _tiles.Keys.Where(k => !wanted.Contains(k)).ToList())
        {
            _tiles[gone].Dispose();
            _tiles.Remove(gone);
        }

        double scale = _dock.DpiScale;
        bool missing = false;
        foreach (var item in live)
        {
            var h = new IntPtr(item.Handle);
            if (!Win32.IsWindow(h)) continue;
            if (_dock.SlotRectPx(item.SlotKey) is not { } r) { missing = true; continue; }

            if (!_tiles.TryGetValue(h, out var host))
            {
                host = new ThumbHost("WinIslandTile", 0x18, 0x1A, 0x1E);
                var captured = h;
                host.Clicked += (_, _, button) => OnTileClicked(captured, button);
                _tiles[h] = host;
            }
            host.Place(r.Left, r.Top, r.Width, r.Height, (int)Math.Round(8 * scale));

            int inset = Math.Max(2, (int)Math.Round(2 * scale));
            int bw = r.Width - inset * 2, bh = r.Height - inset * 2;
            var (fx, fy, fw, fh) = host.Thumbs.SourceSize(h) is { } sz ? TileLayout.Fit(sz.Width, sz.Height, bw, bh) : (0, 0, bw, bh);
            host.Thumbs.Show(h, inset + fx, inset + fy, inset + fx + fw, inset + fy + fh);
            host.Raise();
        }

        // A slot that was not laid out yet gets its tile a moment later, once, instead of staying missing.
        if (missing && !_tileRetry)
        {
            _tileRetry = true;
            Application.Current.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() => { _tileRetry = false; ReconcileTiles(); }));
        }
    }

    private void OnTileClicked(IntPtr hwnd, int button)
    {
        if (button == 1) { HidePreview(); RestoreWindow(hwnd); }
        else if (button == 2)
        {
            var item = _items.FirstOrDefault(i => i.Kind == DockItemKind.Tile && i.Handle == hwnd.ToInt64());
            if (item is not null) OnItemMenu(item);
        }
    }

    // ---- minimise: park it, tile it, lamp ---------------------------------------------------

    private async void OnMinimizeStarted(IntPtr hwnd)
    {
        try
        {
            var s = _settings.Current;
            if (!s.DockLiveMinimize || _parker is null || _dock is null || _stage is { Enabled: true }) return;

            bool first = _minimizeBatch.Count == 0;
            _minimizeBatch.Add(hwnd);
            if (!first) return;

            // "Show desktop" and Win+M minimise many windows at once: those are left to Windows, which restores them
            // together again. Only a single window being minimised is parked.
            await Task.Delay(45);
            var batch = _minimizeBatch.ToList();
            _minimizeBatch.Clear();
            if (batch.Count == 1) await MinimizeOne(batch[0], s);
        }
        catch (Exception ex)
        {
            _minimizeBatch.Clear();
            _log.LogWarning(ex, "Minimising a window failed");
        }
    }

    private async Task MinimizeOne(IntPtr hwnd, AppSettings s)
    {
        var parker = _parker;
        if (parker is null || _dock is null) return;
        if (parker.IsParked(hwnd) || parker.Count >= MaxParked || !WindowFilter.CanPark(hwnd) || !Win32.IsIconic(hwnd)) return;
        if (!parker.Park(hwnd, WindowParker.ReasonMinimized)) return;                 // it stays minimised the normal way (and gets an icon slot)

        _animating.Add(hwnd);
        Refresh();                                                                     // the tile's slot exists now; its picture waits for the lamp
        if (s.DockMagicLamp)
        {
            await Task.Delay(35);                                                      // let the window paint where it is now
            if (_parker is not null && _parker.IsParked(hwnd))
            {
                var image = WindowCapture.Grab(hwnd);
                var from = _parker.OriginalRectOf(hwnd);
                var slot = _dock?.SlotRectPx($"{DockItemKind.Tile}|{hwnd.ToInt64()}");
                if (image is not null && from is { } f && slot is { } t && OnPrimaryMonitor(f))
                {
                    GenieOverlay.Play(image, f, t, reverse: false, done: () => EndAnimation(hwnd));
                    return;
                }
            }
        }
        EndAnimation(hwnd);
    }

    private void EndAnimation(IntPtr hwnd)
    {
        _animating.Remove(hwnd);
        ReconcileTiles();
        MemoryTrimmer.Request();
    }

    /// <summary>Brings a tile's window back, with the lamp when it is on.</summary>
    private async void Unpark(IntPtr hwnd)
    {
        var parker = _parker;
        if (parker is null || _dock is null || !parker.IsParked(hwnd) || !_animating.Add(hwnd)) return;

        void Finish()
        {
            _animating.Remove(hwnd);
            if (_stage is { Enabled: true }) _stage.Select(hwnd); else _parker?.Restore(hwnd, activate: true);
        }

        try
        {
            ReconcileTiles();                                                          // the tile steps aside for the animation
            var from = parker.OriginalRectOf(hwnd);
            var slot = _dock.SlotRectPx($"{DockItemKind.Tile}|{hwnd.ToInt64()}");
            CapturedImage? image = _settings.Current.DockMagicLamp ? WindowCapture.Grab(hwnd) : null;
            await Task.Yield();

            if (image is not null && from is { } f && slot is { } t && OnPrimaryMonitor(f))
                GenieOverlay.Play(image, f, t, reverse: true, done: Finish);
            else Finish();
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Restoring {Window} failed", hwnd);
            Finish();
        }
    }

    private static bool OnPrimaryMonitor(Win32.RECT r)
    {
        int cx = (r.Left + r.Right) / 2, cy = (r.Top + r.Bottom) / 2;
        return cx >= 0 && cy >= 0 && cx < Win32.GetSystemMetrics(0) && cy < Win32.GetSystemMetrics(1);
    }

    private static void CloseWindow(IntPtr hwnd) => Win32.PostMessage(hwnd, Win32.WM_CLOSE, IntPtr.Zero, IntPtr.Zero);

    private void ReleaseParked()
    {
        if (_parker is null) return;
        foreach (var h in _parker.Handles.Where(h => _parker.ReasonOf(h) == WindowParker.ReasonMinimized).ToList())
            _parker.Restore(h, activate: false);
    }

    // ---- foreground -------------------------------------------------------------------------

    private void OnForeground(IntPtr hwnd)
    {
        _foreground = hwnd;

        // A fullscreen app or game owns the screen: the dock, its tiles and previews step out of the way.
        bool full = WindowFilter.IsFullscreen(hwnd);
        if (full != _hiddenForFullscreen)
        {
            _hiddenForFullscreen = full;
            if (full) { HidePreview(); _dock?.Hide(); _bar?.Remove(); _reservedThickness = 0; }
            else { _dock?.Show(); Reposition(force: true); }
            ReconcileTiles();
        }
        if (full) return;

        if (_stage is { Enabled: true }) _stage.OnForeground(hwnd);
        else if (_parker?.ReasonOf(hwnd) == WindowParker.ReasonMinimized) Unpark(hwnd);     // Alt+Tab (or the app itself) to a tile
        RequestRefresh();                                                                  // the active app's dots
    }

    // ---- clicks -----------------------------------------------------------------------------

    private void OnItemClicked(DockItem item)
    {
        try
        {
            switch (item.Kind)
            {
                case DockItemKind.App:
                case DockItemKind.Recent:
                    HidePreview();
                    ActivateGroup(item);
                    break;
                case DockItemKind.Tile:
                    HidePreview();
                    RestoreWindow(new IntPtr(item.Handle));
                    break;
                case DockItemKind.Folder:
                    Process.Start(new ProcessStartInfo("explorer.exe", $"\"{item.Key}\"") { UseShellExecute = true });
                    break;
                case DockItemKind.Trash:
                    Process.Start(new ProcessStartInfo("explorer.exe", "shell:RecycleBinFolder") { UseShellExecute = true });
                    break;
                case DockItemKind.ControlCenter:
                    HidePreview();
                    ControlCenterController.Current?.Toggle();
                    break;
            }
        }
        catch (Exception ex) { _log.LogWarning(ex, "Opening {Item} failed", item.Title); }
    }

    /// <summary>The middle button starts another copy of the app, like on the Windows taskbar.</summary>
    private void OnItemMiddleClicked(DockItem item)
    {
        if (item.Kind is not (DockItemKind.App or DockItemKind.Recent)) return;
        LaunchItem(item);
    }

    private void LaunchItem(DockItem item)
    {
        if (_pins is null) return;
        string? id = item.Kind == DockItemKind.Recent ? item.Key : _groups.TryGetValue(item.Key, out var g) ? PinnedStore.IdFor(g) : null;
        if (id is not null && _pins.Resolve(id) is { } r) _pins.Launch(r);
    }

    private void ActivateGroup(DockItem item)
    {
        if (item.Kind == DockItemKind.Recent || !_groups.TryGetValue(item.Key, out var g) || !g.Running)
        {
            LaunchItem(item);
            return;
        }

        var open = g.Open.OrderBy(w => w.Order).ToList();
        if (open.Count == 0)                                    // only minimised windows: bring the newest back
        {
            RestoreWindow(new IntPtr(g.Newest!.Handle));
            return;
        }

        var newest = new IntPtr(open[0].Handle);
        if (open.Count == 1 && newest == _foreground && !Win32.IsIconic(newest))
        {
            Win32.ShowWindow(newest, Win32.SW_MINIMIZE);        // clicking the active app's icon minimises it (the lamp follows)
            return;
        }
        WindowActivator.Activate(newest);
    }

    private void RestoreWindow(IntPtr hwnd)
    {
        if (_parker?.IsParked(hwnd) == true) Unpark(hwnd);
        else WindowActivator.Activate(hwnd);
    }

    // ---- context menus ----------------------------------------------------------------------

    private void OnItemMenu(DockItem item)
    {
        if (_dock is null) return;
        HidePreview();
        var menu = new List<(string? Header, Action? Run)>();
        switch (item.Kind)
        {
            case DockItemKind.App when _groups.TryGetValue(item.Key, out var g):
            {
                foreach (var w in g.Windows.OrderBy(w => w.Order).Take(8))
                {
                    var h = new IntPtr(w.Handle);
                    string title = Win32.GetTitle(h);
                    if (title.Length > 48) title = title[..47] + "\u2026";
                    menu.Add((string.IsNullOrWhiteSpace(title) ? g.Title : title, () => RestoreWindow(h)));
                }
                if (menu.Count > 0) menu.Add((null, null));
                string? id = PinnedStore.IdFor(g);
                if (id is not null) menu.Add((g.Pinned ? "Remove from Dock" : "Keep in Dock", () => TogglePin(id, g.Pinned)));
                if (id is not null) menu.Add(("Open new window", () => LaunchItem(item)));
                if (g.Running) menu.Add(("Close all windows", () => { foreach (var w in g.Windows) CloseWindow(new IntPtr(w.Handle)); }));
                break;
            }
            case DockItemKind.Recent:
                menu.Add(("Open", () => LaunchItem(item)));
                menu.Add(("Keep in Dock", () => TogglePin(item.Key, false)));
                break;
            case DockItemKind.Tile:
                menu.Add(("Show window", () => RestoreWindow(new IntPtr(item.Handle))));
                menu.Add(("Close window", () => CloseWindow(new IntPtr(item.Handle))));
                break;
            case DockItemKind.Trash:
                menu.Add(("Open", () => OnItemClicked(item)));
                menu.Add(("Empty Recycle Bin", () => Win32.SHEmptyRecycleBin(IntPtr.Zero, null, 0)));
                break;
            case DockItemKind.Folder:
                menu.Add(("Open", () => OnItemClicked(item)));
                break;
        }
        _dock.ShowMenu(item, menu);
    }

    private void TogglePin(string id, bool pinned) =>
        _ = _settings.UpdateAsync(s => s with
        {
            DockPinned = pinned ? s.DockPinned.Where(p => !string.Equals(p, id, StringComparison.OrdinalIgnoreCase)).ToList()
                                : s.DockPinned.Append(id).ToList(),
            DockRecents = s.DockRecents.Where(p => !string.Equals(p, id, StringComparison.OrdinalIgnoreCase)).ToList(),
        });

    // ---- previews on hover ------------------------------------------------------------------

    private static long Now() => Environment.TickCount64;

    private void OnHoverChanged(DockItem? item)
    {
        string? key = item is { Kind: DockItemKind.App, Running: true } ? item.SlotKey : null;
        _hover.PointerOnIcon(key, Now());
        if (_hover.Active) _hoverTimer?.Start();
    }

    private void OnHoverTick(object? sender, EventArgs e)
    {
        var (command, key) = _hover.Tick(Now());
        if (command == HoverPreview.Command.Show && key is not null) ShowPreview(key);
        else if (command == HoverPreview.Command.Hide) { _preview?.Dismiss(); SchedulePreviewRelease(); }
        if (!_hover.Active) _hoverTimer?.Stop();
    }

    private void ShowPreview(string slotKey)
    {
        if (_dock is null || _icons is null || _hiddenForFullscreen) return;
        var item = _items.FirstOrDefault(i => i.SlotKey == slotKey);
        if (item is null || !_groups.TryGetValue(item.Key, out var g) || g.Windows.Count == 0) { HidePreview(); return; }
        if (_dock.SlotRectPx(slotKey) is not { } anchor) return;

        var cards = g.Windows.OrderBy(w => w.Order).Take(8).Select(w =>
        {
            string title = Win32.GetTitle(new IntPtr(w.Handle));
            return new PreviewWindow.Card(w.Handle, string.IsNullOrWhiteSpace(title) ? g.Title : title, item.Icon, w.Minimized || w.Parked, w.Parked);
        }).ToList();

        if (_preview is null)
        {
            _preview = new PreviewWindow();
            _preview.Chosen += h => { HidePreview(); RestoreWindow(new IntPtr(h)); };
            _preview.CloseRequested += h => CloseWindow(new IntPtr(h));
            _preview.PointerOver += over => { _hover.PointerOnPopup(over, Now()); if (_hover.Active) _hoverTimer?.Start(); };
        }
        _previewRelease?.Stop();
        // The preview stands above the icons as they grow, not on top of them.
        var raised = new Win32.RECT { Left = anchor.Left, Right = anchor.Right, Top = anchor.Top - (int)(_dock.IconSize * 0.7 * _dock.DpiScale), Bottom = anchor.Bottom };
        _preview.Present(cards, raised, PrimaryMonitor(), spec => spec is null ? null : _icons.TryGet(spec, _iconPx));
    }

    private void HidePreview()
    {
        _hover.Reset();
        _preview?.Dismiss();
        SchedulePreviewRelease();
    }

    /// <summary>The preview window is only kept for a while after it was last shown: an idle dock holds no extra window.</summary>
    private void SchedulePreviewRelease()
    {
        if (_preview is null) return;
        if (_previewRelease is null)
        {
            _previewRelease = new DispatcherTimer { Interval = TimeSpan.FromSeconds(45) };
            _previewRelease.Tick += (_, _) =>
            {
                _previewRelease?.Stop();
                if (_preview is { IsVisible: false }) { _preview.Close(); _preview = null; MemoryTrimmer.Request(); }
            };
        }
        _previewRelease.Stop();
        _previewRelease.Start();
    }
}
