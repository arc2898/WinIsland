using System.Collections.Concurrent;
using Microsoft.Extensions.Logging.Abstractions;
using WinIsland.App.ViewModels;
using WinIsland.Core.Events;
using WinIsland.Core.Interfaces;
using WinIsland.Core.Models;
using WinIsland.Modules.Music;
using WinIsland.Modules.Todo;
using WinIsland.Services.Navigation;
using WinIsland.Services.Shell;
using WinIsland.Tests.Support;

namespace WinIsland.Tests;

public class IslandViewModelTests
{
    private readonly ConcurrentQueue<string> _log = new();

    private (IslandViewModel Vm, NavigationService Nav, FakeModule[] Modules) Create(AppSettings? settings = null, IUiDispatcher? ui = null)
    {
        var modules = new[] { new FakeModule("clock", 10, _log), new FakeModule("music", 30, _log) };
        var nav = new NavigationService(modules, new FakeSettings(settings), new InlineUi(), NullLogger<NavigationService>.Instance);
        return (new IslandViewModel(nav, ui ?? new InlineUi(), NullLogger<IslandViewModel>.Instance), nav, modules);
    }

    [Fact]
    public void Starts_on_the_first_module_with_its_view_and_pill_text()
    {
        var (vm, _, modules) = Create();
        Assert.Equal("clock", vm.CollapsedText);
        Assert.NotNull(vm.CurrentPage.View);
        Assert.Equal(0, vm.CurrentPage.Direction);
        Assert.Equal(1, modules[0].ViewsCreated);
        Assert.Equal(IslandState.Hidden, vm.State);
    }

    [Fact]
    public void Navigating_builds_a_new_view_with_the_direction_and_swaps_the_pill_text()
    {
        var (vm, nav, modules) = Create();
        var before = vm.CurrentPage.View;

        vm.Next();
        Assert.Equal("music", vm.CollapsedText);
        Assert.Equal(1, vm.CurrentPage.Direction);
        Assert.NotNull(vm.CurrentPage.View);
        Assert.False(ReferenceEquals(before, vm.CurrentPage.View));
        Assert.Equal("music", nav.Current!.Id);

        vm.Previous();
        Assert.Equal(-1, vm.CurrentPage.Direction);
        Assert.Equal(2, modules[0].ViewsCreated);      // every visit builds a fresh view
    }

    [Fact]
    public void The_pill_follows_the_current_modules_text_and_ignores_other_modules()
    {
        var (vm, _, modules) = Create();
        modules[0].ChangeText("10:43 PM");
        Assert.Equal("10:43 PM", vm.CollapsedText);

        modules[1].ChangeText("not on screen");        // a module that is not current must not touch the pill
        Assert.Equal("10:43 PM", vm.CollapsedText);

        vm.Next();                                     // music is current now, and shows its own latest text
        Assert.Equal("not on screen", vm.CollapsedText);
        modules[0].ChangeText("stale");                // a module we left is forgotten
        Assert.Equal("not on screen", vm.CollapsedText);
    }

    [Fact]
    public void A_text_change_that_is_already_queued_when_you_navigate_away_is_dropped()
    {
        var ui = new QueuedUi();
        var (vm, _, modules) = Create(ui: ui);

        modules[0].ChangeText("late");         // the clock raised it from a timer thread, the UI has not run it yet
        Assert.Equal(1, ui.Pending);
        vm.Next();                             // the user moves on first
        ui.Flush();                            // then the queued work finally runs

        Assert.Equal("music", vm.CollapsedText);   // it must not repaint the pill with the clock's text
    }

    [Fact]
    public void A_module_that_cannot_build_its_view_shows_a_message_instead_of_crashing()
    {
        var (vm, _, modules) = Create();
        modules[1].ThrowOnCreateView = true;
        vm.Next();

        Assert.Null(vm.CurrentPage.View);
        Assert.Equal("music failed to load", vm.CurrentPage.Message);
        vm.Previous();                                  // and the island keeps working
        Assert.NotNull(vm.CurrentPage.View);
    }

    [Fact]
    public void No_enabled_modules_says_so()
    {
        var (vm, _, _) = Create(new AppSettings { EnabledModuleIds = new List<string>() });
        Assert.Null(vm.CurrentPage.View);
        Assert.Contains("No modules enabled", vm.CurrentPage.Message);
        Assert.Equal("WinIsland", vm.CollapsedText);
    }

