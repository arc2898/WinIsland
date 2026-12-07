using System.IO;
using System.Net.NetworkInformation;
using WinIsland.Core;
using WinIsland.Core.Input;
using WinIsland.Core.Models;

namespace WinIsland.Tests;

public class WheelStepperTests
{
    [Fact]
    public void One_notch_down_is_next_and_one_notch_up_is_previous()
    {
        var w = new WheelStepper(180);
        Assert.Equal(1, w.Feed(-120, 1000));
        Assert.Equal(-1, w.Feed(120, 2000));
    }

    [Fact]
    public void A_flick_made_of_many_events_gives_exactly_one_step()
    {
        var w = new WheelStepper(180);
        int steps = 0;
        for (int i = 0; i < 20; i++) steps += Math.Abs(w.Feed(-120, 1000 + i * 30));
        Assert.Equal(1, steps);
    }

    [Fact]
    public void Small_touchpad_deltas_accumulate_to_a_notch()
    {
        var w = new WheelStepper(180);
        Assert.Equal(0, w.Feed(-40, 1000));
        Assert.Equal(0, w.Feed(-40, 1020));
        Assert.Equal(1, w.Feed(-40, 1040));
    }

    [Fact]
    public void A_pause_starts_a_new_gesture()
    {
        var w = new WheelStepper(180);
        Assert.Equal(1, w.Feed(-120, 1000));
        Assert.Equal(0, w.Feed(-120, 1100));    // still the same gesture
        Assert.Equal(1, w.Feed(-120, 1400));    // 300 ms after the last event: new gesture
    }

    [Fact]
    public void Leftover_from_a_dead_gesture_is_dropped()
    {
        var w = new WheelStepper(180);
        Assert.Equal(0, w.Feed(-100, 1000));
        Assert.Equal(0, w.Feed(-100, 5000));    // a new gesture: the earlier 100 must not count towards this one
    }
}

public class HotkeyParserTests
{
    [Fact]
    public void Parses_modifiers_and_letter()
    {
        Assert.True(HotkeyParser.TryParse("Ctrl+Alt+I", out var g));
        Assert.Equal(HotkeyModifiers.Control | HotkeyModifiers.Alt, g.Modifiers);
        Assert.Equal('I', g.VirtualKey);
    }

    [Fact]
    public void Is_case_and_space_tolerant_and_knows_function_keys()
    {
        Assert.True(HotkeyParser.TryParse("  ctrl + SHIFT + f5 ", out var g));
        Assert.Equal(HotkeyModifiers.Control | HotkeyModifiers.Shift, g.Modifiers);
        Assert.Equal(0x74, g.VirtualKey);
    }

    [Fact]
    public void Knows_named_keys_and_the_windows_key()
    {
        Assert.True(HotkeyParser.TryParse("Win+Space", out var g));
        Assert.Equal(HotkeyModifiers.Win, g.Modifiers);
        Assert.Equal(0x20, g.VirtualKey);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("I")]               // no modifier would hijack typing
    [InlineData("Ctrl+")]
    [InlineData("Ctrl+Alt")]
    [InlineData("Ctrl+Nope")]
    [InlineData("Ctrl+A+B")]
    [InlineData("Ctrl+F25")]
    public void Rejects_invalid_text(string text) => Assert.False(HotkeyParser.TryParse(text, out _));
}

public class ColorParserTests
{
    [Fact]
    public void Parses_rgb_with_or_without_hash()
    {
        Assert.True(ColorParser.TryParseHex("#4CC2FF", out byte a, out byte r, out byte g, out byte b));
        Assert.Equal(255, a); Assert.Equal(0x4C, r); Assert.Equal(0xC2, g); Assert.Equal(0xFF, b);
        Assert.True(ColorParser.TryParseHex("4cc2ff", out _, out r, out _, out _));
        Assert.Equal(0x4C, r);
    }

    [Fact]
    public void Parses_argb()
    {
        Assert.True(ColorParser.TryParseHex("#804CC2FF", out byte a, out byte r, out _, out _));
        Assert.Equal(0x80, a);
        Assert.Equal(0x4C, r);
    }

    [Theory]
    [InlineData("")]
    [InlineData("#FFF")]
    [InlineData("#GGGGGG")]
    [InlineData("#1234567")]
    public void Rejects_everything_else(string text) => Assert.False(ColorParser.TryParseHex(text, out _, out _, out _, out _));

