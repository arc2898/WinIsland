using System.Collections.Concurrent;
using Microsoft.Extensions.Logging.Abstractions;
using WinIsland.Core.Events;
using WinIsland.Core.Interfaces;
using WinIsland.Core.Models;
using WinIsland.Services.Navigation;
using WinIsland.Services.Rotation;
using WinIsland.Services.Shell;
using WinIsland.Tests.Support;

namespace WinIsland.Tests;

public class NavigationServiceTests
{
    private readonly ConcurrentQueue<string> _log = new();

    private FakeModule[] Modules() => new[]
    {
        new FakeModule("todo", 40, _log), new FakeModule("clock", 10, _log),
        new FakeModule("music", 30, _log), new FakeModule("resources", 20, _log),
    };

    private static NavigationService Create(IEnumerable<IIslandModule> modules, FakeSettings? settings = null) =>
        new(modules, settings ?? new FakeSettings(), new InlineUi(), NullLogger<NavigationService>.Instance);

    [Fact]
    public void Enabled_modules_are_ordered_and_the_first_is_current()
    {
        var nav = Create(Modules());
        Assert.Equal(new[] { "clock", "resources", "music", "todo" }, nav.Modules.Select(m => m.Id));
        Assert.Equal("clock", nav.Current!.Id);
    }

    [Fact]
    public void Disabled_and_unknown_ids_are_filtered_but_all_modules_stay_listed()
    {
        var settings = new FakeSettings(new AppSettings { EnabledModuleIds = new List<string> { "music", "ghost" } });
        var nav = Create(Modules(), settings);
        Assert.Equal(new[] { "music" }, nav.Modules.Select(m => m.Id));
        Assert.Equal(4, nav.AllModules.Count);
    }

    [Fact]
    public void Next_and_previous_wrap_around()
    {
        var nav = Create(Modules());
        var seen = new List<string>();
        for (int i = 0; i < 5; i++) { nav.Next(); seen.Add(nav.Current!.Id); }
        Assert.Equal(new[] { "resources", "music", "todo", "clock", "resources" }, seen);

        nav.Previous(); nav.Previous();
        Assert.Equal("todo", nav.Current!.Id);      // clock -> todo going backwards
    }

    [Fact]
    public void Navigation_reports_previous_current_and_direction()
    {
        var nav = Create(Modules());
        ModuleChangedEventArgs? last = null;
        nav.CurrentChanged += (_, e) => last = e;

        nav.Next();
        Assert.Equal("clock", last!.Previous!.Id);
        Assert.Equal("resources", last.Current!.Id);
        Assert.Equal(NavigationDirection.Forward, last.Direction);

        nav.Previous();
        Assert.Equal(NavigationDirection.Backward, last.Direction);
    }

    [Fact]
    public void NavigateTo_picks_a_module_and_reports_unknown_ids()
    {
        var nav = Create(Modules());
        ModuleChangedEventArgs? last = null;
        nav.CurrentChanged += (_, e) => last = e;

        Assert.True(nav.NavigateTo("music"));
        Assert.Equal("music", nav.Current!.Id);
        Assert.Equal(NavigationDirection.Forward, last!.Direction);

        Assert.True(nav.NavigateTo("CLOCK"));
        Assert.Equal(NavigationDirection.Backward, last.Direction);

        last = null;
        Assert.True(nav.NavigateTo("clock"));       // already there: no event
        Assert.Null(last);
        Assert.False(nav.NavigateTo("ghost"));
    }

    [Fact]
    public void One_module_does_not_navigate_and_none_means_no_current()
    {
        var one = Create(new[] { new FakeModule("clock", 10, _log) }, new FakeSettings(new AppSettings { EnabledModuleIds = new List<string> { "clock" } }));
        bool raised = false;
        one.CurrentChanged += (_, _) => raised = true;
        one.Next();
        Assert.False(raised);

        var none = Create(Modules(), new FakeSettings(new AppSettings { EnabledModuleIds = new List<string>() }));
        Assert.Null(none.Current);
        none.Next();
        none.Previous();
        Assert.Empty(none.Modules);
    }

    [Fact]
    public void Duplicate_ids_keep_the_first_module()
    {
        var a = new FakeModule("clock", 10, _log);
        var b = new FakeModule("clock", 5, _log);
        var nav = Create(new[] { a, b });
        Assert.Single(nav.AllModules);
    }

