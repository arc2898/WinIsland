using System.Globalization;
using System.IO;
using Microsoft.Extensions.Logging.Abstractions;
using WinIsland.Core;
using WinIsland.Core.Interfaces;
using WinIsland.Core.Models;
using WinIsland.Services.Monitoring;
using WinIsland.Services.Settings;
using WinIsland.Services.Shell;
using WinIsland.Tests.Support;

namespace WinIsland.Tests;

public class TopBarSettingsTests
{
    [Fact]
    public void Defaults_are_the_documented_ones()
    {
        var s = new AppSettings();
        Assert.True(s.TopBarEnabled);
        Assert.Equal(40, s.TopBarHeight);
        Assert.Equal(0.6, s.TopBarOpacity, 6);
        Assert.True(s.TopBarReserveSpace);
        Assert.True(s.TopBarShowClock);
        Assert.True(s.TopBarShowMusic);
        Assert.True(s.TopBarShowStats);
    }

    [Theory]
    [InlineData(-5, 28)]
    [InlineData(10, 28)]
    [InlineData(28, 28)]
    [InlineData(40, 40)]
    [InlineData(56, 56)]
    [InlineData(100, 56)]
    public void Normalized_keeps_the_bar_height_in_its_range(int given, int expected)
    {
        Assert.Equal(expected, new AppSettings { TopBarHeight = given }.Normalized().TopBarHeight);
    }

    [Theory]
    [InlineData(0.0, 0.2)]
    [InlineData(0.1, 0.2)]
    [InlineData(0.5, 0.5)]
    [InlineData(1.0, 1.0)]
    [InlineData(7.0, 1.0)]
    [InlineData(double.NaN, 0.6)]
    public void Normalized_keeps_the_bar_opacity_in_its_range(double given, double expected)
    {
        Assert.Equal(expected, new AppSettings { TopBarOpacity = given }.Normalized().TopBarOpacity, 6);
    }

    [Fact]
    public void The_new_settings_do_not_touch_the_old_ones()
    {
        var s = new AppSettings { TopBarHeight = 10, TopBarOpacity = 9 }.Normalized();
        Assert.Equal(new AppSettings().Opacity, s.Opacity, 6);
        Assert.Equal(new AppSettings().Scale, s.Scale, 6);
        Assert.Equal(IslandPosition.TopCenter, s.Position);
    }
}

public class TopBarSettingsFileTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "winisland-tests-" + Guid.NewGuid().ToString("N"));
    private string FilePath => Path.Combine(_dir, "settings.json");

    private JsonSettingsService Create() => new(FilePath, NullLogger<JsonSettingsService>.Instance);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    [Fact]
    public async Task A_settings_file_from_before_the_top_bar_loads_with_the_bar_on_and_everything_else_kept()
    {
        Directory.CreateDirectory(_dir);
        await File.WriteAllTextAsync(FilePath, "{ \"Opacity\": 0.5, \"Position\": \"TopLeft\", \"Scale\": 1.25 }");

        var service = Create();
        await service.LoadAsync();

        Assert.True(service.Current.TopBarEnabled);
        Assert.Equal(40, service.Current.TopBarHeight);
        Assert.Equal(0.6, service.Current.TopBarOpacity, 6);
        Assert.Equal(0.5, service.Current.Opacity, 6);
        Assert.Equal(IslandPosition.TopLeft, service.Current.Position);
        Assert.Equal(1.25, service.Current.Scale, 6);
    }

    [Fact]
    public async Task Hand_edited_bar_values_are_read_and_clamped()
    {
        Directory.CreateDirectory(_dir);
        await File.WriteAllTextAsync(FilePath,
            "{ \"TopBarEnabled\": false, \"TopBarHeight\": 500, \"TopBarOpacity\": 0, \"TopBarShowStats\": false }");

        var service = Create();
        await service.LoadAsync();

        Assert.False(service.Current.TopBarEnabled);
        Assert.Equal(56, service.Current.TopBarHeight);
        Assert.Equal(0.2, service.Current.TopBarOpacity, 6);
        Assert.False(service.Current.TopBarShowStats);
        Assert.True(service.Current.TopBarShowClock);
    }

    [Fact]
    public async Task Bar_settings_survive_a_save_and_a_reload()
    {
        var service = Create();
        await service.LoadAsync();
        await service.UpdateAsync(s => s with
        {
            TopBarEnabled = false, TopBarHeight = 34, TopBarOpacity = 0.4,
            TopBarReserveSpace = false, TopBarShowClock = false, TopBarShowMusic = false, TopBarShowStats = false,
        });
        await service.FlushAsync();

        var reloaded = Create();
        await reloaded.LoadAsync();
        var s = reloaded.Current;
        Assert.False(s.TopBarEnabled);
        Assert.Equal(34, s.TopBarHeight);
        Assert.Equal(0.4, s.TopBarOpacity, 6);
        Assert.False(s.TopBarReserveSpace);
        Assert.False(s.TopBarShowClock);
        Assert.False(s.TopBarShowMusic);
        Assert.False(s.TopBarShowStats);
    }
}

