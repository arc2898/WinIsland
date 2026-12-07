using WinIsland.Core.Dock;
using WinIsland.Core.Models;

namespace WinIsland.Tests;

public class DockMathTests
{
    [Fact]
    public void Magnify_peaks_under_the_pointer_and_fades_to_one()
    {
        Assert.True(DockMath.Magnify(0, 100, 1.6) > 1.59);
        Assert.Equal(1, DockMath.Magnify(100, 100, 1.6));
        Assert.InRange(DockMath.Magnify(50, 100, 1.6), 1.2, 1.4);
        Assert.Equal(1, DockMath.Magnify(10, 100, 1.0));
    }

    [Fact]
    public void Genie_starts_as_the_window_and_ends_inside_the_icon()
    {
        var s = new GenieStrip[48];
        DockMath.Genie(s, 200, 100, 800, 500, 640, 900, 60, 0);
        Assert.Equal(200, s[0].Left, 1);
        Assert.Equal(800, s[0].Width, 1);
        Assert.Equal(100, s[0].Top, 1);

        DockMath.Genie(s, 200, 100, 800, 500, 640, 900, 60, 1);
        Assert.All(s, x => Assert.Equal(640, x.Left + x.Width / 2, 0));
        Assert.All(s, x => Assert.Equal(60, x.Width, 0));
    }

    [Fact]
    public void Genie_never_produces_nonsense()
    {
        var s = new GenieStrip[40];
        for (double t = -0.5; t <= 1.5; t += 0.05)
        {
            DockMath.Genie(s, 0, 0, 1000, 700, 500, 1000, 50, t);
            Assert.All(s, x => { Assert.False(double.IsNaN(x.Left)); Assert.True(x.Width > 0); Assert.True(x.Height > 0); });
        }
    }
}

public class AppGroupingTests
{
    private static WindowInfo W(long h, string exe, int order, string? aumid = null, bool min = false, bool parked = false) =>
        new(h, aumid, exe, "t" + h, min, parked, order);

    private static string Title(WindowInfo w)
    {
        var name = w.ExePath[(w.ExePath.LastIndexOf('\\') + 1)..];
        return name[..name.LastIndexOf('.')];
    }

    [Fact]
    public void Windows_of_one_app_share_a_group_and_pinned_apps_come_first_in_their_order()
    {
        var windows = new[] { W(1, @"C:\a\brave.exe", 0), W(2, @"C:\a\notepad.exe", 1), W(3, @"C:\a\brave.exe", 2) };
        var pinned = new[]
        {
            new PinnedRef("p1", "Explorer", null, @"C:\a\explorer.exe"),
            new PinnedRef("p2", "Brave", null, @"C:\A\BRAVE.EXE"),
        };
        var (pin, other) = AppGrouper.Group(windows, pinned, Title);

        Assert.Equal(2, pin.Count);
        Assert.False(pin[0].Running);
        Assert.Equal(2, pin[1].Windows.Count);       // matched ignoring case
        Assert.Single(other);
        Assert.Equal("notepad", other[0].Title);
    }

    [Fact]
    public void A_store_app_is_recognised_by_its_AppUserModelID_not_by_the_host_exe()
    {
        var frame = @"C:\Windows\System32\ApplicationFrameHost.exe";
        var windows = new[]
        {
            W(1, frame, 0, aumid: "Microsoft.WindowsCalculator_8wekyb3d8bbwe!App"),
            W(2, frame, 1, aumid: "Microsoft.Paint_8wekyb3d8bbwe!App"),
        };
        var pinned = new[] { new PinnedRef("uwp:Microsoft.Paint_8wekyb3d8bbwe!App", "Paint", "Microsoft.Paint_8wekyb3d8bbwe!App", null) };
        var (pin, other) = AppGrouper.Group(windows, pinned, Title);

        Assert.Single(pin[0].Windows);
        Assert.Equal(2, pin[0].Windows[0].Handle);
        Assert.Single(other);
        Assert.Equal(1, other[0].Windows[0].Handle);
    }

    [Fact]
    public void Groups_know_which_windows_are_open_and_which_is_newest()
    {
        var g = new AppGroup("k", "t", null, "x.exe", null, new[] { W(1, "x.exe", 3, min: true), W(2, "x.exe", 1), W(3, "x.exe", 2, parked: true) });
        Assert.Equal(2, g.Newest!.Handle);
        Assert.Single(g.Open);
    }