    [Fact]
    public void The_gear_asks_for_the_settings_window_once_per_press()
    {
        var (vm, _, _) = Create();
        object? sender = null;
        int asked = 0;
        vm.SettingsRequested += (s, _) => { sender = s; asked++; };

        vm.OpenSettingsCommand.Execute(null);
        Assert.Equal(1, asked);
        Assert.Same(vm, sender);

        vm.OpenSettingsCommand.Execute(null);
        Assert.Equal(2, asked);
    }

    [Fact]
    public void Pressing_the_gear_while_nobody_listens_is_harmless()
    {
        var (vm, _, _) = Create();
        vm.OpenSettingsCommand.Execute(null);
        Assert.Equal(IslandState.Hidden, vm.State);
    }

    [Fact]
    public void The_title_above_the_module_follows_the_current_module()
    {
        var (vm, _, _) = Create();
        Assert.Equal("clock", vm.CurrentTitle);              // the module's display name
        vm.Next();
        Assert.Equal("music", vm.CurrentTitle);
        vm.Previous();
        Assert.Equal("clock", vm.CurrentTitle);
    }

    [Fact]
    public void With_no_modules_there_is_no_title()
    {
        var (vm, _, _) = Create(new AppSettings { EnabledModuleIds = new List<string>() });
        Assert.Equal("", vm.CurrentTitle);
    }
}

public class SettingsViewModelTests
{
    private readonly ConcurrentQueue<string> _log = new();
    private readonly FakeSettings _settings = new();

    private SettingsViewModel Create()
    {
        var nav = new NavigationService(new IIslandModule[]
        {
            new FakeModule("clock", 10, _log), new FakeModule("music", 30, _log), new FakeModule("sample.uptime", 500, _log),
        }, _settings, new InlineUi(), NullLogger<NavigationService>.Instance);
        return new SettingsViewModel(_settings, nav, new FakeMonitors(), new InlineUi());
    }

    [Fact]
    public void Shows_the_current_settings()
    {
        var vm = Create();
        Assert.Equal(IslandPosition.TopCenter, vm.Position);
        Assert.Equal(85.0, vm.OpacityPercent, 6);
        Assert.Equal(100.0, vm.ScalePercent, 6);
        Assert.Equal(10, vm.RotationSeconds);
        Assert.Equal("Ctrl+Alt+I", vm.Hotkey);
        Assert.True(vm.AutoRotate);
        Assert.Equal(3, vm.Modules.Count);                         // every registered module, enabled or not
        Assert.True(vm.Modules.First(m => m.Id == "clock").IsEnabled);
        Assert.False(vm.Modules.First(m => m.Id == "sample.uptime").IsEnabled);   // a new plugin starts switched off
    }

    [Fact]
    public void Lists_the_monitors_with_sensible_names()
    {
        var vm = Create();
        Assert.Equal(4, vm.Monitors.Count);
        Assert.Equal("Primary monitor", vm.Monitors[0].Label);
        Assert.Equal("Follow the active window", vm.Monitors[1].Label);
        Assert.Equal("Display 1: 1920\u00D71080 (primary)", vm.Monitors[2].Label);
        Assert.Equal("Display 2: 2560\u00D71440", vm.Monitors[3].Label);
        Assert.Equal(MonitorMode.Primary, vm.SelectedMonitor!.Mode);
    }

    [Fact]
    public void Controls_write_straight_through_to_the_settings()
    {
        var vm = Create();
        vm.OpacityPercent = 50;
        vm.ScalePercent = 150;
        vm.Position = IslandPosition.TopRight;
        vm.Theme = AppTheme.Dark;
        vm.ClockFormat = ClockHourFormat.Hour24;
        vm.ActivationDwellMs = 350;

        Assert.Equal(0.5, _settings.Current.Opacity, 6);
        Assert.Equal(1.5, _settings.Current.Scale, 6);
        Assert.Equal(IslandPosition.TopRight, _settings.Current.Position);
        Assert.Equal(AppTheme.Dark, _settings.Current.Theme);
        Assert.Equal(ClockHourFormat.Hour24, _settings.Current.ClockFormat);
        Assert.Equal(350, _settings.Current.ActivationDwellMs);
    }