public class TopBarGeometryTests
{
    private static readonly ScreenRect Main = new(0, 0, 1920, 1080);
    private static readonly ScreenRect Second = new(1920, 0, 4480, 1440);

    [Theory]
    [InlineData(40, 96u, 40)]
    [InlineData(40, 120u, 50)]
    [InlineData(40, 144u, 60)]
    [InlineData(40, 192u, 80)]
    [InlineData(28, 120u, 35)]
    [InlineData(41, 120u, 51)]      // 51.25
    [InlineData(43, 120u, 54)]      // 53.75
    [InlineData(40, 0u, 40)]        // an unknown DPI counts as 96
    [InlineData(0, 96u, 1)]         // never thinner than a pixel
    public void The_bar_is_as_thick_as_its_height_at_the_monitors_dpi(int dip, uint dpi, int expected)
    {
        Assert.Equal(expected, TopBarGeometry.BarHeightPx(dip, dpi));
    }

    [Theory]
    [InlineData(96u, 4)]
    [InlineData(120u, 5)]
    [InlineData(144u, 6)]
    [InlineData(192u, 8)]
    [InlineData(0u, 4)]
    public void The_gap_around_the_pill_scales_with_the_dpi(uint dpi, int expected)
    {
        Assert.Equal(expected, TopBarGeometry.GapPx(dpi));
    }

    [Fact]
    public void The_proposed_bar_spans_the_monitor_along_its_top_edge()
    {
        Assert.Equal(new ScreenRect(0, 0, 1920, 40), TopBarGeometry.ProposeBar(Main, 40));
        Assert.Equal(new ScreenRect(1920, 0, 4480, 50), TopBarGeometry.ProposeBar(Second, 50));
    }

    [Fact]
    public void A_monitor_left_of_and_above_the_primary_one_works_too()
    {
        var left = new ScreenRect(-1920, -200, 0, 880);
        Assert.Equal(new ScreenRect(-1920, -200, 0, -160), TopBarGeometry.ProposeBar(left, 40));
    }

    [Fact]
    public void The_approved_bar_keeps_its_thickness_whatever_windows_returns()
    {
        // Windows may shrink the queried rectangle when another toolbar already uses the top edge
        Assert.Equal(new ScreenRect(0, 0, 1920, 40), TopBarGeometry.ApproveTop(new ScreenRect(0, 0, 1920, 1080), 40));
        Assert.Equal(new ScreenRect(0, 34, 1920, 74), TopBarGeometry.ApproveTop(new ScreenRect(0, 34, 1920, 1080), 40));
        Assert.Equal(new ScreenRect(0, 0, 1920, 40), TopBarGeometry.ApproveTop(new ScreenRect(0, 0, 1920, 12), 40));
    }

    [Fact]
    public void The_island_window_is_centred_on_the_bar_just_below_its_top_edge()
    {
        Assert.Equal(new ScreenRect(780, 4, 1140, 176),
            TopBarGeometry.IslandWindowRect(new ScreenRect(0, 0, 1920, 40), 360, 172, 4));
        Assert.Equal(new ScreenRect(2975, 5, 3425, 220),
            TopBarGeometry.IslandWindowRect(new ScreenRect(1920, 0, 4480, 50), 450, 215, 5));
        Assert.Equal(new ScreenRect(780, 38, 1140, 210),
            TopBarGeometry.IslandWindowRect(new ScreenRect(0, 34, 1920, 74), 360, 172, 4));
    }

    [Fact]
    public void An_island_window_wider_than_the_bar_still_has_its_middle_on_the_bars_middle()
    {
        var r = TopBarGeometry.IslandWindowRect(new ScreenRect(0, 0, 300, 40), 360, 172, 4);
        Assert.Equal(-30, r.Left);
        Assert.Equal(330, r.Right);
    }

    [Theory]
    [InlineData(132.0, 1.0, 160.0)]
    [InlineData(132.0, 1.5, 226.0)]
    [InlineData(132.0, 0.5, 94.0)]
    [InlineData(132.0, 0.0, 160.0)]     // a broken scale counts as 1
    [InlineData(132.0, -2.0, 160.0)]
    public void The_bar_keeps_room_for_the_pill_and_some_air_on_both_sides(double pill, double scale, double expected)
    {
        Assert.Equal(expected, TopBarGeometry.CenterReserveDip(pill, scale), 6);
    }

    [Fact]
    public void Everything_is_shown_when_it_fits()
    {
        var shown = TopBarGeometry.Fit(270, 10, new[] { 100.0, 80, 60 }, new[] { 0, 1, 2 });
        Assert.Equal(new[] { true, true, true }, shown);
    }

    [Fact]
    public void The_least_important_item_goes_first()
    {
        var shown = TopBarGeometry.Fit(200, 10, new[] { 100.0, 80, 60 }, new[] { 0, 1, 2 });
        Assert.Equal(new[] { true, true, false }, shown);
    }