    [Fact]
    public async Task Only_the_current_module_of_a_visible_island_is_active_and_changes_happen_in_order()
    {
        var nav = Create(Modules());

        nav.Next();                                  // hidden: nothing may start
        await Task.Delay(50);
        Assert.Empty(_log);

        nav.SetIslandVisible(true);                  // resources becomes active
        Assert.True(await Wait.Until(() => _log.Count == 1));
        nav.Next();                                  // resources off first, then music on
        Assert.True(await Wait.Until(() => _log.Count == 3));
        nav.SetIslandVisible(false);
        Assert.True(await Wait.Until(() => _log.Count == 4));

        Assert.Equal(new[] { "resources+", "resources-", "music+", "music-" }, _log.ToArray());
    }

    [Fact]
    public async Task Rapid_navigation_never_leaves_two_modules_active()
    {
        var modules = Modules();
        var nav = Create(modules);
        nav.SetIslandVisible(true);
        for (int i = 0; i < 25; i++) nav.Next();

        string current = nav.Current!.Id;
        Assert.True(await Wait.Until(() => _log.Count(e => e.EndsWith("+")) - _log.Count(e => e.EndsWith("-")) == 1
                                         && _log.Last() == current + "+"));
        foreach (var m in modules)
        {
            int balance = _log.Count(e => e == m.Id + "+") - _log.Count(e => e == m.Id + "-");
            Assert.Equal(m.Id == current ? 1 : 0, balance);
        }
    }

    [Fact]
    public async Task Leaving_cancels_the_token_the_module_was_activated_with()
    {
        var modules = Modules();
        var nav = Create(modules);
        nav.SetIslandVisible(true);
        Assert.True(await Wait.Until(() => _log.Count == 1));
        var token = modules.First(m => m.Id == "clock").LastToken;
        Assert.False(token.IsCancellationRequested);

        nav.SetIslandVisible(false);
        Assert.True(token.IsCancellationRequested);
    }

    [Fact]
    public void Changing_the_enabled_modules_keeps_the_current_one_when_it_survives()
    {
        var settings = new FakeSettings();
        var nav = Create(Modules(), settings);
        nav.NavigateTo("music");
        int changes = 0;
        nav.ModulesChanged += (_, _) => changes++;

        settings.UpdateAsync(s => s with { EnabledModuleIds = new List<string> { "todo", "music" } });
        Assert.Equal("music", nav.Current!.Id);
        Assert.Equal(new[] { "music", "todo" }, nav.Modules.Select(m => m.Id));
        Assert.Equal(1, changes);

        settings.UpdateAsync(s => s with { Opacity = 0.5 });     // unrelated setting: nothing happens
        Assert.Equal(1, changes);
    }

    [Fact]
    public void Disabling_the_current_module_moves_to_the_first_remaining_one()
    {
        var settings = new FakeSettings();
        var nav = Create(Modules(), settings);
        nav.NavigateTo("music");
        ModuleChangedEventArgs? last = null;
        nav.CurrentChanged += (_, e) => last = e;

        settings.UpdateAsync(s => s with { EnabledModuleIds = new List<string> { "todo", "clock" } });
        Assert.Equal("clock", nav.Current!.Id);
        Assert.Equal("music", last!.Previous!.Id);
        Assert.Equal(NavigationDirection.None, last.Direction);
    }
}

public class RotationServiceTests
{
    private readonly ConcurrentQueue<string> _log = new();
    private readonly FakeTimeProvider _time = new();
    private readonly FakeSettings _settings;
    private readonly NavigationService _nav;
    private readonly InteractionService _interaction = new();
    private readonly RotationService _rotation;

    public RotationServiceTests()
    {
        _settings = new FakeSettings(new AppSettings { RotationSeconds = 10 });
        _nav = new NavigationService(new IIslandModule[]
        {
            new FakeModule("clock", 10, _log), new FakeModule("resources", 20, _log), new FakeModule("music", 30, _log),
        }, _settings, new InlineUi(), NullLogger<NavigationService>.Instance);
        _rotation = new RotationService(_nav, _settings, _interaction, new InlineUi(), _time);
        _rotation.Start();
    }

    [Fact]
    public void Nothing_runs_until_the_island_is_visible()
    {
        Assert.Equal(0, _time.ActiveTimerCount);
        _time.Advance(TimeSpan.FromMinutes(5));
        Assert.Equal("clock", _nav.Current!.Id);

        _rotation.SetIslandVisible(true);
        Assert.Equal(1, _time.ActiveTimerCount);
        Assert.Equal(TimeSpan.FromSeconds(10), _time.Timers[0].Period);
    }

