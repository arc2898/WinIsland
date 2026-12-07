using System.IO;
using System.Windows;
using System.Windows.Media.Animation;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Serilog;
using Serilog.Extensions.Logging;
using WinIsland.App.Controllers;
using WinIsland.App.Dock;
using WinIsland.App.Interop;
using WinIsland.App.Shell;
using WinIsland.App.ViewModels;
using WinIsland.App.Views;
using WinIsland.Core.Interfaces;
using WinIsland.Core.Models;
using WinIsland.Data.Todo;
using WinIsland.Modules.Clock;
using WinIsland.Modules.Music;
using WinIsland.Modules.Resources;
using WinIsland.Modules.Todo;
using WinIsland.Services.CursorTracking;
using WinIsland.Services.Display;
using WinIsland.Services.Media;
using WinIsland.Services.Monitoring;
using WinIsland.Services.Navigation;
using WinIsland.Services.Plugins;
using WinIsland.Services.Rotation;
using WinIsland.Services.Settings;
using WinIsland.Services.Shell;
using WinIsland.Services.Platform;

namespace WinIsland.App;

public partial class App : Application
{
    private static readonly string LogDirectory = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WinIsland", "logs");

    private SingleInstance? _single;
    private IHost? _host;
    private TrayIcon? _tray;
    private SettingsWindow? _settingsWindow;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // "WinIsland.exe --quit" asks the running copy to exit (setup and the uninstaller use it), then leaves.
        if (e.Args.Any(a => string.Equals(a, "--quit", StringComparison.OrdinalIgnoreCase)))
        {
            SingleInstance.SignalQuit();
            Shutdown();
            return;
        }

        // "WinIsland.exe --restore-all" puts back whatever a previous run changed (windows left out of sight, the hidden
        // Windows taskbar, the minimise animation), then leaves. The uninstaller runs it.
        if (e.Args.Any(a => string.Equals(a, "--restore-all", StringComparison.OrdinalIgnoreCase)))
        {
            DockController.RestoreEverything(null);
            Shutdown();
            return;
        }

        _single = new SingleInstance();
        if (!_single.IsFirst)
        {
            _single.SignalFirst();      // the running copy opens its settings window
            Shutdown();
            return;
        }

        try { await StartAsync(); }
        catch (Exception ex)
        {
            Log.Fatal(ex, "WinIsland failed to start");
            MessageBox.Show($"WinIsland could not start.\n\n{ex.Message}\n\nDetails are in:\n{LogDirectory}",
                "WinIsland", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    private async Task StartAsync()
    {
        Directory.CreateDirectory(LogDirectory);
        Log.Logger = new LoggerConfiguration()
            .MinimumLevel.Information()
            .WriteTo.File(Path.Combine(LogDirectory, "log-.txt"),
                rollingInterval: RollingInterval.Day, retainedFileCountLimit: 7)
            .CreateLogger();

        Log.Information("WinIsland {Version} starting on {OS}, {Runtime}, arguments [{Arguments}]",
            typeof(App).Assembly.GetName().Version, Environment.OSVersion.VersionString,
            System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription,
            string.Join(' ', Environment.GetCommandLineArgs().Skip(1)));

        // A resident tray app must not die because one module threw.
        DispatcherUnhandledException += (_, args) =>
        {
            Log.Error(args.Exception, "Unhandled UI exception");
            args.Handled = true;
        };
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            Log.Fatal(args.ExceptionObject as Exception, "Unhandled exception");
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            Log.Error(args.Exception, "Unobserved task exception");
            args.SetObserved();
        };

        // Must run once, before any animation is created.
        Timeline.DesiredFrameRateProperty.OverrideMetadata(
            typeof(Timeline), new FrameworkPropertyMetadata(60));

        bool firstRun = !File.Exists(JsonSettingsService.DefaultPath);
        var plugins = new PluginLoader(new SerilogLoggerFactory(Log.Logger).CreateLogger<PluginLoader>()).LoadAll();

        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { DisableDefaults = true });
        builder.Services.AddLogging(logging =>
        {
            logging.ClearProviders();
            logging.AddSerilog(Log.Logger, dispose: false);
        });
        Register(builder.Services, plugins);
        _host = builder.Build();

        var services = _host.Services;
        var settings = services.GetRequiredService<ISettingsService>();
        await settings.LoadAsync();
        await ApplyInstallerRequestAsync(settings);
        await _host.StartAsync();

        // The bar goes first: the island attaches to wherever the bar is, so it has to be placed before the island is.
        services.GetRequiredService<TopBarController>().Start();

        services.GetRequiredService<DockController>().Start();        // first: it also undoes what an older run left behind
        services.GetRequiredService<TaskbarCompanion>().Start();

        var controller = services.GetRequiredService<IslandController>();
        services.GetRequiredService<IslandViewModel>().SettingsRequested += (_, _) => ShowSettings();
        controller.Start();

        _tray = new TrayIcon(services.GetRequiredService<ILogger<TrayIcon>>(), "WinIsland",
            () => BuildTrayMenu(controller), controller.Toggle);
        _tray.Show();

        _ = services.GetRequiredService<IMediaSessionService>().StartAsync();
        MemoryTrimmer.Request();
        await services.GetRequiredService<SettingsEffects>().StartAsync();

        _single!.Listen(
            onActivate: () => Dispatcher.InvokeAsync(ShowSettings),
            onQuit: () => Dispatcher.InvokeAsync(() => Shutdown()));

        // Nothing is visible until the pointer hits the screen edge, so a first run says hello.
        if (firstRun)
        {
            controller.Show();
            ShowSettings();
        }
    }