    [Fact]
    public void Running_apps_keep_the_order_they_started_in()
    {
        var order = new StableOrder();
        Assert.Equal(new[] { "a", "b", "c" }, order.Apply(new[] { "a", "b", "c" }));
        Assert.Equal(new[] { "a", "b", "c" }, order.Apply(new[] { "c", "a", "b" }));      // window stack changed: icons do not move
        Assert.Equal(new[] { "a", "c", "d" }, order.Apply(new[] { "d", "c", "a" }));      // b closed, d is new: goes last
    }
}

public class DockItemsTests
{
    private static DockItem App(string k) => new(DockItemKind.App, k, k);
    private static DockItem Recent(string k) => new(DockItemKind.Recent, k, k);

    [Fact]
    public void Dock_is_laid_out_like_macOS()
    {
        var items = DockItems.Build(
            new[] { App("a"), App("b") },
            new[] { Recent("r1"), Recent("r2"), Recent("r3"), Recent("r4") },
            new[] { new DockItem(DockItemKind.Folder, "dl", "Downloads") },
            new[] { new DockItem(DockItemKind.Tile, "42", "window") },
            new DockItem(DockItemKind.Trash, "t", "Trash"));

        Assert.Equal(3, items.Count(i => i.Kind == DockItemKind.Recent));
        Assert.Equal(2, items.Count(i => i.Kind == DockItemKind.Divider));
        Assert.Equal(DockItemKind.Trash, items[^1].Kind);
        Assert.Equal(DockItemKind.Tile, items[^2].Kind);
    }

    [Fact]
    public void No_recents_means_one_divider_and_nothing_at_all_means_nothing()
    {
        var items = DockItems.Build(new[] { App("a") }, Array.Empty<DockItem>(), Array.Empty<DockItem>(), Array.Empty<DockItem>(),
            new DockItem(DockItemKind.Trash, "t", "Trash"));
        Assert.Equal(1, items.Count(i => i.Kind == DockItemKind.Divider));
        Assert.Empty(DockItems.Build(Array.Empty<DockItem>(), Array.Empty<DockItem>(), Array.Empty<DockItem>(), Array.Empty<DockItem>(), null));
    }

    [Fact]
    public void Recents_are_most_recent_first_without_duplicates()
    {
        Assert.Equal(new[] { "B", "a", "c" }, DockItems.PushRecent(new[] { "a", "b", "c" }, "B"));
    }
}

public class HoverPreviewTests
{
    [Fact]
    public void Preview_appears_after_a_rest_and_not_before()
    {
        var h = new HoverPreview();
        h.PointerOnIcon("a", 0);
        Assert.Equal(HoverPreview.Command.None, h.Tick(100).Command);
        var (cmd, key) = h.Tick(HoverPreview.ShowDelayMs);
        Assert.Equal(HoverPreview.Command.Show, cmd);
        Assert.Equal("a", key);
    }

    [Fact]
    public void Passing_over_an_icon_shows_nothing()
    {
        var h = new HoverPreview();
        h.PointerOnIcon("a", 0);
        h.PointerOnIcon(null, 100);
        Assert.Equal(HoverPreview.Command.None, h.Tick(1000).Command);
    }

    [Fact]
    public void Moving_to_the_next_icon_switches_quickly_and_leaving_hides_after_a_grace_period()
    {
        var h = new HoverPreview();
        h.PointerOnIcon("a", 0);
        h.Tick(400);
        h.PointerOnIcon("b", 500);
        Assert.Equal(HoverPreview.Command.None, h.Tick(520).Command);
        Assert.Equal(("b"), h.Tick(500 + HoverPreview.SwitchDelayMs).Key);

        h.PointerOnIcon(null, 1000);
        Assert.Equal(HoverPreview.Command.None, h.Tick(1100).Command);
        Assert.Equal(HoverPreview.Command.Hide, h.Tick(1000 + HoverPreview.HideDelayMs).Command);
        Assert.False(h.Active);
    }

