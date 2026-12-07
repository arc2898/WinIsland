using System.Globalization;
using Microsoft.Extensions.Logging.Abstractions;
using WinIsland.Core.Models;
using WinIsland.Modules.Clock;
using WinIsland.Modules.Music;
using WinIsland.Modules.Resources;
using WinIsland.Tests.Support;

namespace WinIsland.Tests;

public class ResourcesModuleTests
{
    private static ResourceSnapshot Snap(double cpu) =>
        new(cpu, 50, 8UL << 30, 16UL << 30, null, 60, 100, 200, "C:", 1000, 500, 80, false, true);

    private static ResourcesModule Create(FakeSampler sampler, FakeTimeProvider time) =>
        new(sampler, new InlineUi(), time, NullLogger<ResourcesModule>.Instance);

    [Fact]
    public async Task The_first_sample_only_sets_a_baseline_then_the_pill_follows_the_cpu()
    {
        var time = new FakeTimeProvider();
        var sampler = new FakeSampler(Snap(0), Snap(37.4), Snap(80));
        var module = Create(sampler, time);
        Assert.Equal("CPU --", module.CollapsedText);

        await module.ActivateAsync(CancellationToken.None);
        Assert.Equal(1, sampler.Resets);
        Assert.Equal(1, sampler.Samples);
        Assert.Equal("CPU --", module.CollapsedText);              // rates need two samples

        time.Advance(TimeSpan.FromMilliseconds(400));              // the short first wait
        Assert.True(await Wait.Until(() => module.CollapsedText == "CPU 37%"));

        Assert.True(await Wait.Until(() => time.ActiveTimerCount == 1));
        time.Advance(TimeSpan.FromSeconds(1));
        Assert.True(await Wait.Until(() => module.CollapsedText == "CPU 80%"));
        await module.DeactivateAsync();
    }

    [Fact]
    public async Task Coming_back_starts_from_a_fresh_baseline_and_stops_sampling_while_away()
    {
        var time = new FakeTimeProvider();
        var sampler = new FakeSampler(Snap(10));
        var module = Create(sampler, time);

        await module.ActivateAsync(CancellationToken.None);
        await module.DeactivateAsync();
        int samples = sampler.Samples;
        time.Advance(TimeSpan.FromMinutes(5));
        await Task.Delay(50);
        Assert.Equal(samples, sampler.Samples);                    // nothing runs while hidden

        await module.ActivateAsync(CancellationToken.None);
        Assert.Equal(2, sampler.Resets);
        await module.DeactivateAsync();
    }

    [Fact]
    public void Identity()
    {
        var module = Create(new FakeSampler(Snap(1)), new FakeTimeProvider());
        Assert.Equal("resources", module.Id);
        Assert.Equal(20, module.Order);
    }
}

public class MusicModuleTests
{
    private static MediaInfo Track(string title, bool playing = true) =>
        new(title, "Band", "", playing, TimeSpan.Zero, TimeSpan.FromMinutes(3), default, true, true, true, null, "Spotify");

    private readonly FakeMedia _media = new();
    private readonly FakeAlerts _alerts = new();
    private readonly FakeSettings _settings = new();

    private MusicModule Create() =>
        new(_media, new InlineUi(), _alerts, _settings, new FakeTimeProvider(), NullLogger<MusicModule>.Instance);

    [Fact]
    public void The_pill_follows_the_media_session()
    {
        var module = Create();
        Assert.Equal("No media", module.CollapsedText);

        int changes = 0;
        module.CollapsedTextChanged += (_, _) => changes++;
        _media.Raise(Track("Song"));
        Assert.Equal("\u266A Song", module.CollapsedText);
        _media.Raise(Track("Song", playing: false));
        Assert.Equal("\u2016 Song", module.CollapsedText);
        _media.Raise(null);
        Assert.Equal("No media", module.CollapsedText);
        Assert.Equal(3, changes);
    }