    // Setup's "Start WinIsland when I sign in" task leaves a one-shot request. The settings file stays the source of
    // truth for the switch, so the request is turned into the setting here, before SettingsEffects brings the
    // registry in line with it.
    private static async Task ApplyInstallerRequestAsync(ISettingsService settings)
    {
        try
        {
            if (!InstallerRequest.TakeStartWithWindows() || settings.Current.StartWithWindows) return;

            Log.Information("Setup asked for WinIsland to start with Windows: turning that setting on");
            await settings.UpdateAsync(s => s with { StartWithWindows = true });
        }
        catch (Exception ex) { Log.Warning(ex, "Could not apply the start-with-Windows request left by setup"); }
    }

    private static void Register(IServiceCollection s, IReadOnlyList<IIslandModule> plugins)
    {
        s.AddSingleton(TimeProvider.System);

        s.AddSingleton<ISettingsService, JsonSettingsService>();
        s.AddSingleton<IMonitorService, MonitorService>();
        s.AddSingleton<IFullscreenDetector, FullscreenDetector>();
        s.AddSingleton<ICursorTrackingService, CursorTrackingService>();
        s.AddSingleton<INavigationService, NavigationService>();
        s.AddSingleton<IRotationService, RotationService>();
        s.AddSingleton<IInteractionService, InteractionService>();
        s.AddSingleton<IIslandAlerts, IslandAlerts>();
        s.AddSingleton<IResourceSampler, ResourceSampler>();
        s.AddSingleton<IAppIconProvider, AppIconProvider>();
        s.AddSingleton<IMediaSessionService, MediaSessionService>();
        s.AddSingleton<ITodoRepository, TodoRepository>();
        s.AddSingleton<IAutostartService, AutostartService>();
        s.AddSingleton<SettingsEffects>();

        s.AddSingleton<IUiDispatcher, WpfUiDispatcher>();
        s.AddSingleton<IHotkeyService, HotkeyService>();
        s.AddSingleton<IslandViewModel>();
        s.AddSingleton<IslandWindow>();
        s.AddSingleton<IslandController>();

        // The top bar. The island controller listens to the placement; only the bar's controller writes it.
        s.AddSingleton<TopBarPlacementHolder>();
        s.AddSingleton<ITopBarPlacement>(sp => sp.GetRequiredService<TopBarPlacementHolder>());
        s.AddSingleton<ISystemStatsService, SystemStatsService>();
        s.AddSingleton<TopBarViewModel>();
        s.AddSingleton<TopBarWindow>();
        s.AddSingleton<TopBarController>();
        s.AddSingleton<DockController>();
        s.AddSingleton<TaskbarCompanion>();
        s.AddTransient<SettingsViewModel>();
        s.AddTransient<SettingsWindow>();

        // Built-in modules, then whatever was found in the plugins folder.
        s.AddSingleton<IIslandModule, ClockModule>();
        s.AddSingleton<IIslandModule, ResourcesModule>();
        s.AddSingleton<IIslandModule, MusicModule>();
        s.AddSingleton<IIslandModule, TodoModule>();
        foreach (var plugin in plugins) s.AddSingleton<IIslandModule>(plugin);
    }