    [Fact]
    public void Choosing_a_specific_monitor_stores_its_device()
    {
        var vm = Create();
        vm.SelectedMonitor = vm.Monitors.First(m => m.Device == @"\\.\DISPLAY2");
        Assert.Equal(MonitorMode.Specific, _settings.Current.MonitorMode);
        Assert.Equal(@"\\.\DISPLAY2", _settings.Current.MonitorDeviceName);

        vm.SelectedMonitor = vm.Monitors[1];
        Assert.Equal(MonitorMode.FollowActive, _settings.Current.MonitorMode);
    }

    [Fact]
    public void A_valid_hotkey_is_applied_and_an_invalid_one_never_reaches_the_settings()
    {
        var vm = Create();

        vm.Hotkey = "Ctrl+Shift+K";
        Assert.Equal("Ctrl+Shift+K", _settings.Current.GlobalHotkey);
        Assert.Equal("Applied", vm.HotkeyStatus);

        vm.Hotkey = "K";                                 // no modifier: would hijack typing
        Assert.Equal("Ctrl+Shift+K", _settings.Current.GlobalHotkey);
        Assert.Contains("modifier", vm.HotkeyStatus);
        Assert.Equal("K", vm.Hotkey);                    // and what the user typed stays on screen

        vm.Hotkey = "  ";
        Assert.Null(_settings.Current.GlobalHotkey);
        Assert.Equal("Off", vm.HotkeyStatus);
    }

    [Fact]
    public void Accent_colour_accepts_hex_and_rejects_nonsense()
    {
        var vm = Create();
        vm.AccentText = "4cc2ff";
        Assert.Equal("#4CC2FF", _settings.Current.CustomAccentHex);

        vm.AccentText = "banana";
        Assert.Equal("#4CC2FF", _settings.Current.CustomAccentHex);
        Assert.Contains("Not a colour", vm.AccentStatus);

        vm.AccentText = "";
        Assert.Null(_settings.Current.CustomAccentHex);
    }

    [Fact]
    public void Module_check_boxes_edit_the_enabled_list_without_rebuilding_themselves()
    {
        var vm = Create();
        var clock = vm.Modules.First(m => m.Id == "clock");

        clock.IsEnabled = false;
        Assert.Contains("music", _settings.Current.EnabledModuleIds);
        Assert.DoesNotContain("clock", _settings.Current.EnabledModuleIds);
        Assert.True(ReferenceEquals(clock, vm.Modules.First(m => m.Id == "clock")));   // our own echo must not reload the list

        vm.Modules.First(m => m.Id == "sample.uptime").IsEnabled = true;
        Assert.Contains("sample.uptime", _settings.Current.EnabledModuleIds);
    }

    [Fact]
    public async Task Changes_made_elsewhere_show_up_in_the_window()
    {
        var vm = Create();
        await _settings.UpdateAsync(s => s with { Theme = AppTheme.Light, StartWithWindows = true, Opacity = 0.4 });
        Assert.Equal(AppTheme.Light, vm.Theme);
        Assert.True(vm.StartWithWindows);
        Assert.Equal(40.0, vm.OpacityPercent, 6);
    }

    [Fact]
    public void An_unusual_rotation_value_in_the_file_does_not_break_the_combo_box()
    {
        _settings.UpdateAsync(s => s with { RotationSeconds = 17 });
        var vm = Create();
        Assert.Equal(10, vm.RotationSeconds);            // the choices are 5/10/30/60: fall back to a listed one
    }

    [Fact]
    public void The_top_bar_controls_show_the_settings_without_writing_to_them()
    {
        var vm = Create();
        Assert.True(vm.TopBarEnabled);
        Assert.Equal(40.0, vm.TopBarHeight, 6);
        Assert.Equal(60.0, vm.TopBarOpacityPercent, 6);
        Assert.True(vm.TopBarReserveSpace);
        Assert.True(vm.TopBarShowClock);
        Assert.True(vm.TopBarShowMusic);
        Assert.True(vm.TopBarShowStats);
        Assert.Equal(0, _settings.Updates);                  // opening the window must not save anything
    }