    [Fact]
    public void Something_already_playing_at_startup_is_shown_straight_away()
    {
        _media.Raise(Track("Already on"));
        Assert.Equal("\u266A Already on", Create().CollapsedText);
    }

    [Fact]
    public void A_new_track_opens_the_island_but_start_up_pausing_and_resuming_do_not()
    {
        Create();
        _media.Raise(Track("One"));                       // first sighting
        _media.Raise(Track("One", playing: false));       // pause
        _media.Raise(Track("One"));                       // resume
        Assert.Empty(_alerts.Peeks);

        _media.Raise(Track("Two"));
        var peek = Assert.Single(_alerts.Peeks);
        Assert.Equal("music", peek.ModuleId);
        Assert.Equal(TimeSpan.FromSeconds(4), peek.Duration);
    }

    [Fact]
    public void Notifications_can_be_switched_off()
    {
        _settings.UpdateAsync(s => s with { NotificationsEnabled = false });
        Create();
        _media.Raise(Track("One"));
        _media.Raise(Track("Two"));
        Assert.Empty(_alerts.Peeks);
    }

    [Fact]
    public void Identity()
    {
        var module = Create();
        Assert.Equal("music", module.Id);
        Assert.Equal(30, module.Order);
    }
}

public class ClockModuleTests : IDisposable
{
    private readonly CultureInfo _before = CultureInfo.CurrentCulture;

    // The module formats with the current culture; pin one so the test means the same on every machine.
    public ClockModuleTests()
    {
        var culture = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        culture.DateTimeFormat.ShortTimePattern = "HH:mm";
        CultureInfo.CurrentCulture = culture;
        CultureInfo.DefaultThreadCurrentCulture = culture;
    }

    public void Dispose()
    {
        CultureInfo.CurrentCulture = _before;
        CultureInfo.DefaultThreadCurrentCulture = null;
    }

    [Fact]
    public async Task The_pill_shows_the_time_and_moves_on_at_the_minute()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 9, 30, 22, 42, 58, 400, TimeSpan.Zero));
        var settings = new FakeSettings(new AppSettings { ClockFormat = ClockHourFormat.Hour24, ClockShowSeconds = false });
        var module = new ClockModule(settings, new InlineUi(), time, NullLogger<ClockModule>.Instance);
        Assert.Equal("22:42", module.CollapsedText);

        int changes = 0;
        module.CollapsedTextChanged += (_, _) => Interlocked.Increment(ref changes);
        await module.ActivateAsync(CancellationToken.None);

        time.Advance(TimeSpan.FromMilliseconds(615));            // wakes just after 22:42:59
        Assert.True(await Wait.Until(() => time.ActiveTimerCount == 1));
        Assert.Equal("22:42", module.CollapsedText);

        time.Advance(TimeSpan.FromSeconds(1));                   // wakes just after 22:43:00
        Assert.True(await Wait.Until(() => module.CollapsedText == "22:43"));
        Assert.Equal(1, changes);
        await module.DeactivateAsync();
    }

    [Fact]
    public async Task Settings_changes_apply_on_the_next_tick()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 9, 30, 22, 42, 58, 400, TimeSpan.Zero));
        var settings = new FakeSettings(new AppSettings { ClockFormat = ClockHourFormat.Hour24 });
        var module = new ClockModule(settings, new InlineUi(), time, NullLogger<ClockModule>.Instance);
        await module.ActivateAsync(CancellationToken.None);

        await settings.UpdateAsync(s => s with { ClockFormat = ClockHourFormat.Hour12 });
        time.Advance(TimeSpan.FromMilliseconds(615));
        Assert.True(await Wait.Until(() => module.CollapsedText == "10:42 PM"));
        await module.DeactivateAsync();
    }

    [Fact]
    public void Identity()
    {
        var module = new ClockModule(new FakeSettings(), new InlineUi(), new FakeTimeProvider(), NullLogger<ClockModule>.Instance);
        Assert.Equal("clock", module.Id);
        Assert.Equal(10, module.Order);
    }
}