    [Fact]
    public void Rejects_null() => Assert.False(ColorParser.TryParseHex(null, out _, out _, out _, out _));
}

public class ResourceMathTests
{
    [Fact]
    public void Cpu_is_busy_time_over_total_time()
    {
        // 100 ticks of kernel (60 of them idle), 0 user: 40% busy
        Assert.Equal(40.0, ResourceMath.CpuPercent(0, 0, 0, 60, 100, 0), 6);
        // all user time, never idle: 100%
        Assert.Equal(100.0, ResourceMath.CpuPercent(0, 0, 0, 0, 0, 50), 6);
    }

    [Fact]
    public void Cpu_survives_no_elapsed_time_and_idle_larger_than_total()
    {
        Assert.Equal(0.0, ResourceMath.CpuPercent(5, 5, 5, 5, 5, 5), 6);
        Assert.Equal(0.0, ResourceMath.CpuPercent(0, 0, 0, 200, 100, 0), 6);
    }

    [Fact]
    public void Byte_rates_ignore_resets_and_zero_time()
    {
        Assert.Equal(1000.0, ResourceMath.BytesPerSecond(1000, 3000, 2.0), 6);
        Assert.Equal(0.0, ResourceMath.BytesPerSecond(5000, 100, 1.0), 6);
        Assert.Equal(0.0, ResourceMath.BytesPerSecond(0, 100, 0.0), 6);
    }

    [Fact]
    public void Gpu_sums_processes_per_engine_and_takes_the_busiest_engine()
    {
        var instances = new Dictionary<string, double>
        {
            ["pid_10_luid_0x00000000_0x0000A1B2_phys_0_eng_0_engtype_3D"] = 30,
            ["pid_20_luid_0x00000000_0x0000A1B2_phys_0_eng_0_engtype_3D"] = 25,
            ["pid_10_luid_0x00000000_0x0000A1B2_phys_0_eng_1_engtype_Copy"] = 10,
        };
        Assert.Equal(55.0, ResourceMath.GpuPercent(instances)!.Value, 6);
    }

    [Fact]
    public void Gpu_clamps_ignores_junk_and_reports_unavailable()
    {
        Assert.Equal(100.0, ResourceMath.GpuPercent(new[]
        {
            new KeyValuePair<string, double>("pid_1_luid_a_phys_0_eng_0_engtype_3D", 80),
            new KeyValuePair<string, double>("pid_2_luid_a_phys_0_eng_0_engtype_3D", 80),
        })!.Value, 6);

        Assert.Null(ResourceMath.GpuPercent(Array.Empty<KeyValuePair<string, double>>()));
        Assert.Null(ResourceMath.GpuPercent(new[] { new KeyValuePair<string, double>("not an engine", 50) }));
        Assert.Null(ResourceMath.GpuPercent(new[] { new KeyValuePair<string, double>("pid_1_luid_a_eng_0", double.NaN) }));
    }

    [Fact]
    public void Only_real_up_adapters_are_counted()
    {
        Assert.True(ResourceMath.IsCountedInterface(NetworkInterfaceType.Ethernet, OperationalStatus.Up, "Intel(R) Ethernet Connection"));
        Assert.True(ResourceMath.IsCountedInterface(NetworkInterfaceType.Wireless80211, OperationalStatus.Up, "Wi-Fi 6 AX201"));
        Assert.False(ResourceMath.IsCountedInterface(NetworkInterfaceType.Ethernet, OperationalStatus.Down, "Intel(R) Ethernet Connection"));
        Assert.False(ResourceMath.IsCountedInterface(NetworkInterfaceType.Loopback, OperationalStatus.Up, "Loopback"));
        Assert.False(ResourceMath.IsCountedInterface(NetworkInterfaceType.Tunnel, OperationalStatus.Up, "Teredo"));
        Assert.False(ResourceMath.IsCountedInterface(NetworkInterfaceType.Ethernet, OperationalStatus.Up, "Hyper-V Virtual Ethernet Adapter"));
        Assert.False(ResourceMath.IsCountedInterface(NetworkInterfaceType.Ethernet, OperationalStatus.Up, "VMware Network Adapter VMnet8"));
    }