    [Fact]
    public void Priority_decides_not_the_position()
    {
        // item 0 is leftmost but least important
        var shown = TopBarGeometry.Fit(160, 10, new[] { 100.0, 80, 60 }, new[] { 2, 0, 1 });
        Assert.Equal(new[] { false, true, true }, shown);
    }

    [Fact]
    public void Items_of_equal_priority_keep_their_left_to_right_order()
    {
        var shown = TopBarGeometry.Fit(150, 10, new[] { 100.0, 80, 60 }, new[] { 0, 0, 0 });
        Assert.Equal(new[] { true, false, false }, shown);
    }

    [Fact]
    public void The_shown_items_are_always_a_prefix_of_the_priority_order_never_a_gap_toothed_pick()
    {
        // 20 would still fit after the 100, but not behind the 150 that did not
        var shown = TopBarGeometry.Fit(130, 0, new[] { 100.0, 150, 20 }, new[] { 0, 1, 2 });
        Assert.Equal(new[] { true, false, false }, shown);
    }

    [Fact]
    public void Items_without_width_take_neither_space_nor_spacing_and_are_never_marked_shown()
    {
        var shown = TopBarGeometry.Fit(160, 10, new[] { 0.0, 100, 0, 50 }, new[] { 0, 0, 0, 0 });
        Assert.Equal(new[] { false, true, false, true }, shown);
    }

    [Fact]
    public void An_item_that_exactly_fits_is_shown()
    {
        Assert.Equal(new[] { true }, TopBarGeometry.Fit(100, 10, new[] { 100.0 }, new[] { 0 }));
        Assert.Equal(new[] { true, true }, TopBarGeometry.Fit(210, 10, new[] { 100.0, 100 }, new[] { 0, 1 }));
        Assert.Equal(new[] { true, false }, TopBarGeometry.Fit(209.5, 10, new[] { 100.0, 100 }, new[] { 0, 1 }));
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(0.0)]
    [InlineData(-50.0)]
    public void Nothing_is_shown_without_room(double available)
    {
        var shown = TopBarGeometry.Fit(available, 10, new[] { 100.0, 80 }, new[] { 0, 1 });
        Assert.Equal(new[] { false, false }, shown);
    }

    [Fact]
    public void An_empty_row_is_fine()
    {
        Assert.Empty(TopBarGeometry.Fit(500, 10, Array.Empty<double>(), Array.Empty<int>()));
        Assert.Equal(0, TopBarGeometry.RowWidth(10, Array.Empty<double>(), Array.Empty<bool>()), 6);
    }

    [Fact]
    public void The_row_width_counts_only_shown_items_and_spaces_between_them()
    {
        var widths = new[] { 100.0, 50, 30 };
        Assert.Equal(140, TopBarGeometry.RowWidth(10, widths, new[] { true, false, true }), 6);
        Assert.Equal(200, TopBarGeometry.RowWidth(10, widths, new[] { true, true, true }), 6);   // 100 + 10 + 50 + 10 + 30
        Assert.Equal(50, TopBarGeometry.RowWidth(10, widths, new[] { false, true, false }), 6);
        Assert.Equal(0, TopBarGeometry.RowWidth(10, widths, new[] { false, false, false }), 6);
    }

    [Fact]
    public void What_fit_admits_never_takes_more_room_than_it_was_given()
    {
        var widths = new[] { 120.0, 64, 0, 200, 33.5, 90 };
        var priorities = new[] { 1, 0, 0, 3, 2, 1 };
        for (double room = 0; room <= 700; room += 7.3)
        {
            var shown = TopBarGeometry.Fit(room, 12, widths, priorities);
            Assert.True(TopBarGeometry.RowWidth(12, widths, shown) <= room + 0.01, "room " + room);
        }
    }
}

public class IslandLayoutTests
{
    [Fact]
    public void The_classic_layout_is_the_one_the_island_always_had()
    {
        var l = IslandLayout.Classic;
        Assert.Equal(132, l.CollapsedWidth);
        Assert.Equal(36, l.CollapsedHeight);
        Assert.Equal(360, l.ExpandedWidth);
        Assert.Equal(IslandMetrics.ExpandedHeight, l.ExpandedHeight);
        Assert.Equal(13, l.CollapsedFontSize);
    }

    [Theory]
    [InlineData(40, 1.0, 32.0, 13.0)]
    [InlineData(28, 1.0, 20.0, 11.0)]
    [InlineData(56, 1.0, 48.0, 13.0)]
    [InlineData(20, 1.0, 18.0, 11.0)]       // even a too-small bar leaves the pill readable
    public void On_a_bar_the_pill_is_as_tall_as_the_bar_leaves_room_for(int bar, double scale, double pill, double font)
    {
        var l = IslandLayout.ForBar(bar, scale);
        Assert.Equal(pill, l.CollapsedHeight, 6);
        Assert.Equal(font, l.CollapsedFontSize, 6);
        Assert.Equal(132, l.CollapsedWidth);
        Assert.Equal(360, l.ExpandedWidth);
        Assert.Equal(IslandMetrics.ExpandedHeight, l.ExpandedHeight);
    }