    [Fact]
    public void The_top_bar_controls_write_straight_through_to_the_settings()
    {
        var vm = Create();
        vm.TopBarHeight = 47.6;                              // a slider gives fractions; the setting keeps whole DIPs
        vm.TopBarOpacityPercent = 35;
        vm.TopBarReserveSpace = false;
        vm.TopBarShowClock = false;
        vm.TopBarShowMusic = false;
        vm.TopBarShowStats = false;

        Assert.Equal(48, _settings.Current.TopBarHeight);
        Assert.Equal(0.35, _settings.Current.TopBarOpacity, 6);
        Assert.False(_settings.Current.TopBarReserveSpace);
        Assert.False(_settings.Current.TopBarShowClock);
        Assert.False(_settings.Current.TopBarShowMusic);
        Assert.False(_settings.Current.TopBarShowStats);
        Assert.True(_settings.Current.TopBarEnabled);        // each control changes its own setting only
    }

    [Fact]
    public void The_free_island_controls_apply_only_while_the_bar_is_off()
    {
        var vm = Create();
        var raised = new List<string?>();
        vm.PropertyChanged += (_, e) => raised.Add(e.PropertyName);
        Assert.False(vm.IslandIsFree);

        vm.TopBarEnabled = false;

        Assert.True(vm.IslandIsFree);
        Assert.Contains("IslandIsFree", raised);             // so the disabled controls re-evaluate
        Assert.False(_settings.Current.TopBarEnabled);

        vm.TopBarEnabled = true;
        Assert.False(vm.IslandIsFree);
        Assert.True(_settings.Current.TopBarEnabled);
    }

    [Fact]
    public async Task The_top_bar_controls_follow_changes_made_elsewhere_without_echoing_them_back()
    {
        var vm = Create();
        await _settings.UpdateAsync(s => s with { TopBarEnabled = false, TopBarHeight = 52, TopBarOpacity = 0.9, TopBarShowMusic = false });

        Assert.False(vm.TopBarEnabled);
        Assert.True(vm.IslandIsFree);
        Assert.Equal(52.0, vm.TopBarHeight, 6);
        Assert.Equal(90.0, vm.TopBarOpacityPercent, 6);
        Assert.False(vm.TopBarShowMusic);
        Assert.Equal(1, _settings.Updates);                  // only the test's own write: showing the change wrote nothing
    }
}

public class TodoViewModelTests
{
    private readonly InteractionService _interaction = new();

    private TodoViewModel Create(FakeTodoRepository repo) => new(repo, _interaction, NullLogger.Instance);

    [Fact]
    public async Task Refresh_loads_open_tasks_first_and_reports_the_counts()
    {
        var vm = Create(new FakeTodoRepository(("done one", true), ("open a", false), ("open b", false)));
        (int Open, int Total)? counts = null;
        vm.CountsChanged += (open, total) => counts = (open, total);

        await vm.RefreshAsync();

        Assert.Equal(new[] { "open b", "open a", "done one" }, vm.Items.Select(i => i.Title));
        Assert.Equal((2, 3), counts!.Value);
        Assert.Equal("2 open \u00B7 1 done", vm.HeaderText);
        Assert.True(vm.HasCompleted);
        Assert.False(vm.IsEmpty);
    }

    [Fact]
    public async Task An_empty_list_says_so()
    {
        var vm = Create(new FakeTodoRepository());
        await vm.RefreshAsync();
        Assert.True(vm.IsEmpty);
        Assert.Equal("Nothing to do", vm.HeaderText);
        Assert.False(vm.HasCompleted);
    }

    [Fact]
    public async Task Adding_trims_clears_the_box_and_ignores_blank_input()
    {
        var repo = new FakeTodoRepository();
        var vm = Create(repo);

        vm.NewTitle = "   ";
        vm.AddCommand.Execute(null);
        await Task.Delay(30);
        Assert.Empty(await repo.GetAllAsync());

        vm.NewTitle = "  call mum  ";
        vm.AddCommand.Execute(null);
        Assert.True(await Wait.Until(() => vm.Items.Count == 1));
        Assert.Equal("call mum", vm.Items[0].Title);
        Assert.Equal("", vm.NewTitle);
    }

