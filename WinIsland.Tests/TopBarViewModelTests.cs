using System.Globalization;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using WinIsland.App.ViewModels;
using WinIsland.Core.Interfaces;
using WinIsland.Core.Models;
using WinIsland.Tests.Support;

namespace WinIsland.Tests;

/// <summary>
/// What the top bar shows and when it is allowed to change. The fake clock moves only when a test says so, the sources
/// (settings, stats, media) are fakes the test drives, and <see cref="SteppedUi"/> stands in for the UI thread.
/// </summary>
public class TopBarViewModelTests : IDisposable
{
    // two valid 2x2 PNG files, one red and one blue (different bytes = a different track's art)
    private static readonly byte[] RedPng = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAIAAAACCAYAAABytg0kAAAAEUlEQVR4nGM4ISf3H4QZYAwARzQIDWbIDqkAAAAASUVORK5CYII=");
    private static readonly byte[] BluePng = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAIAAAACCAYAAABytg0kAAAAEUlEQVR4nGOQkzvxH4QZYAwAQeQIDZWM+gQAAAAASUVORK5CYII=");

    // The icon is 3 px wide; decoded art is never 3 px wide (2 px as it is, 128 px when WPF scales it), so the width tells
    // the two pictures apart without the tests knowing anything about the pixels.
    private const int IconSize = 3;