    [Theory]
    [InlineData(0.0, "0 B")]
    [InlineData(1023.0, "1023 B")]
    [InlineData(1536.0, "1.5 KB")]
    [InlineData(10485760.0, "10 MB")]
    [InlineData(262144000.0, "250 MB")]
    public void Formats_byte_sizes(double bytes, string expected) => Assert.Equal(expected, ResourceMath.FormatBytes(bytes));

    [Fact]
    public void Formats_rates_memory_and_clock_times()
    {
        Assert.Equal("2 KB/s", ResourceMath.FormatRate(2048));
        Assert.Equal("8.4/16 GB", ResourceMath.FormatMemory((ulong)(8.4 * 1024 * 1024 * 1024), 16UL * 1024 * 1024 * 1024));
        Assert.Equal("3:07", ResourceMath.FormatClock(TimeSpan.FromSeconds(187)));
        Assert.Equal("1:02:09", ResourceMath.FormatClock(TimeSpan.FromSeconds(3729)));
        Assert.Equal("0:00", ResourceMath.FormatClock(TimeSpan.FromSeconds(-5)));
    }

    [Fact]
    public void Sparkline_maps_values_into_the_box_newest_on_the_right()
    {
        var points = ResourceMath.SparklinePoints(new double[] { 0, 50, 100 }, 3, 100, 100, 10);
        Assert.Equal(3, points.Count);
        Assert.Equal(0.0, points[0].X, 6); Assert.Equal(10.0, points[0].Y, 6);
        Assert.Equal(50.0, points[1].X, 6); Assert.Equal(5.0, points[1].Y, 6);
        Assert.Equal(100.0, points[2].X, 6); Assert.Equal(0.0, points[2].Y, 6);
    }

    [Fact]
    public void Sparkline_right_aligns_a_short_history_and_can_autoscale()
    {
        var points = ResourceMath.SparklinePoints(new double[] { 10, 20 }, 5, 0, 100, 10);
        Assert.Equal(75.0, points[0].X, 6);                 // step is 25, so the first of two sits one step in
        Assert.Equal(100.0, points[1].X, 6);
        Assert.Equal(0.0, points[1].Y, 6);                  // autoscale: the largest value touches the top
        Assert.Empty(ResourceMath.SparklinePoints(Array.Empty<double>(), 5, 100, 100, 10));
    }
}

public class RollingWindowTests
{
    [Fact]
    public void Keeps_the_newest_values_in_order()
    {
        var w = new RollingWindow(3);
        for (int i = 1; i <= 5; i++) w.Add(i);
        Assert.Equal(new double[] { 3, 4, 5 }, w.Snapshot());
        Assert.Equal(3, w.Count);
    }

    [Fact]
    public void Grows_until_full_and_clears()
    {
        var w = new RollingWindow(4);
        w.Add(1); w.Add(2);
        Assert.Equal(new double[] { 1, 2 }, w.Snapshot());
        w.Clear();
        Assert.Empty(w.Snapshot());
        Assert.Throws<ArgumentOutOfRangeException>(() => new RollingWindow(0));
    }
}

public class IslandGeometryTests
{
    private static readonly ScreenRect Work = new(0, 0, 1920, 1040);

    [Fact]
    public void Anchors_each_position()
    {
        Assert.Equal(new ScreenRect(780, 8, 1140, 158), IslandGeometry.Anchor(IslandPosition.TopCenter, Work, 360, 150, 8));
        Assert.Equal(new ScreenRect(8, 8, 368, 158), IslandGeometry.Anchor(IslandPosition.TopLeft, Work, 360, 150, 8));
        Assert.Equal(new ScreenRect(1552, 8, 1912, 158), IslandGeometry.Anchor(IslandPosition.TopRight, Work, 360, 150, 8));
        Assert.Equal(new ScreenRect(8, 445, 368, 595), IslandGeometry.Anchor(IslandPosition.LeftEdge, Work, 360, 150, 8));
    }

    [Fact]
    public void Activation_strip_sits_on_the_physical_edge()
    {
        var bounds = new ScreenRect(0, 0, 1920, 1080);
        Assert.Equal(new ScreenRect(760, 0, 1160, 4), IslandGeometry.ActivationRegion(IslandPosition.TopCenter, bounds, 4, 400));
        Assert.Equal(new ScreenRect(1916, 340, 1920, 740), IslandGeometry.ActivationRegion(IslandPosition.RightEdge, bounds, 4, 400));
    }