    [Fact]
    public async Task Ticking_a_task_saves_it_and_moves_it_to_the_bottom()
    {
        var vm = Create(new FakeTodoRepository(("first", false), ("second", false)));
        await vm.RefreshAsync();
        Assert.Equal("second", vm.Items[0].Title);

        vm.Items[0].IsDone = true;
        Assert.True(await Wait.Until(() => vm.Items[0].Title == "first"));
        Assert.True(vm.Items[1].IsDone);
        Assert.Equal("1 open \u00B7 1 done", vm.HeaderText);
    }

    [Fact]
    public async Task Loading_does_not_write_back_to_the_database()
    {
        var repo = new FakeTodoRepository(("a", true), ("b", false));
        var vm = Create(repo);
        await vm.RefreshAsync();
        await vm.RefreshAsync();
        Assert.Equal(new[] { "b", "a" }, vm.Items.Select(i => i.Title));    // unchanged: no feedback loop reordering things
    }

    [Fact]
    public async Task Delete_and_clear_completed()
    {
        var vm = Create(new FakeTodoRepository(("a", true), ("b", false), ("c", true)));
        await vm.RefreshAsync();

        vm.ClearCompletedCommand.Execute(null);
        Assert.True(await Wait.Until(() => vm.Items.Count == 1));
        Assert.Equal("b", vm.Items[0].Title);

        vm.Items[0].DeleteCommand.Execute(null);
        Assert.True(await Wait.Until(() => vm.Items.Count == 0));
        Assert.True(vm.IsEmpty);
    }

    [Fact]
    public async Task A_failing_database_leaves_the_list_alone_and_does_not_throw()
    {
        var repo = new FakeTodoRepository(("a", false));
        var vm = Create(repo);
        await vm.RefreshAsync();

        repo.Fail = true;
        await vm.RefreshAsync();
        vm.NewTitle = "x";
        vm.AddCommand.Execute(null);
        await Task.Delay(50);
        Assert.Single(vm.Items);
    }

    [Fact]
    public void Editing_holds_the_island_open_exactly_once_until_it_ends()
    {
        var vm = Create(new FakeTodoRepository());
        Assert.False(_interaction.IsActive);

        vm.BeginEditing();
        vm.BeginEditing();                    // clicking the box twice must not take two leases
        Assert.True(_interaction.IsActive);

        vm.EndEditing();
        Assert.False(_interaction.IsActive);
        vm.EndEditing();                      // harmless
    }
}

public class TodoModuleTests
{
    [Fact]
    public async Task The_pill_shows_the_open_count_as_soon_as_the_list_has_loaded()
    {
        var module = new TodoModule(new FakeTodoRepository(("a", false), ("b", false), ("c", true)), new InlineUi(),
            new InteractionService(), NullLogger<TodoModule>.Instance);

        Assert.True(await Wait.Until(() => module.CollapsedText == "2 tasks"));
        Assert.Equal("todo", module.Id);
        Assert.Equal(40, module.Order);
    }

    [Fact]
    public async Task Deactivating_while_typing_releases_the_island()
    {
        var interaction = new InteractionService();
        var module = new TodoModule(new FakeTodoRepository(), new InlineUi(), interaction, NullLogger<TodoModule>.Instance);
        await module.ActivateAsync(CancellationToken.None);
        await module.DeactivateAsync();
        Assert.False(interaction.IsActive);
    }
}

public class MusicViewModelTests
{
    private static MediaInfo Track(bool playing = true, int position = 60, int duration = 240, string artist = "Band", string source = "Spotify") =>
        new("Song", artist, "Album", playing, TimeSpan.FromSeconds(position), TimeSpan.FromSeconds(duration),
            new DateTimeOffset(2026, 9, 30, 12, 0, 0, TimeSpan.Zero), true, true, true, null, source);