    [Theory]
    [InlineData(1.0)]
    [InlineData(1.25)]
    [InlineData(1.5)]
    [InlineData(2.0)]
    [InlineData(0.5)]
    public void The_pill_looks_the_same_height_on_screen_at_every_widget_scale(double scale)
    {
        // the whole island window is scaled, so layout height times scale is what the screen shows
        var l = IslandLayout.ForBar(40, scale);
        Assert.Equal(32.0, l.CollapsedHeight * scale, 6);
        Assert.Equal(13.0, l.CollapsedFontSize * scale, 6);
    }

    [Fact]
    public void A_broken_scale_counts_as_one()
    {
        Assert.Equal(IslandLayout.ForBar(40, 1.0), IslandLayout.ForBar(40, 0));
        Assert.Equal(IslandLayout.ForBar(40, 1.0), IslandLayout.ForBar(40, -1));
    }

    [Fact]
    public void For_picks_by_whether_a_bar_carries_the_island()
    {
        var s = new AppSettings { TopBarHeight = 36, Scale = 1.5 };
        Assert.Equal(IslandLayout.Classic, IslandLayout.For(s, attachedToBar: false));
        Assert.Equal(IslandLayout.ForBar(36, 1.5), IslandLayout.For(s, attachedToBar: true));
    }
}

public class TopBarFormatTests
{
    [Theory]
    [InlineData(0.0, "0%")]
    [InlineData(12.4, "12%")]
    [InlineData(12.6, "13%")]
    [InlineData(99.6, "100%")]
    [InlineData(100.0, "100%")]
    [InlineData(150.0, "100%")]
    [InlineData(-5.0, "0%")]
    [InlineData(double.NaN, "0%")]
    public void Percentages_are_whole_numbers_between_0_and_100(double value, string expected)
    {
        Assert.Equal(expected, TopBarFormat.Percent(value));
    }

    [Fact]
    public void Cpu_and_memory_say_what_they_are()
    {
        Assert.Equal("CPU 12%", TopBarFormat.Cpu(12.4));
        Assert.Equal("RAM 53%", TopBarFormat.Ram(53.2));
    }

    [Fact]
    public void Without_a_reading_the_bar_shows_dashes_not_a_made_up_zero()
    {
        Assert.Equal("CPU --", TopBarFormat.Cpu((double?)null));
        Assert.Equal("RAM --", TopBarFormat.Ram((double?)null));
        Assert.Equal("CPU 12%", TopBarFormat.Cpu((double?)12.4));
        Assert.Equal("RAM 0%", TopBarFormat.Ram((double?)0.0));
        Assert.Equal("\u2193 --   \u2191 --", TopBarFormat.NetworkUnknown);
    }

    [Fact]
    public void The_memory_tooltip_gives_used_of_total()
    {
        ulong gib = 1024UL * 1024 * 1024;
        Assert.Equal("8.4/16 GB in use", TopBarFormat.RamDetail((ulong)(8.4 * gib), 16 * gib));
    }

    [Fact]
    public void The_network_reading_has_both_directions_with_arrows()
    {
        Assert.Equal("↓ 1.2 MB/s   ↑ 85 KB/s", TopBarFormat.Network(1.2 * 1024 * 1024, 85 * 1024));
        Assert.Equal("↓ 0 B/s   ↑ 0 B/s", TopBarFormat.Network(0, 0));
    }

    [Fact]
    public void The_short_date_is_weekday_month_and_day()
    {
        var now = new DateTimeOffset(2026, 10, 22, 12, 30, 0, TimeSpan.Zero);
        Assert.Equal("Thu, Oct 22", TopBarFormat.ShortDate(now, CultureInfo.InvariantCulture));
        Assert.Equal("Thu, Oct 22", TopBarFormat.ShortDate(now, new CultureInfo("en-US")));
    }

    private static MediaInfo Media(string title, string artist, string album = "", string? app = null) =>
        new(title, artist, album, true, TimeSpan.Zero, TimeSpan.Zero, default, true, true, true, null, app);

    [Fact]
    public void The_title_line_is_the_title_else_the_artist_else_a_placeholder()
    {
        Assert.Equal("Song", TopBarFormat.MusicTitle(Media("Song", "Band")));
        Assert.Equal("Band", TopBarFormat.MusicTitle(Media("", "Band")));
        Assert.Equal("Band", TopBarFormat.MusicTitle(Media("  ", "Band")));
        Assert.Equal("Unknown title", TopBarFormat.MusicTitle(Media("", "")));
    }

    [Fact]
    public void The_second_line_is_the_artist_else_the_app_else_the_album()
    {
        Assert.Equal("Band", TopBarFormat.MusicSubtitle(Media("Song", "Band", "LP", "Spotify")));
        Assert.Equal("Spotify", TopBarFormat.MusicSubtitle(Media("Song", "", "LP", "Spotify")));
        Assert.Equal("LP", TopBarFormat.MusicSubtitle(Media("Song", "", "LP")));
        Assert.Equal("", TopBarFormat.MusicSubtitle(Media("Song", "")));
    }