    [Fact]
    public void Rects_contain_exclusive_of_right_and_bottom()
    {
        var r = new ScreenRect(0, 0, 10, 10);
        Assert.True(r.Contains(0, 0));
        Assert.True(r.Contains(9, 9));
        Assert.False(r.Contains(10, 5));
        Assert.True(r.Inflate(2).Contains(11, 5));
    }
}

public class AppSettingsTests
{
    [Fact]
    public void Normalized_clamps_hand_edited_values()
    {
        var s = new AppSettings
        {
            RotationSeconds = 0, Opacity = 5, CornerRadius = 1, Scale = 10,
            ActivationZonePx = 0, ActivationDwellMs = -5, CollapsedLingerMs = 999999
        }.Normalized();

        Assert.Equal(1, s.RotationSeconds);
        Assert.Equal(1.0, s.Opacity, 6);
        Assert.Equal(4.0, s.CornerRadius, 6);
        Assert.Equal(2.0, s.Scale, 6);
        Assert.Equal(1, s.ActivationZonePx);
        Assert.Equal(0, s.ActivationDwellMs);
        Assert.Equal(30000, s.CollapsedLingerMs);
    }

    [Fact]
    public void Normalized_repairs_nan_and_module_lists()
    {
        var s = (new AppSettings { Opacity = double.NaN, EnabledModuleIds = new List<string> { "clock", "CLOCK", " ", "todo" } }).Normalized();
        Assert.Equal(0.85, s.Opacity, 6);
        Assert.Equal(new[] { "clock", "todo" }, s.EnabledModuleIds);

        var nullList = (new AppSettings { EnabledModuleIds = null! }).Normalized();
        Assert.Empty(nullList.EnabledModuleIds);
    }

    [Fact]
    public void Defaults_match_the_documented_ones()
    {
        var s = new AppSettings();
        Assert.Equal(new[] { "clock", "resources", "music", "todo" }, s.EnabledModuleIds);
        Assert.Equal(10, s.RotationSeconds);
        Assert.True(s.AutoRotate);
        Assert.Equal("Ctrl+Alt+I", s.GlobalHotkey);
    }
}

public class MediaTests
{
    private static MediaInfo Info(bool playing, TimeSpan position, TimeSpan duration, DateTimeOffset stamp) =>
        new("Title", "Artist", "Album", playing, position, duration, stamp, true, true, true, null, "Spotify");

    [Fact]
    public void Position_moves_while_playing_and_not_while_paused()
    {
        var t0 = new DateTimeOffset(2026, 9, 30, 12, 0, 0, TimeSpan.Zero);
        Assert.Equal(TimeSpan.FromSeconds(15), Info(true, TimeSpan.FromSeconds(10), TimeSpan.FromMinutes(3), t0).PositionAt(t0.AddSeconds(5)));
        Assert.Equal(TimeSpan.FromSeconds(10), Info(false, TimeSpan.FromSeconds(10), TimeSpan.FromMinutes(3), t0).PositionAt(t0.AddSeconds(5)));
    }

    [Fact]
    public void Position_is_clamped_to_the_track()
    {
        var t0 = new DateTimeOffset(2026, 9, 30, 12, 0, 0, TimeSpan.Zero);
        Assert.Equal(TimeSpan.FromSeconds(60), Info(true, TimeSpan.FromSeconds(55), TimeSpan.FromSeconds(60), t0).PositionAt(t0.AddSeconds(30)));
        Assert.Equal(TimeSpan.Zero, Info(true, TimeSpan.Zero, TimeSpan.FromSeconds(60), t0).PositionAt(t0.AddSeconds(-30)));
        Assert.Equal(TimeSpan.FromSeconds(10), Info(true, TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(60), default).PositionAt(t0));
    }

    [Theory]
    [InlineData("Spotify.exe", "Spotify")]
    [InlineData("chrome.exe", "chrome")]
    [InlineData("Microsoft.ZuneMusic_8wekyb3d8bbwe!Microsoft.ZuneMusic", "Microsoft.ZuneMusic")]
    public void Friendly_source_names(string raw, string expected) => Assert.Equal(expected, MediaSource.Friendly(raw));

