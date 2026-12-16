using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using WinIsland.Core.Dock;

namespace WinIsland.App.Dock;

internal sealed partial class DockController
{
    /// <summary>
    /// Writes everything that matters when the dock misbehaves (icons, windows, groups, where the taskbar is, how much room the
    /// dock reserved) to <c>%LOCALAPPDATA%\WinIsland\dock-report.txt</c> and returns its path.
    /// </summary>
    public string WriteReport()
    {
        var sb = new StringBuilder();
        var clock = Stopwatch.StartNew();
        string Section(string title) => $"\n==== {title} ====";
        void Line(string text) => sb.AppendLine(text);

        try
        {
            var s = _settings.Current;
            Line($"WinIsland dock report, {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
            Line($"OS {Environment.OSVersion.VersionString}, 64-bit process {Environment.Is64BitProcess}, system DPI {Win32.GetDpiForSystem()}");
            var mon = PrimaryMonitor();
            var work = new Win32.RECT();
            Win32.SystemParametersInfoRect(Win32.SPI_GETWORKAREA, 0, ref work, 0);
            Line($"Primary screen {mon.Width}x{mon.Height}; work area {work.Left},{work.Top} to {work.Right},{work.Bottom}");
            var tb = new Win32.APPBARDATA { cbSize = Marshal.SizeOf<Win32.APPBARDATA>() };
            bool haveTb = Win32.SHAppBarMessage(Win32.ABM_GETTASKBARPOS, ref tb) != UIntPtr.Zero;
            var tray = Win32.FindWindow("Shell_TrayWnd", null);
            Line($"Taskbar: found={haveTb} edge={tb.uEdge} rect={tb.rc.Left},{tb.rc.Top},{tb.rc.Right},{tb.rc.Bottom} visible={tray != IntPtr.Zero && Win32.IsWindowVisible(tray)}; dock limit {TaskbarTop(mon)}");
            if (_dock is not null) { var pill = _dock.PillRectPx(); Line($"Dock pill {pill.Left},{pill.Top},{pill.Right},{pill.Bottom}; reserved {_reservedThickness}px (approved bottom {_approvedBottom}); icon px {_iconPx}"); }

            sb.AppendLine(Section("Settings"));
            Line($"DockEnabled={s.DockEnabled} DockMode={s.DockMode} AutoHideWindowsTaskbar={s.AutoHideWindowsTaskbar} DockReserveSpace={s.DockReserveSpace}");
            Line($"IconSize={s.DockIconSize} Magnification={s.DockMagnification} MagicLamp={s.DockMagicLamp} LiveMinimize={s.DockLiveMinimize} Stage={s.StageManager}");

            sb.AppendLine(Section("Pinned apps"));
            foreach (var id in s.DockPinned)
            {
                var r = _pins?.Resolve(id);
                if (r is null) { Line($"{id}\n    NOT RESOLVED (missing file or unreadable shortcut)"); continue; }
                Line($"{id}\n    title='{r.Ref.Title}' aumid={r.Ref.Aumid ?? "-"} exe={r.Ref.ExePath ?? "-"} launch={r.LaunchPath} viaAppsFolder={r.ViaAppsFolder}");
                foreach (var c in r.Icon.Candidates) LoadProbe(sb, c, clock);
            }

            sb.AppendLine(Section("Windows the dock sees"));
            if (_tracker is not null)
                foreach (var tw in _tracker.Windows)
                {
                    var h = tw.Hwnd;
                    Win32.GetWindowThreadProcessId(h, out uint pid);
                    var id = _identity?.Resolve(h, tw.ExePath);
                    int ex = Win32.GetWindowLong(h, Win32.GWL_EXSTYLE);
                    Line($"0x{h.ToInt64():X} pid={pid} class={Win32.GetClass(h)} iconic={tw.Minimized} parked={_parker?.ReasonOf(h) ?? "-"} cloaked={Win32.IsCloaked(h)} exstyle=0x{ex:X}");
                    Line($"    exe={tw.ExePath} -> identity exe={id?.ExePath ?? "?"} aumid={id?.Aumid ?? "-"} uwp={id?.Uwp}");
                    Line($"    title='{Trunc(tw.Title)}'");
                }

            sb.AppendLine(Section("Dock slots"));
            foreach (var i in _items)
            {
                string icon = i.Icon is null ? "-" : $"{i.Icon.Key} [{_icons?.State(i.Icon.Key)}]";
                Line($"{i.Kind,-8} '{Trunc(i.Title)}' key={Trunc(i.Key)} running={i.Running} pinned={i.Pinned} windows={i.WindowCount} live={i.Live} icon={icon}");
                if (i.Icon is not null && _icons is not null && _icons.State(i.Icon.Key) != "loaded")
                    foreach (var c in i.Icon.Candidates) LoadProbe(sb, c, clock);
            }

            sb.AppendLine(Section("Live tiles"));
            foreach (var (h, host) in _tiles)
            {
                var size = host.Thumbs.SourceSize(h);
                Line($"0x{h.ToInt64():X} host 0x{host.Handle.ToInt64():X} thumbnail source {(size is { } z ? $"{z.Width}x{z.Height}" : "NONE")}");
            }
        }
        catch (Exception ex) { Line("REPORT FAILED: " + ex); }

        string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WinIsland", "dock-report.txt");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, sb.ToString());
        return path;
    }

    private static string Trunc(string s) => s.Length > 80 ? s[..79] + "\u2026" : s;

    private static void LoadProbe(StringBuilder sb, string candidate, Stopwatch clock)
    {
        if (clock.Elapsed > TimeSpan.FromSeconds(10)) { sb.AppendLine($"    icon candidate {candidate}: skipped (report took too long)"); return; }
        string detail = "";
        // The shell wants an STA thread; the probe runs on one of its own so that the report never blocks the dock.
        var t = new Thread(() => { IconService.LoadCandidate(candidate, 64, out detail); }) { IsBackground = true };
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        if (!t.Join(2000)) detail = "timed out";
        sb.AppendLine($"    icon candidate {candidate}: {detail}");
    }
}