    private IReadOnlyList<TrayMenuItem> BuildTrayMenu(IslandController controller)
    {
        var settings = _host!.Services.GetRequiredService<ISettingsService>();
        return new[]
        {
            new TrayMenuItem("Show island", controller.Show),
            new TrayMenuItem("Settings\u2026", ShowSettings),
            new TrayMenuItem("Top bar",
                () => _ = settings.UpdateAsync(s => s with { TopBarEnabled = !s.TopBarEnabled }),
                settings.Current.TopBarEnabled),
            new TrayMenuItem("Dock",
                () => _ = settings.UpdateAsync(s => s with { DockEnabled = !s.DockEnabled }),
                settings.Current.DockEnabled),
            new TrayMenuItem("Magic lamp",
                () => _ = settings.UpdateAsync(s => s with { DockMagicLamp = !s.DockMagicLamp }),
                settings.Current.DockMagicLamp),
            new TrayMenuItem("Live minimized windows",
                () => _ = settings.UpdateAsync(s => s with { DockLiveMinimize = !s.DockLiveMinimize }),
                settings.Current.DockLiveMinimize),
            new TrayMenuItem("Stage Manager",
                () => _ = settings.UpdateAsync(s => s with { StageManager = !s.StageManager }),
                settings.Current.StageManager),
            new TrayMenuItem("Hide the Windows taskbar (optional)",
                () => _ = settings.UpdateAsync(s => s with { HideWindowsTaskbar = !s.HideWindowsTaskbar }),
                settings.Current.HideWindowsTaskbar),
            new TrayMenuItem("No dock: only add effects to the Windows taskbar",
                () => _ = settings.UpdateAsync(s => s with { DockMode = s.DockMode == DockMode.Own ? DockMode.Taskbar : DockMode.Own }),
                settings.Current.DockMode == DockMode.Taskbar),
            new TrayMenuItem("Write dock report\u2026", WriteDockReport),
            new TrayMenuItem("Start with Windows",
                () => _ = settings.UpdateAsync(s => s with { StartWithWindows = !s.StartWithWindows }),
                settings.Current.StartWithWindows),
            new TrayMenuItem("Open log folder", OpenLogFolder),
            TrayMenuItem.Separator,
            new TrayMenuItem("Exit WinIsland", () => Shutdown()),
        };
    }

    // Everything that matters when the dock misbehaves, in one text file: icons, windows, groups, where the taskbar is.
    private void WriteDockReport()
    {
        try
        {
            var path = _host!.Services.GetRequiredService<DockController>().WriteReport();
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("notepad.exe", $"\"{path}\"") { UseShellExecute = true });
        }
        catch (Exception ex) { Log.Warning(ex, "Could not write the dock report"); }
    }

    // The first thing to look at when something does not behave: what the island did and why.
    private static void OpenLogFolder()
    {
        try
        {
            Directory.CreateDirectory(LogDirectory);
            System.Diagnostics.Process.Start(
                new System.Diagnostics.ProcessStartInfo(LogDirectory) { UseShellExecute = true });
        }
        catch (Exception ex) { Log.Warning(ex, "Could not open the log folder {Folder}", LogDirectory); }
    }

    private void ShowSettings()
    {
        if (_host is null) return;
        if (_settingsWindow is not null)
        {
            if (_settingsWindow.WindowState == WindowState.Minimized) _settingsWindow.WindowState = WindowState.Normal;
            _settingsWindow.Activate();
            return;
        }

        var window = _host.Services.GetRequiredService<SettingsWindow>();
        window.Closed += (_, _) => _settingsWindow = null;
        _settingsWindow = window;
        window.Show();
        window.Activate();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try
        {
            _tray?.Dispose();
            if (_host is not null)
            {
                _host.Services.GetService<TaskbarCompanion>()?.Stop();     // windows and animation back first
                _host.Services.GetService<DockController>()?.Stop();
                _host.Services.GetService<TopBarController>()?.Stop();      // gives the reserved strip back to Windows
                _host.Services.GetService<IslandController>()?.Stop();
                _host.Services.GetService<ISettingsService>()?.FlushAsync().GetAwaiter().GetResult();
                _host.StopAsync().GetAwaiter().GetResult();
                _host.Dispose();
            }
        }
        catch (Exception ex) { Log.Error(ex, "Shutdown was not clean"); }
        finally
        {
            _single?.Dispose();
            Log.CloseAndFlush();
        }
        base.OnExit(e);
    }
}