    private readonly CultureInfo _culture = CultureInfo.CurrentCulture;
    private readonly FakeSettings _settings = new(new AppSettings { ClockFormat = ClockHourFormat.Hour24, ClockShowSeconds = true });
    private readonly FakeStatsService _stats = new();
    private readonly FakeMedia _media = new();
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 9, 30, 12, 0, 0, 400, TimeSpan.Zero));   // a Wednesday
    private readonly SteppedUi _stepped = new();

    // The bar formats with the current culture; pin one so the texts mean the same on every machine.
    public TopBarViewModelTests()
    {
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
    }

    public void Dispose()
    {
        CultureInfo.CurrentCulture = _culture;
        CultureInfo.DefaultThreadCurrentCulture = null;
    }

    private TopBarViewModel Create(IUiDispatcher? ui = null, TimeProvider? time = null) =>
        new(_settings, _stats, _media, ui ?? new InlineUi(), time ?? _time);

    private void Change(Func<AppSettings, AppSettings> edit) => _settings.UpdateAsync(edit).GetAwaiter().GetResult();

    /// <summary>Runs <paramref name="work"/> on a thread-pool thread and waits for it: how the sources report in real life.</summary>
    private static void OnAnotherThread(Action work) => Task.Run(work).Wait();

    private static ResourceSnapshot Snap(double cpu = 37.4, double ram = 50) =>
        new(cpu, ram, 8UL << 30, 16UL << 30, null, 60, 100, 200, "C:", 1.2 * 1024 * 1024, 85 * 1024, 80, false, true);

    private static MediaInfo Track(string title = "Blue in Green", string artist = "Miles Davis", bool playing = true,
        byte[]? art = null, IconPixels? icon = null, string? app = null, string album = "") =>
        new(title, artist, album, playing, TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(5), default,
            true, true, true, art, app) { SourceIcon = icon };

    private static IconPixels Icon() => new(IconSize, IconSize, Enumerable.Repeat((byte)255, IconSize * IconSize * 4).ToArray());

    private static int Width(ImageSource? image) => ((BitmapSource)image!).PixelWidth;

    // ---- starting and stopping ---------------------------------------------------------------------------

    [Fact]
    public void It_listens_to_nothing_and_runs_no_timer_until_it_is_started()
    {
        var vm = Create();

        Assert.Equal(0, _settings.ChangedSubscribers);
        Assert.Equal(0, _stats.UpdatedSubscribers);
        Assert.Equal(0, _media.ChangedSubscribers);
        Assert.Equal(0, _time.ActiveTimerCount);
        Assert.Equal("", vm.ClockText);
        Assert.Equal("CPU --", vm.CpuText);
        Assert.Equal("RAM --", vm.RamText);
        Assert.Equal("↓ --   ↑ --", vm.NetText);
        Assert.False(vm.ShowMusic);
    }

    [Fact]
    public void Starting_follows_each_source_once_and_stopping_lets_go_of_all_of_them()
    {
        var vm = Create();
        vm.Start();
        vm.Start();                                   // a second Start changes nothing

        Assert.Equal(1, _settings.ChangedSubscribers);
        Assert.Equal(1, _stats.UpdatedSubscribers);
        Assert.Equal(1, _media.ChangedSubscribers);
        Assert.Equal(1, _time.ActiveTimerCount);

        vm.Stop();
        vm.Stop();                                    // nor does a second Stop

        Assert.Equal(0, _settings.ChangedSubscribers);
        Assert.Equal(0, _stats.UpdatedSubscribers);
        Assert.Equal(0, _media.ChangedSubscribers);
        Assert.Equal(0, _time.ActiveTimerCount);

        vm.Start();                                   // and a stopped bar can start again
        Assert.Equal(1, _settings.ChangedSubscribers);
        Assert.Equal(1, _stats.UpdatedSubscribers);
        Assert.Equal(1, _media.ChangedSubscribers);
        Assert.Equal(1, _time.ActiveTimerCount);
    }

    [Fact]
    public void Disposing_stops_it()
    {
        var vm = Create();
        vm.Start();
        vm.Dispose();

        Assert.Equal(0, _settings.ChangedSubscribers + _stats.UpdatedSubscribers + _media.ChangedSubscribers);
        Assert.Equal(0, _time.ActiveTimerCount);
    }

    [Fact]
    public void A_stopped_bar_no_longer_follows_anything()
    {
        var vm = Create();
        vm.Start();
        vm.Stop();

        _stats.Raise(Snap());
        _media.Raise(Track());
        Change(s => s with { TopBarShowClock = false });

        Assert.Equal("CPU --", vm.CpuText);
        Assert.False(vm.ShowMusic);
        Assert.True(vm.ShowClock);
    }

    [Fact]
    public void It_shows_what_is_already_known_the_moment_it_starts()
    {
        _stats.Latest = Snap();
        _media.Raise(Track(art: RedPng, icon: Icon(), app: "Spotify"));

        var vm = Create();
        vm.Start();

        Assert.Equal("12:00:00", vm.ClockText);
        Assert.Equal("Wed, Sep 30", vm.DateText);
        Assert.Equal("CPU 37%", vm.CpuText);
        Assert.Equal("RAM 50%", vm.RamText);
        Assert.Equal("8.0/16 GB in use", vm.RamTip);
        Assert.Equal("↓ 1.2 MB/s   ↑ 85 KB/s", vm.NetText);
        Assert.True(vm.ShowMusic);
        Assert.Equal("Blue in Green", vm.MusicTitle);
        Assert.Equal("Miles Davis", vm.MusicSubtitle);
        Assert.True(vm.HasMusicSubtitle);
        Assert.True(vm.IsMusicPlaying);
        Assert.NotNull(vm.MusicImage);
    }

    // ---- the clock -----------------------------------------------------------------------------------------

    [Fact]
    public void The_clock_follows_the_hour_format_and_the_seconds_setting_at_once()
    {
        var vm = Create();
        vm.Start();
        Assert.Equal("12:00:00", vm.ClockText);

        Change(s => s with { ClockShowSeconds = false });           // no waiting for the next tick
        Assert.Equal("12:00", vm.ClockText);

        Change(s => s with { ClockFormat = ClockHourFormat.Hour12 });
        Assert.Equal("12:00 PM", vm.ClockText);
    }

    [Fact]
    public void The_clock_moves_on_just_after_every_full_second_and_keeps_going()
    {
        var vm = Create();
        vm.Start();                                                  // 12:00:00.400
        _time.Advance(TimeSpan.Zero);                                // the first tick is due at once
        Assert.Equal("12:00:00", vm.ClockText);

        _time.Advance(TimeSpan.FromMilliseconds(614));               // 12:00:01.014: the second has not turned over
        Assert.Equal("12:00:00", vm.ClockText);
        _time.Advance(TimeSpan.FromMilliseconds(1));                 // 12:00:01.015: a hair after it
        Assert.Equal("12:00:01", vm.ClockText);

        for (int s = 2; s <= 6; s++)
        {
            _time.Advance(TimeSpan.FromSeconds(1));
            Assert.Equal("12:00:0" + s, vm.ClockText);
        }

        Assert.Equal(1, _time.ActiveTimerCount);                     // one timer, armed again each time, never piling up
    }

    [Fact]
    public void The_clock_and_the_date_use_the_local_time_zone()
    {
        _time.SetLocalTimeZone(TimeZoneInfo.CreateCustomTimeZone("test", TimeSpan.FromHours(5.5), "test", "test"));
        _time.Advance(TimeSpan.FromHours(8));                        // 20:00 UTC is 01:30 the next day at UTC+5:30

        var vm = Create();
        vm.Start();

        Assert.Equal("01:30:00", vm.ClockText);
        Assert.Equal("Thu, Oct 1", vm.DateText);
    }

    [Fact]
    public void The_clock_keeps_running_when_its_first_tick_comes_before_Start_has_stored_the_timer()
    {
        // A real timer that is due at once can run its callback on a pool thread before CreateTimer has even returned to
        // Start. The tick must still re-arm the timer, or the bar's clock stands still until it is switched off and on.
        var racing = new RacingTimeProvider(_time);
        var vm = Create(time: racing);
        vm.Start();
        Assert.Equal("12:00:00", vm.ClockText);

        _time.Advance(TimeSpan.FromMilliseconds(615));               // 12:00:01.015
        Assert.Equal("12:00:01", vm.ClockText);
        _time.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal("12:00:02", vm.ClockText);
        Assert.Equal(1, _time.ActiveTimerCount);
    }

    [Fact]
    public void A_tick_that_was_already_on_its_way_when_the_bar_stopped_does_nothing()
    {
        var racing = new RacingTimeProvider(_time);
        var vm = Create(_stepped, racing);
        _stepped.Run(vm.Start);
        _stepped.Flush();
        vm.Stop();
        Assert.Equal(0, _time.ActiveTimerCount);

        racing.Timers[0].Fire();                                     // the callback runs after Stop

        Assert.Equal(0, _stepped.Pending);                           // it posted no refresh
        Assert.Equal(0, _time.ActiveTimerCount);                     // and did not arm the timer again
    }

    // ---- the parts the settings switch on and off -----------------------------------------------------------

    [Fact]
    public void The_settings_decide_which_parts_are_shown_and_apply_at_once()
    {
        Change(s => s with { TopBarShowClock = false });
        var vm = Create();
        vm.Start();
        Assert.False(vm.ShowClock);                                  // from the first moment, not after a change
        Assert.True(vm.ShowStats);

        Change(s => s with { TopBarShowClock = true, TopBarShowStats = false });
        Assert.True(vm.ShowClock);
        Assert.False(vm.ShowStats);
    }

    [Fact]
    public void The_music_setting_hides_the_chip_even_while_something_plays_and_brings_it_back()
    {
        _media.Raise(Track());
        Change(s => s with { TopBarShowMusic = false });
        var vm = Create();
        vm.Start();
        Assert.False(vm.ShowMusic);

        _media.Raise(Track("Another One"));                          // new music does not bring it back
        Assert.False(vm.ShowMusic);

        Change(s => s with { TopBarShowMusic = true });
        Assert.True(vm.ShowMusic);
        Assert.Equal("Another One", vm.MusicTitle);

        Change(s => s with { TopBarShowMusic = false });
        Assert.False(vm.ShowMusic);
    }

    // ---- CPU, memory and network ---------------------------------------------------------------------------

    [Fact]
    public void Readings_show_in_the_texts_on_the_UI_thread_and_not_before()
    {
        var vm = Create(_stepped);
        _stepped.Run(vm.Start);
        _stepped.Flush();
        Assert.Equal("CPU --", vm.CpuText);                          // no reading yet: dashes, not a made-up zero

        OnAnotherThread(() => _stats.Raise(Snap()));                 // the sampler's thread
        Assert.Equal("CPU --", vm.CpuText);                          // held back until the UI thread runs it

        _stepped.Flush();
        Assert.Equal("CPU 37%", vm.CpuText);
        Assert.Equal("RAM 50%", vm.RamText);
        Assert.Equal("8.0/16 GB in use", vm.RamTip);
        Assert.Equal("↓ 1.2 MB/s   ↑ 85 KB/s", vm.NetText);

        OnAnotherThread(() => _stats.Raise(Snap(cpu: 81.6, ram: 62)));
        _stepped.Flush();
        Assert.Equal("CPU 82%", vm.CpuText);
        Assert.Equal("RAM 62%", vm.RamText);
    }

    [Fact]
    public void Numbers_from_before_the_stats_were_switched_off_do_not_come_back_as_if_current()
    {
        var vm = Create();
        vm.Start();
        _stats.Raise(Snap());
        Assert.Equal("CPU 37%", vm.CpuText);

        Change(s => s with { TopBarShowStats = false });             // the bar stops the sampler, which forgets its reading
        _stats.Latest = null;
        Assert.False(vm.ShowStats);

        Change(s => s with { TopBarShowStats = true });              // back on, and the sampler has not read anything yet
        Assert.True(vm.ShowStats);
        Assert.Equal("CPU --", vm.CpuText);
        Assert.Equal("RAM --", vm.RamText);
        Assert.Equal("", vm.RamTip);
        Assert.Equal("↓ --   ↑ --", vm.NetText);

        _stats.Raise(Snap(cpu: 12, ram: 40));                        // the first new reading replaces the dashes
        Assert.Equal("CPU 12%", vm.CpuText);
        Assert.Equal("RAM 40%", vm.RamText);
        Assert.Equal("8.0/16 GB in use", vm.RamTip);
    }

    [Fact]
    public void A_bar_that_is_shown_again_starts_from_dashes_when_the_sampler_has_no_reading_yet()
    {
        var vm = Create();
        vm.Start();
        _stats.Raise(Snap());
        vm.Stop();                                                   // the bar was switched off ...
        _stats.Latest = null;                                        // ... and the sampler with it

        vm.Start();

        Assert.Equal("CPU --", vm.CpuText);
        Assert.Equal("RAM --", vm.RamText);
        Assert.Equal("", vm.RamTip);
        Assert.Equal("↓ --   ↑ --", vm.NetText);
    }

    [Fact]
    public void When_the_sampler_kept_running_the_newest_reading_shows_the_moment_the_stats_come_back()
    {
        var vm = Create();
        vm.Start();
        _stats.Raise(Snap());

        Change(s => s with { TopBarShowStats = false });             // switched off and on again before the bar reacted:
        _stats.Latest = Snap(cpu: 90, ram: 70);                      // the sampler never stopped, and has read since
        Change(s => s with { TopBarShowStats = true });

        Assert.Equal("CPU 90%", vm.CpuText);                         // not dashes, and not the older 37 %
        Assert.Equal("RAM 70%", vm.RamText);
    }

    // ---- the music chip --------------------------------------------------------------------------------------

    [Fact]
    public void The_chip_follows_the_track_the_pause_and_the_end_of_playback()
    {
        var vm = Create();
        vm.Start();
        Assert.False(vm.ShowMusic);                                  // nothing playing: no chip

        _media.Raise(Track("Blue in Green", "Miles Davis"));
        Assert.True(vm.ShowMusic);
        Assert.Equal("Blue in Green", vm.MusicTitle);
        Assert.Equal("Miles Davis", vm.MusicSubtitle);
        Assert.True(vm.HasMusicSubtitle);
        Assert.True(vm.IsMusicPlaying);

        _media.Raise(Track("Blue in Green", "Miles Davis", playing: false));
        Assert.True(vm.ShowMusic);                                   // paused is still on the bar
        Assert.False(vm.IsMusicPlaying);

        _media.Raise(Track("So What", artist: "", playing: true, icon: Icon()));   // no artist, no app, no album: nothing for the second line
        Assert.Equal("So What", vm.MusicTitle);
        Assert.Equal("", vm.MusicSubtitle);
        Assert.False(vm.HasMusicSubtitle);
        Assert.NotNull(vm.MusicImage);                               // a picture is up, so that "none" below means something

        _media.Raise(null);                                          // the player closed
        Assert.False(vm.ShowMusic);
        Assert.Equal("", vm.MusicTitle);
        Assert.Equal("", vm.MusicSubtitle);
        Assert.False(vm.HasMusicSubtitle);
        Assert.False(vm.IsMusicPlaying);
        Assert.Null(vm.MusicImage);                                  // the old picture is let go, not kept for the next track

        _media.Raise(Track(title: " ", artist: " "));                // a session with nothing to show counts as none
        Assert.False(vm.ShowMusic);
    }

    [Fact]
    public void The_chip_shows_the_album_art_and_falls_back_to_the_app_icon()
    {
        var vm = Create();
        vm.Start();

        _media.Raise(Track(art: RedPng, icon: Icon()));
        Assert.NotNull(vm.MusicImage);
        Assert.NotEqual(IconSize, Width(vm.MusicImage));             // the album art wins over the icon

        _media.Raise(Track(art: null, icon: Icon()));
        Assert.Equal(IconSize, Width(vm.MusicImage));                // no art: the app's icon

        _media.Raise(Track(art: new byte[] { 1, 2, 3, 4 }, icon: Icon()));
        Assert.Equal(IconSize, Width(vm.MusicImage));                // art that cannot be read counts as no art

        _media.Raise(Track(art: RedPng, icon: null));
        Assert.NotNull(vm.MusicImage);
        Assert.NotEqual(IconSize, Width(vm.MusicImage));             // art and no icon

        _media.Raise(Track(art: null, icon: null));
        Assert.Null(vm.MusicImage);                                  // nothing to show
    }

    [Fact]
    public void A_picture_is_made_once_however_often_the_session_reports_the_same_track()
    {
        var vm = Create();
        vm.Start();
        var icon = Icon();
        var first = Track(art: RedPng, icon: icon);

        _media.Raise(first);
        var art = vm.MusicImage;
        Assert.NotNull(art);

        _media.Raise(first with { Position = TimeSpan.FromSeconds(31) });     // progress reports: same bytes, same icon
        _media.Raise(first with { IsPlaying = false });
        Assert.Same(art, vm.MusicImage);

        _media.Raise(Track("Next Track", art: BluePng, icon: icon));          // another track: its own art
        Assert.NotSame(art, vm.MusicImage);

        _media.Raise(Track("Next Track", art: null, icon: icon));             // no art: the icon, made once
        var shown = vm.MusicImage;
        Assert.Equal(IconSize, Width(shown));
        _media.Raise(Track("Next Track", art: null, icon: icon, playing: false));
        Assert.Same(shown, vm.MusicImage);
    }

    [Fact]
    public void The_pictures_are_frozen_so_they_may_cross_threads()
    {
        var vm = Create();
        vm.Start();

        _media.Raise(Track(art: RedPng));
        var art = vm.MusicImage as System.Windows.Freezable;
        Assert.NotNull(art);
        Assert.True(art!.IsFrozen);

        _media.Raise(Track(art: null, icon: Icon()));
        var icon = vm.MusicImage as System.Windows.Freezable;
        Assert.NotNull(icon);
        Assert.True(icon!.IsFrozen);
    }

    [Fact]
    public void Music_changes_wait_for_the_UI_thread_and_arrive_in_the_order_they_happened()
    {
        var vm = Create(_stepped);
        _stepped.Run(vm.Start);

        OnAnotherThread(() =>
        {
            _media.Raise(Track("One"));
            _media.Raise(Track("Two"));
        });
        Assert.Equal("", vm.MusicTitle);
        Assert.False(vm.ShowMusic);

        _stepped.Flush();
        Assert.Equal("Two", vm.MusicTitle);
        Assert.True(vm.ShowMusic);
    }

    // ---- threads ---------------------------------------------------------------------------------------------

    [Fact]
    public void Whatever_the_window_binds_to_changes_on_the_UI_thread_only()
    {
        var vm = Create(_stepped);
        var changed = new List<string>();
        var offThread = new List<string>();
        vm.PropertyChanged += (_, e) =>
        {
            changed.Add(e.PropertyName ?? "");
            if (!_stepped.CheckAccess()) offThread.Add(e.PropertyName ?? "");
        };

        _stepped.Run(vm.Start);
        int afterStart = changed.Count;

        // the sources report from their own threads
        OnAnotherThread(() =>
        {
            _stats.Raise(Snap());
            _media.Raise(Track(art: RedPng, icon: Icon()));
            Change(s => s with { TopBarShowClock = false, TopBarShowStats = false });
        });
        Assert.Equal(afterStart, changed.Count);                     // nothing has changed yet: it all waits for the UI thread

        _stepped.Flush();
        Assert.Empty(offThread);
        Assert.Contains("CpuText", changed);
        Assert.Contains("MusicTitle", changed);
        Assert.Contains("MusicImage", changed);
        Assert.Contains("ShowClock", changed);
        Assert.Contains("ShowStats", changed);
    }
}