    [Fact]
    public void When_the_artist_is_already_the_title_the_second_line_names_the_app()
    {
        Assert.Equal("Spotify", TopBarFormat.MusicSubtitle(Media("", "Band", "", "Spotify")));
        Assert.Equal("", TopBarFormat.MusicSubtitle(Media("", "Band")));
    }
}

public class IconPixelMathTests
{
    [Fact]
    public void Premultiplied_data_has_no_colour_above_its_alpha()
    {
        Assert.True(IconPixelMath.LooksPremultiplied(new byte[] { 0, 0, 0, 0 }));
        Assert.True(IconPixelMath.LooksPremultiplied(new byte[] { 10, 20, 30, 255 }));
        Assert.True(IconPixelMath.LooksPremultiplied(new byte[] { 64, 32, 16, 128 }));
        Assert.False(IconPixelMath.LooksPremultiplied(new byte[] { 255, 0, 0, 128 }));
        Assert.False(IconPixelMath.LooksPremultiplied(new byte[] { 0, 0, 1, 0 }));      // colour on a transparent pixel
        Assert.True(IconPixelMath.LooksPremultiplied(ReadOnlySpan<byte>.Empty));
    }

    [Fact]
    public void Premultiplying_scales_colour_by_alpha_and_leaves_alpha_alone()
    {
        var result = IconPixelMath.Premultiply(new byte[]
        {
            255, 255, 255, 128,
            200, 100, 50, 0,
            9, 8, 7, 255,
        });
        Assert.Equal(new byte[] { 128, 128, 128, 128, 0, 0, 0, 0, 9, 8, 7, 255 }, result);
    }

    [Fact]
    public void A_bitmap_with_colour_but_no_alpha_anywhere_becomes_opaque_not_invisible()
    {
        var result = IconPixelMath.ToPremultiplied(new byte[] { 10, 20, 30, 0, 40, 50, 60, 0 });
        Assert.Equal(new byte[] { 10, 20, 30, 255, 40, 50, 60, 255 }, result);
    }

    [Fact]
    public void Data_that_is_already_premultiplied_is_kept()
    {
        var input = new byte[] { 10, 20, 30, 200, 0, 0, 0, 0, 100, 100, 100, 255 };
        Assert.Equal(input, IconPixelMath.ToPremultiplied(input));
    }

    [Fact]
    public void Straight_alpha_is_premultiplied()
    {
        var result = IconPixelMath.ToPremultiplied(new byte[] { 255, 128, 0, 128 });
        Assert.Equal(new byte[] { 128, 64, 0, 128 }, result);
    }

    [Fact]
    public void A_transparent_pixel_that_kept_its_colour_is_cleaned_when_the_rest_has_alpha()
    {
        var result = IconPixelMath.ToPremultiplied(new byte[] { 200, 100, 50, 0, 10, 10, 10, 255 });
        Assert.Equal(new byte[] { 0, 0, 0, 0, 10, 10, 10, 255 }, result);
    }

    [Fact]
    public void A_fully_empty_bitmap_stays_empty()
    {
        var result = IconPixelMath.ToPremultiplied(new byte[8]);
        Assert.Equal(new byte[8], result);
        Assert.True(IconPixelMath.IsBlank(result));
    }

    [Fact]
    public void The_input_is_never_modified_and_the_result_is_always_a_new_array()
    {
        var opaque = new byte[] { 10, 20, 30, 0 };
        var premultiplied = new byte[] { 10, 20, 30, 200 };
        var straight = new byte[] { 255, 128, 0, 128 };
        var empty = new byte[4];

        foreach (var input in new[] { opaque, premultiplied, straight, empty })
        {
            var copy = (byte[])input.Clone();
            var result = IconPixelMath.ToPremultiplied(input);
            Assert.Equal(copy, input);
            Assert.NotSame(input, result);
        }
    }

    [Fact]
    public void Blank_means_no_pixel_has_any_alpha()
    {
        Assert.True(IconPixelMath.IsBlank(ReadOnlySpan<byte>.Empty));
        Assert.True(IconPixelMath.IsBlank(new byte[] { 9, 9, 9, 0, 1, 2, 3, 0 }));
        Assert.False(IconPixelMath.IsBlank(new byte[] { 0, 0, 0, 0, 0, 0, 0, 1 }));
    }

    [Fact]
    public void Icon_pixels_are_valid_only_when_the_buffer_matches_the_size()
    {
        Assert.True(new IconPixels(2, 2, new byte[16]).IsValid);
        Assert.False(new IconPixels(2, 2, new byte[15]).IsValid);
        Assert.False(new IconPixels(0, 2, Array.Empty<byte>()).IsValid);
        Assert.False(new IconPixels(2, -1, new byte[16]).IsValid);
    }
}