    [Fact]
    public void Friendly_source_handles_nothing()
    {
        Assert.Null(MediaSource.Friendly(null));
        Assert.Null(MediaSource.Friendly("  "));
    }

    [Fact]
    public void Content_means_a_title_or_an_artist()
    {
        Assert.True(Info(true, TimeSpan.Zero, TimeSpan.Zero, default).HasContent);
        Assert.False(new MediaInfo("", " ", "", true, TimeSpan.Zero, TimeSpan.Zero, default, false, false, false, null, null).HasContent);
    }
}

public class TodoTextTests
{
    [Fact]
    public void Clean_trims_and_flattens_line_breaks()
    {
        Assert.Equal("a  b", TodoText.Clean("  a\r\nb  "));
        Assert.Equal("", TodoText.Clean(null));
        Assert.Equal("", TodoText.Clean("   "));
    }

    [Fact]
    public void Clean_caps_the_length()
    {
        var cleaned = TodoText.Clean(new string('x', 500) + " tail");
        Assert.Equal(TodoText.MaxLength, cleaned.Length);
    }
}

public class IconImagePickerTests
{
    // 16, 32 and 48 px entries whose payloads are one distinct byte each (16 -> 0x16 ...)
    private static byte[] Ico(params int[] widths)
    {
        var data = new List<byte> { 0, 0, 1, 0, (byte)widths.Length, 0 };
        int offset = 6 + widths.Length * 16;
        foreach (var w in widths)
        {
            data.AddRange(new byte[] { (byte)(w >= 256 ? 0 : w), (byte)(w >= 256 ? 0 : w), 0, 0, 1, 0, 32, 0 });
            data.AddRange(BitConverter.GetBytes(4));
            data.AddRange(BitConverter.GetBytes(offset));
            offset += 4;
        }
        foreach (var w in widths) data.AddRange(new byte[] { (byte)(w & 0xFF), (byte)(w & 0xFF), (byte)(w & 0xFF), (byte)(w & 0xFF) });
        return data.ToArray();
    }

    [Fact]
    public void Picks_the_smallest_image_that_is_big_enough()
    {
        var ico = Ico(16, 32, 48);
        Assert.True(IconImagePicker.TryPick(ico, 20, out var image, out int size));
        Assert.Equal(32, size);
        Assert.Equal(0x20, image[0]);
        Assert.True(IconImagePicker.TryPick(ico, 16, out _, out size));
        Assert.Equal(16, size);
    }

    [Fact]
    public void Falls_back_to_the_largest_when_all_are_too_small()
    {
        Assert.True(IconImagePicker.TryPick(Ico(16, 32, 48), 64, out _, out int size));
        Assert.Equal(48, size);
    }

    [Fact]
    public void Treats_width_zero_as_256_and_rejects_garbage()
    {
        Assert.True(IconImagePicker.TryPick(Ico(16, 256), 200, out _, out int size));
        Assert.Equal(256, size);
        Assert.False(IconImagePicker.TryPick(new byte[] { 1, 2, 3 }, 16, out _, out _));
        Assert.False(IconImagePicker.TryPick(new byte[] { 0, 0, 2, 0, 1, 0 }, 16, out _, out _));   // a cursor, not an icon
    }
}

public class ShippedIconTests
{
    [Fact]
    public void The_app_icon_has_every_size_the_tray_may_ask_for_in_the_layout_Windows_expects()
    {
        var ico = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Assets", "WinIsland.ico"));

        foreach (int wanted in new[] { 16, 20, 24, 32, 48, 64 })
        {
            Assert.True(IconImagePicker.TryPick(ico, wanted, out var image, out int size));
            Assert.Equal(wanted, size);
            Assert.Equal(40, BitConverter.ToInt32(image, 0));           // BITMAPINFOHEADER
            Assert.Equal(wanted, BitConverter.ToInt32(image, 4));       // width
            Assert.Equal(wanted * 2, BitConverter.ToInt32(image, 8));   // height of the colour bitmap plus the AND mask
            Assert.Equal(32, BitConverter.ToInt16(image, 14));          // 32 bits per pixel, with alpha
        }

        Assert.True(IconImagePicker.TryPick(ico, 200, out var large, out int largeSize));
        Assert.Equal(256, largeSize);
        Assert.Equal(0x89, large[0]);                                   // PNG signature
    }
}