    private static readonly DateTimeOffset Noon = new(2026, 9, 30, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Shows_the_track_and_how_far_along_it_is()
    {
        var vm = new MusicViewModel(new FakeMedia());
        vm.Apply(Track(), null, Noon.AddSeconds(30));

        Assert.True(vm.HasMedia);
        Assert.Equal("Song", vm.Title);
        Assert.Equal("Band \u00B7 Spotify", vm.Subtitle);
        Assert.True(vm.IsPlaying);
        Assert.Equal(0.375, vm.Progress, 6);                   // 90 s of 240 s
        Assert.Equal("1:30", vm.ElapsedText);
        Assert.Equal("4:00", vm.DurationText);
    }

    [Fact]
    public void Tick_moves_the_progress_while_playing_and_not_while_paused()
    {
        var vm = new MusicViewModel(new FakeMedia());
        var playing = Track();
        vm.Apply(playing, null, Noon);
        vm.Tick(playing, Noon.AddSeconds(60));
        Assert.Equal("2:00", vm.ElapsedText);

        var paused = Track(playing: false);
        vm.Apply(paused, null, Noon);
        vm.Tick(paused, Noon.AddSeconds(60));
        Assert.Equal("1:00", vm.ElapsedText);
    }

    [Fact]
    public void No_media_returns_to_the_empty_state_and_disables_the_buttons()
    {
        var vm = new MusicViewModel(new FakeMedia());
        vm.Apply(Track(), null, Noon);
        vm.Apply(null, null, Noon);

        Assert.False(vm.HasMedia);
        Assert.Equal("Nothing playing", vm.Title);
        Assert.False(vm.CanPlayPause);
        Assert.False(vm.CanNext);
        Assert.Equal(0.0, vm.Progress, 6);
    }

    [Fact]
    public void A_live_stream_without_a_length_has_no_progress_bar()
    {
        var vm = new MusicViewModel(new FakeMedia());
        vm.Apply(Track(duration: 0), null, Noon);
        Assert.Equal(0.0, vm.Progress, 6);
        Assert.Equal("", vm.DurationText);
    }

    [Fact]
    public void The_buttons_talk_to_the_media_service()
    {
        var media = new FakeMedia();
        var vm = new MusicViewModel(media);
        vm.PlayPauseCommand.Execute(null);
        vm.NextCommand.Execute(null);
        vm.NextCommand.Execute(null);
        vm.PreviousCommand.Execute(null);
        Assert.Equal((1, 2, 1), (media.PlayPauses, media.Nexts, media.Previouses));
    }

    [Fact]
    public void Subtitle_falls_back_to_the_album_when_nothing_else_is_known()
    {
        Assert.Equal("Album", MusicViewModel.Describe(new MediaInfo("T", "", "Album", true, default, default, default, false, false, false, null, null)));
        Assert.Equal("Band", MusicViewModel.Describe(Track(source: "")));
    }

    private static System.Windows.Media.ImageSource Picture()
    {
        var picture = MusicImages.FromPixels(new IconPixels(2, 2, new byte[16]));
        Assert.NotNull(picture);
        return picture!;
    }

    [Fact]
    public void The_apps_icon_takes_the_place_of_missing_album_art_and_becomes_a_badge_on_art()
    {
        var vm = new MusicViewModel(new FakeMedia());
        var art = Picture();
        var icon = Picture();

        vm.Apply(Track(), art, Noon, icon);                    // art and icon: the icon sits on the art's corner
        Assert.Same(art, vm.Thumbnail);
        Assert.Same(icon, vm.AppIcon);
        Assert.False(vm.ShowIconAsArt);
        Assert.True(vm.ShowIconBadge);

        vm.Apply(Track(), null, Noon, icon);                   // no art: the icon is the picture
        Assert.Null(vm.Thumbnail);
        Assert.Same(icon, vm.AppIcon);
        Assert.True(vm.ShowIconAsArt);
        Assert.False(vm.ShowIconBadge);

        vm.Apply(Track(), art, Noon);                          // art, no icon found
        Assert.Null(vm.AppIcon);
        Assert.False(vm.ShowIconAsArt);
        Assert.False(vm.ShowIconBadge);

        vm.Apply(Track(), null, Noon);                         // neither
        Assert.False(vm.ShowIconAsArt);
        Assert.False(vm.ShowIconBadge);
    }

    [Fact]
    public void When_playback_ends_no_icon_is_left_behind()
    {
        var vm = new MusicViewModel(new FakeMedia());
        vm.Apply(Track(), null, Noon, Picture());
        Assert.True(vm.ShowIconAsArt);

        vm.Apply(null, null, Noon);
        Assert.Null(vm.AppIcon);
        Assert.False(vm.ShowIconAsArt);
        Assert.False(vm.ShowIconBadge);
    }
}