    [Fact]
    public void Visible_island_moves_on_every_period_and_wraps()
    {
        _rotation.SetIslandVisible(true);
        var seen = new List<string>();
        for (int i = 0; i < 4; i++) { _time.Advance(TimeSpan.FromSeconds(10)); seen.Add(_nav.Current!.Id); }
        Assert.Equal(new[] { "resources", "music", "clock", "resources" }, seen);
    }

    [Fact]
    public void Manual_navigation_restarts_the_countdown()
    {
        _rotation.SetIslandVisible(true);
        _time.Advance(TimeSpan.FromSeconds(9));
        _nav.Next();                                       // the user switches by hand: resources
        _time.Advance(TimeSpan.FromSeconds(9));
        Assert.Equal("resources", _nav.Current!.Id);       // 9 s after the switch: not yet
        _time.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal("music", _nav.Current!.Id);
    }

    [Fact]
    public void Hiding_stops_the_timer_and_showing_starts_a_fresh_interval()
    {
        _rotation.SetIslandVisible(true);
        _time.Advance(TimeSpan.FromSeconds(8));
        _rotation.SetIslandVisible(false);
        Assert.Equal(0, _time.ActiveTimerCount);
        _time.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal("clock", _nav.Current!.Id);

        _rotation.SetIslandVisible(true);
        _time.Advance(TimeSpan.FromSeconds(9));
        Assert.Equal("clock", _nav.Current!.Id);
        _time.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal("resources", _nav.Current!.Id);
    }

    [Fact]
    public void Settings_control_whether_and_how_fast_it_rotates()
    {
        _rotation.SetIslandVisible(true);

        _settings.UpdateAsync(s => s with { AutoRotate = false });
        Assert.Equal(0, _time.ActiveTimerCount);

        _settings.UpdateAsync(s => s with { AutoRotate = true, RotationSeconds = 5 });
        Assert.Equal(1, _time.ActiveTimerCount);
        _time.Advance(TimeSpan.FromSeconds(5));
        Assert.Equal("resources", _nav.Current!.Id);
    }

    [Fact]
    public void A_single_module_never_rotates()
    {
        _settings.UpdateAsync(s => s with { EnabledModuleIds = new List<string> { "clock" } });
        _rotation.SetIslandVisible(true);
        Assert.Equal(0, _time.ActiveTimerCount);

        _settings.UpdateAsync(s => s with { EnabledModuleIds = new List<string> { "clock", "music" } });
        Assert.Equal(1, _time.ActiveTimerCount);        // a second module appeared: rotation starts by itself
    }

    [Fact]
    public void Typing_pauses_rotation_and_resumes_with_a_full_interval()
    {
        _rotation.SetIslandVisible(true);
        _time.Advance(TimeSpan.FromSeconds(9));

        var lease = _interaction.Begin();
        Assert.Equal(0, _time.ActiveTimerCount);
        _time.Advance(TimeSpan.FromMinutes(2));
        Assert.Equal("clock", _nav.Current!.Id);

        lease.Dispose();
        Assert.Equal(1, _time.ActiveTimerCount);
        _time.Advance(TimeSpan.FromSeconds(9));
        Assert.Equal("clock", _nav.Current!.Id);
        _time.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal("resources", _nav.Current!.Id);
    }
}

public class InteractionServiceTests
{
    [Fact]
    public void Active_while_any_lease_is_held_and_events_fire_on_the_edges_only()
    {
        var service = new InteractionService();
        int events = 0;
        service.ActiveChanged += (_, _) => events++;

        var a = service.Begin();
        var b = service.Begin();
        Assert.True(service.IsActive);
        Assert.Equal(1, events);

        a.Dispose();
        Assert.True(service.IsActive);
        b.Dispose();
        Assert.False(service.IsActive);
        Assert.Equal(2, events);
    }

    [Fact]
    public void Disposing_a_lease_twice_does_not_release_someone_elses()
    {
        var service = new InteractionService();
        var a = service.Begin();
        var b = service.Begin();
        a.Dispose();
        a.Dispose();
        Assert.True(service.IsActive);
        b.Dispose();
        Assert.False(service.IsActive);
    }
}