    [Fact]
    public void Reaching_the_preview_keeps_it_open()
    {
        var h = new HoverPreview();
        h.PointerOnIcon("a", 0);
        h.Tick(400);
        h.PointerOnIcon(null, 1000);
        h.PointerOnPopup(true, 1100);
        Assert.Equal(HoverPreview.Command.None, h.Tick(5000).Command);
        h.PointerOnPopup(false, 5000);
        Assert.Equal(HoverPreview.Command.Hide, h.Tick(5000 + HoverPreview.HideDelayMs).Command);
    }
}

public class TileAndIconTests
{
    [Fact]
    public void Tiles_keep_the_windows_proportions_within_limits()
    {
        Assert.Equal((77, 48), TileLayout.TileSize(1.6, 48));
        Assert.Equal((91, 48), TileLayout.TileSize(5.0, 48));       // a very wide window is capped
        Assert.Equal((43, 48), TileLayout.TileSize(0.2, 48));       // a very narrow one too
        Assert.Equal((77, 48), TileLayout.TileSize(double.NaN, 48));
    }

    [Fact]
    public void Thumbnails_fit_their_box_centred()
    {
        Assert.Equal((0, 15, 200, 70), TileLayout.Fit(1600, 560, 200, 100));
        Assert.Equal((50, 0, 100, 100), TileLayout.Fit(500, 500, 200, 100));
    }

    [Fact]
    public void Fallback_icons_are_never_blank_and_are_stable()
    {
        Assert.Equal("B", IconFallback.Glyph("brave browser"));
        Assert.Equal("?", IconFallback.Glyph(""));
        Assert.Equal("7", IconFallback.Glyph("  7-Zip"));
        Assert.Equal(IconFallback.Hue("x"), IconFallback.Hue("x"));
        Assert.InRange(IconFallback.Hue("some key"), 0, 359);
    }
}

public class StageModelTests
{
    [Fact]
    public void Activating_swaps_the_centre_with_the_strip()
    {
        var st = new StageModel(2);
        Assert.Null(st.Activate(1).ToPark);
        var c = st.Activate(2);
        Assert.Equal(1, c.ToPark);
        c = st.Activate(3);
        Assert.Equal(2, c.ToPark);
        Assert.Equal(new long[] { 2, 1 }, st.Side);

        c = st.Activate(1);
        Assert.Equal(3, c.ToPark);
        Assert.Equal(1, c.ToRestore);
        Assert.Equal(new long[] { 3, 2 }, st.Side);
        Assert.Null(st.Activate(1).ToPark);          // already the centre: nothing to do
    }

    [Fact]
    public void Closing_the_centre_brings_the_next_window_forward()
    {
        var st = new StageModel(3);
        st.Activate(1); st.Activate(2); st.Activate(3);
        Assert.Equal(2, st.Remove(3));
        Assert.Equal(2, st.Center);
        Assert.Null(st.Remove(99));
    }

    [Fact]
    public void The_strip_shows_only_what_fits()
    {
        var st = new StageModel(2);
        for (long i = 1; i <= 6; i++) st.Activate(i);
        Assert.Equal(2, st.Visible.Count);
        Assert.Equal(5, st.Side.Count);
    }
}

public class ParkJournalTests
{
    [Fact]
    public void Journal_round_trips_and_skips_garbage()
    {
        var text = ParkJournal.Format(new[]
        {
            new ParkedWindow(100, 1, 2, 3, 4, 1, "minimized", 77),
            new ParkedWindow(5, 0, 0, 0, 0, 3, "stage"),
        });
        var back = ParkJournal.Parse(text + "\nnot a line\n1|a|b");
        Assert.Equal(2, back.Count);
        Assert.Equal(77, back[0].ProcessId);
        Assert.Equal(3, back[1].ShowCmd);
    }

    [Fact]
    public void Dock_settings_are_clamped_and_the_taskbar_is_left_alone_by_default()
    {
        var s = new AppSettings { DockIconSize = 999, DockMagnification = double.NaN, DockPinned = new() { "x", "X", "  " } }.Normalized();
        Assert.Equal(72, s.DockIconSize);
        Assert.Equal(1.6, s.DockMagnification);
        Assert.Single(s.DockPinned);
        Assert.False(new AppSettings().HideWindowsTaskbar);
        Assert.Equal(DockMode.Own, new AppSettings().DockMode);
    }
}