public class MediaSourceTests
{
    [Theory]
    [InlineData("Spotify.exe", "Spotify")]
    [InlineData("spotify.EXE", "spotify")]
    [InlineData("Chrome", "Chrome")]
    [InlineData("  MSEdge  ", "MSEdge")]
    [InlineData("SpotifyAB.SpotifyMusic_zpdnekdrzrea0!Spotify", "Spotify")]
    [InlineData("Microsoft.ZuneMusic_8wekyb3d8bbwe!Microsoft.ZuneMusic", "Microsoft.ZuneMusic")]
    [InlineData(@"C:\Program Files\VideoLAN\VLC\vlc.exe", "vlc")]
    [InlineData("C:/Apps/foo.exe", "foo")]
    public void The_process_name_is_taken_from_the_app_id(string id, string expected)
    {
        Assert.Equal(expected, MediaSource.ProcessName(id));
    }

    [Fact]
    public void No_app_id_gives_null()
    {
        Assert.Null(MediaSource.ProcessName(null));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("!")]
    [InlineData("Pkg_abc!")]
    [InlineData(".exe")]
    [InlineData(@"C:\Apps\")]
    public void Nothing_usable_gives_null(string id)
    {
        Assert.Null(MediaSource.ProcessName(id));
    }
}

public class TopBarPlacementHolderTests
{
    private static TopBarPlacement Placement(int bottom = 40, string device = @"\\.\DISPLAY1") =>
        new(new ScreenRect(0, 0, 1920, bottom),
            new MonitorInfo(device, new ScreenRect(0, 0, 1920, 1080), new ScreenRect(0, 0, 1920, 1040), true, 96));

    [Fact]
    public void There_is_no_bar_to_begin_with()
    {
        Assert.Null(new TopBarPlacementHolder().Current);
    }

    [Fact]
    public void Publishing_a_place_records_it_and_tells_the_listeners_once()
    {
        var holder = new TopBarPlacementHolder();
        int raised = 0;
        holder.Changed += (_, _) => raised++;

        holder.Publish(Placement());

        Assert.Equal(Placement(), holder.Current);
        Assert.Equal(1, raised);
    }

    [Fact]
    public void Publishing_the_same_place_again_is_not_news()
    {
        var holder = new TopBarPlacementHolder();
        holder.Publish(Placement());
        int raised = 0;
        holder.Changed += (_, _) => raised++;

        holder.Publish(Placement());                 // a new object with equal values

        Assert.Equal(0, raised);
    }

    [Fact]
    public void A_moved_bar_a_new_monitor_and_no_bar_are_all_news()
    {
        var holder = new TopBarPlacementHolder();
        holder.Publish(Placement());
        int raised = 0;
        holder.Changed += (_, _) => raised++;

        holder.Publish(Placement(bottom: 74));
        holder.Publish(Placement(bottom: 74, device: @"\\.\DISPLAY2"));
        holder.Publish(null);
        holder.Publish(null);

        Assert.Equal(3, raised);
        Assert.Null(holder.Current);
    }

    [Fact]
    public void Raising_tells_the_listeners_every_time_and_changes_nothing_else()
    {
        var holder = new TopBarPlacementHolder();
        holder.Publish(Placement());
        int changed = 0, raised = 0;
        holder.Changed += (_, _) => changed++;
        holder.Raised += (_, _) => raised++;

        holder.Raise();
        holder.Raise();

        Assert.Equal(2, raised);
        Assert.Equal(0, changed);
        Assert.Equal(Placement(), holder.Current);
    }

    [Fact]
    public void Raising_without_listeners_is_harmless()
    {
        new TopBarPlacementHolder().Raise();
    }

    [Fact]
    public void Listeners_see_the_new_place_when_they_are_told()
    {
        var holder = new TopBarPlacementHolder();
        TopBarPlacement? seen = null;
        holder.Changed += (_, _) => seen = holder.Current;

        holder.Publish(Placement());

        Assert.Equal(Placement(), seen);
    }
}

public class SystemStatsServiceTests
{
    private static ResourceSnapshot Reading(double cpu, double memory = 50) =>
        new(cpu, memory, 8UL << 30, 16UL << 30, null, 0, 0, 0, "", 1000, 500, null, false, false);

    private sealed class Rig
    {
        public readonly FakeTimeProvider Time = new();
        public readonly FakeSampler Sampler;
        public readonly SystemStatsService Service;
        public readonly List<ResourceSnapshot> Published = new();

        public Rig(params ResourceSnapshot[] script)
        {
            Sampler = new FakeSampler(script);
            Service = new SystemStatsService(Sampler, Time, NullLogger<SystemStatsService>.Instance);
            Service.Updated += (_, s) => Published.Add(s);
        }
    }

    [Fact]
    public void Nothing_happens_before_start()
    {
        var rig = new Rig(Reading(1));
        rig.Time.Advance(TimeSpan.FromSeconds(5));

        Assert.Equal(0, rig.Sampler.Samples);
        Assert.Null(rig.Service.Latest);
        Assert.Equal(0, rig.Time.ActiveTimerCount);
    }

    [Fact]
    public void The_first_reading_is_only_the_baseline_and_the_second_is_published()
    {
        var rig = new Rig(Reading(10), Reading(20), Reading(30));
        rig.Service.Start();

        rig.Time.Advance(TimeSpan.FromMilliseconds(250));
        Assert.Equal(1, rig.Sampler.Samples);
        Assert.Empty(rig.Published);
        Assert.Null(rig.Service.Latest);

        rig.Time.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(2, rig.Sampler.Samples);
        Assert.Single(rig.Published);
        Assert.Equal(20, rig.Published[0].CpuPercent);
        Assert.Same(rig.Published[0], rig.Service.Latest);
    }

    [Fact]
    public void After_that_there_is_one_reading_a_second()
    {
        var rig = new Rig(Reading(10), Reading(20), Reading(30), Reading(40));
        rig.Service.Start();

        rig.Time.Advance(TimeSpan.FromMilliseconds(250 + 1000 * 3));

        Assert.Equal(new double[] { 20, 30, 40 }, rig.Published.Select(p => p.CpuPercent));
        Assert.Equal(40, rig.Service.Latest!.CpuPercent);
    }

    [Fact]
    public void The_sampler_is_reset_when_a_run_begins_so_its_rates_start_from_a_fresh_baseline()
    {
        var rig = new Rig(Reading(10));
        rig.Service.Start();
        rig.Time.Advance(TimeSpan.FromMilliseconds(250));

        Assert.Equal(1, rig.Sampler.Resets);
    }

    [Fact]
    public void Starting_twice_runs_one_timer()
    {
        var rig = new Rig(Reading(10));
        rig.Service.Start();
        rig.Service.Start();

        Assert.Equal(1, rig.Time.ActiveTimerCount);
        rig.Time.Advance(TimeSpan.FromMilliseconds(250 + 1000));
        Assert.Equal(2, rig.Sampler.Samples);
    }

    [Fact]
    public void Stopping_ends_the_readings_and_forgets_the_last_one()
    {
        var rig = new Rig(Reading(10), Reading(20));
        rig.Service.Start();
        rig.Time.Advance(TimeSpan.FromMilliseconds(250 + 1000));
        Assert.NotNull(rig.Service.Latest);

        rig.Service.Stop();

        Assert.Null(rig.Service.Latest);
        Assert.Equal(0, rig.Time.ActiveTimerCount);
        int samples = rig.Sampler.Samples;
        rig.Time.Advance(TimeSpan.FromSeconds(10));
        Assert.Equal(samples, rig.Sampler.Samples);
    }

    [Fact]
    public void Stopping_without_starting_and_stopping_twice_are_harmless()
    {
        var rig = new Rig(Reading(10));
        rig.Service.Stop();
        rig.Service.Start();
        rig.Service.Stop();
        rig.Service.Stop();
        rig.Service.Dispose();
        Assert.Equal(0, rig.Time.ActiveTimerCount);
    }

    [Fact]
    public void A_restart_takes_a_new_baseline_before_it_publishes_again()
    {
        var rig = new Rig(Reading(10), Reading(20), Reading(30), Reading(40));
        rig.Service.Start();
        rig.Time.Advance(TimeSpan.FromMilliseconds(250 + 1000));
        Assert.Single(rig.Published);

        rig.Service.Stop();
        rig.Service.Start();
        rig.Time.Advance(TimeSpan.FromMilliseconds(250));
        Assert.Single(rig.Published);                    // the new run's first reading is a baseline again
        Assert.Equal(2, rig.Sampler.Resets);

        rig.Time.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(2, rig.Published.Count);
    }

    [Fact]
    public void Disposing_stops_the_readings()
    {
        var rig = new Rig(Reading(10));
        rig.Service.Start();
        rig.Service.Dispose();
        Assert.Equal(0, rig.Time.ActiveTimerCount);
    }

    private sealed class ScriptedSampler : IResourceSampler
    {
        public Func<int, ResourceSnapshot> OnSample = _ => Reading(0);
        public int Calls, Resets;
        public void Reset() => Resets++;
        public ResourceSnapshot Sample() => OnSample(++Calls);
    }

    [Fact]
    public void A_reading_that_throws_is_survived_and_the_next_one_still_happens()
    {
        var time = new FakeTimeProvider();
        var sampler = new ScriptedSampler
        {
            OnSample = n => n == 2 ? throw new InvalidOperationException("counter gone") : Reading(n * 10),
        };
        var service = new SystemStatsService(sampler, time, NullLogger<SystemStatsService>.Instance);
        var published = new List<ResourceSnapshot>();
        service.Updated += (_, s) => published.Add(s);

        service.Start();
        time.Advance(TimeSpan.FromMilliseconds(250 + 1000 * 2));   // baseline, the failing reading, then a good one

        Assert.Equal(3, sampler.Calls);
        Assert.Single(published);
        Assert.Equal(30, published[0].CpuPercent);
    }

    [Fact]
    public void A_slow_reading_is_never_overlapped_by_the_next_tick()
    {
        var time = new FakeTimeProvider();
        var sampler = new ScriptedSampler();
        var service = new SystemStatsService(sampler, time, NullLogger<SystemStatsService>.Instance);
        bool overlapped = false;
        sampler.OnSample = n =>
        {
            if (n == 2)
            {
                // the timer fires again while this reading is still running
                int before = sampler.Calls;
                time.Timers[0].Fire();
                overlapped = sampler.Calls != before;
            }
            return Reading(n);
        };

        service.Start();
        time.Advance(TimeSpan.FromMilliseconds(250 + 1000));

        Assert.False(overlapped);
        Assert.Equal(2, sampler.Calls);
    }

    [Fact]
    public void A_reading_that_finishes_after_stop_is_thrown_away()
    {
        var time = new FakeTimeProvider();
        var sampler = new ScriptedSampler();
        var service = new SystemStatsService(sampler, time, NullLogger<SystemStatsService>.Instance);
        var published = new List<ResourceSnapshot>();
        service.Updated += (_, s) => published.Add(s);
        sampler.OnSample = n =>
        {
            if (n == 2) service.Stop();         // the user switches the bar off mid-reading
            return Reading(n);
        };

        service.Start();
        time.Advance(TimeSpan.FromMilliseconds(250 + 1000));

        Assert.Empty(published);
        Assert.Null(service.Latest);
    }

    [Fact]
    public void A_reading_that_finishes_after_a_restart_is_thrown_away_too()
    {
        var time = new FakeTimeProvider();
        var sampler = new ScriptedSampler();
        var service = new SystemStatsService(sampler, time, NullLogger<SystemStatsService>.Instance);
        var published = new List<ResourceSnapshot>();
        service.Updated += (_, s) => published.Add(s);
        sampler.OnSample = n =>
        {
            if (n == 2) { service.Stop(); service.Start(); }
            return Reading(n);
        };

        service.Start();
        time.Advance(TimeSpan.FromMilliseconds(250 + 1000));

        Assert.Empty(published);
        Assert.Null(service.Latest);
    }

    [Fact]
    public void The_public_constructor_builds_its_own_lite_sampler()
    {
        using var service = new SystemStatsService(
            new FakeTimeProvider(), NullLogger<SystemStatsService>.Instance, NullLoggerFactory.Instance);
        Assert.Null(service.Latest);
    }

    [Fact]
    public void A_lite_sampler_reads_cpu_memory_and_network_only()
    {
        if (!OperatingSystem.IsWindows()) return;       // the readings come from Windows APIs

        using var sampler = new ResourceSampler(TimeProvider.System, NullLogger<ResourceSampler>.Instance, lite: true);
        sampler.Sample();                                // baseline
        Thread.Sleep(50);
        var s = sampler.Sample();

        Assert.True(s.MemoryTotalBytes > 0);
        Assert.InRange(s.MemoryPercent, 0, 100);
        Assert.InRange(s.CpuPercent, 0, 100);
        Assert.Null(s.GpuPercent);
        Assert.Equal(0UL, s.DiskTotalBytes);
        Assert.Null(s.BatteryPercent);
    }
}

public class TopBarStackingTests
{
    [Theory]
    [InlineData(false, false, false, false)]
    [InlineData(false, true, false, false)]
    [InlineData(false, false, true, false)]
    [InlineData(false, true, true, false)]     // the setting is off: the bar never steps back
    [InlineData(true, false, false, false)]
    [InlineData(true, true, false, true)]      // the shell says so
    [InlineData(true, false, true, true)]      // the cursor tracker says so
    [InlineData(true, true, true, true)]
    public void The_bar_steps_back_only_when_the_setting_is_on_and_either_source_reports_a_fullscreen_app(
        bool setting, bool shell, bool tracker, bool expected)
    {
        var stacking = new TopBarStacking();
        stacking.ShellReported(shell);

        Assert.Equal(expected, stacking.ShouldStepBack(setting, tracker));
    }

    [Fact]
    public void The_shells_latest_report_stands_until_it_says_otherwise()
    {
        var stacking = new TopBarStacking();
        Assert.False(stacking.ShouldStepBack(true, false));

        stacking.ShellReported(true);
        Assert.True(stacking.ShouldStepBack(true, false));
        Assert.True(stacking.ShouldStepBack(true, false));           // asking does not use the report up

        stacking.ShellReported(false);
        Assert.False(stacking.ShouldStepBack(true, false));
    }

    [Fact]
    public void A_report_from_a_registration_that_is_gone_is_forgotten_but_the_trackers_check_still_counts()
    {
        var stacking = new TopBarStacking();
        stacking.ShellReported(true);                                // a game starts, the bar steps back ...
        stacking.ShellLost();                                        // ... Explorer restarts, the "ended" report is never sent

        Assert.False(stacking.ShouldStepBack(true, false));          // the bar does not stay at the bottom for good
        Assert.True(stacking.ShouldStepBack(true, true));            // and a game that really is in front is still noticed
    }
}
