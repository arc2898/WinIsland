# Architecture

## Layers

```
App ──► Modules ──► Services ──► Core ◄── Data
 │          │           ▲
 └──────────┴───────────┘   (App wires everything together: the composition root is App.xaml.cs)
```

* **Core** has no Windows or WPF dependency. Contracts (`IIslandModule`, `INavigationService`, ...), models
  (`AppSettings`, `MediaInfo`, ...) and all logic that can be tested without Windows: `WheelStepper`, `HotkeyParser`,
  `ResourceMath`, `RollingWindow`, `IslandGeometry`, `LoopingModule`.
* **Services** talk to Windows: settings file, cursor polling, monitors, resource sampling, media session (WinRT SMTC),
  autostart, fullscreen detection, plugin loading. `NavigationService` and `RotationService` are plain logic that happen to
  live here.
* **Modules** are the four built-in `IIslandModule`s and their WPF views.
* **App** owns the windows, tray, hotkeys and the state machine (`IslandController`).

## One frame of life

1. `CursorTrackingService` polls the cursor at ~30 Hz on its own thread: edge zone? dwell long enough? button down
   (dragging a window)? fullscreen app in front?
2. It raises events; `IslandController` (UI thread) moves the state machine **Hidden ⇄ Collapsed ⇄ Expanded**.
3. On every state change the controller tells `NavigationService` and `RotationService` whether the island is visible.
   Only the **current module of a visible island is active**: hidden means no timers run (that is how idle CPU stays near zero).
4. `IslandWindow` animates width, height, corner radius and opacity of one `Border`. The window itself never resizes:
   it is a fixed 360×150 DIP, transparent, non-activating layered window, so animation does not fight the window manager.

## The top bar

A second window along the top of one monitor, with the island attached to its middle. It is written from Microsoft's
documentation of the app-bar protocol and the other Win32 calls it uses; no code was taken from other projects.

| Piece | Where | Job |
|---|---|---|
| `TopBarController` | `App/Controllers` | Decides whether the bar shows and where: reads the settings (a burst of changes is answered once, 150 ms later), asks the window to reserve the strip, shows or moves it, starts and stops the stats sampler, steps the bar behind a fullscreen app and back (`TopBarStacking` in `Core` decides: the shell's report and the cursor tracker's own check, and what the shell said is forgotten when the registration goes), re-registers after an Explorer restart, and tells the island to raise itself whenever the bar appears. Publishes the result as a `TopBarPlacement` (the approved rectangle and the monitor) through `TopBarPlacementHolder` / `ITopBarPlacement` (`Services/Shell`). The island controller listens to that placement; the information only ever flows from the bar to the island |
| `TopBarWindow` + `AppBar` | `App/Views`, `App/Interop` | A layered (`AllowsTransparency`), non-activating, topmost window, like the island. `AppBar` wraps `SHAppBarMessage`: register once (`ABM_NEW`), ask where (`ABM_QUERYPOS` with the whole monitor as the proposal), put the thickness back on the top edge the shell returned (`TopBarGeometry.ApproveTop`), `ABM_SETPOS`, then move the window to the approved rectangle. `ABM_REMOVE` gives the strip back when the bar is switched off or the app exits. The window procedure handles the shell's callback (fullscreen app started / ended, position changed), `WM_DISPLAYCHANGE` and the `TaskbarCreated` broadcast |
| `TopBarViewModel` | `App/ViewModels` | The texts: clock and date, CPU / memory / network, the music chip. It listens to the settings, the stats service and the media session only between `Start` and `Stop`, so a hidden bar costs nothing; everything the window binds to changes on the UI thread (the sources report from other threads and go through `IUiDispatcher.Post`). The clock timer re-arms itself shortly after every full second. Album art and app icons are decoded once per track / app and frozen |
| `TopBarZone` | `App/Controls` | A panel that lays out its children in priority order and drops what does not fit: `TopBarGeometry.Fit` admits items by priority and stops at the first that does not fit, so what remains is always the most important prefix. The left zone is clock (0), music (2), date (3); the right zone CPU (0), memory (1), network (2) |
| `TopBarGeometry` | `Core` | The arithmetic, pure and tested: bar thickness at a DPI, the rectangle after `ABM_QUERYPOS`, the island's rectangle on the bar, the room the bar leaves in its middle, `Fit` |
| `SystemStatsService` | `Services/Monitoring` | CPU, memory and network once a second, from a second, lighter `ResourceSampler` (rates come from the difference between two readings of one sampler, so sharing the Resources module's sampler would spoil both). Runs only while the bar shows the stats; the first reading is only a baseline |
| `AppIconProvider` | `Services/Shell` | The icon of the app behind a media session, as raw premultiplied BGRA pixels (`IconPixels`, so `Services` has no WPF type in it). It asks the shell first (packaged apps and every app with a Start menu entry are known there by their AppUserModelId) and falls back to the exe of a running process of that name. Each lookup runs on its own STA thread with a 3 s limit, because shell calls can block; the result is cached per app, a failure for one minute |

How the island attaches: while a placement exists, `IslandController` treats the pill as pinned (it is always there), turns
the edge hover strip off (the pill itself is the hover target), and positions the island window on the bar with
`TopBarGeometry.IslandWindowRect`. `IslandLayout.ForBar` makes the pill as tall as the bar leaves room for (bar height minus
two 4 DIP gaps), so the two always match. The island is a separate window above the bar in the z-order. Whenever the bar is
put on top of the other windows (a fullscreen app ended, or the bar was just switched on while the island was already up) it
tells the island to raise itself (`ITopBarPlacement.Raised`), otherwise the bar would cover it.

Things the bar does not do, on purpose, in this step: blur or acrylic (the window is layered, and a layered window cannot
take the DWM backdrop), clicks on its parts, and anything that follows the active window across monitors (an app bar belongs
to one monitor, so *Follow the active window* keeps it on the primary one).

## Modules

`IIslandModule` is the whole contract (see `WinIsland.Core/Interfaces/IIslandModule.cs`):

* `CollapsedText` + `CollapsedTextChanged`: the text on the pill; any thread.
* `CreateView()`: a **new** WPF element each time, UI thread.
* `ActivateAsync` / `DeactivateAsync`: start/stop work; run on the thread pool, serialised so they never overlap.

`ModuleBase` and `LoopingModule` (Core) remove the boilerplate; `LoopingModule` runs `Tick()` on a schedule while active and
waits for the last tick when deactivating.

## Threading rules

* Everything in `NavigationService`, `RotationService`, `InteractionService` and the controller is **UI thread only**.
* Timers and background work never touch them directly; they `IUiDispatcher.Post(...)`.
* Modules update their view models through `IUiDispatcher.Post(...)` as well, and so does `TopBarViewModel`
  (`SystemStatsService` raises its event on a thread-pool thread, the media session on its own).
* `TopBarController` is UI thread only; whatever reaches it from the shell or the settings is moved there first.

## Input

* **Wheel:** `PreviewMouseWheel` on the island; `WheelStepper` turns raw deltas into one step per scroll gesture, so a
  touchpad flick moves one module. A scrollable list under the pointer (Todo) gets the wheel instead.
* **← / →:** the island window never takes focus, so these are `RegisterHotKey` hotkeys held **only while the pointer is on
  the open island and nobody is typing**.
* **Typing (Todo):** clicking the add box takes an *interaction lease*. While any lease is held the island stays open,
  rotation pauses, the window becomes activatable and takes focus, and the arrow hotkeys are released. Ending the lease
  restores non-activating behaviour and gives focus back to the previous app.

## Decisions worth knowing

| Decision | Why | How to change it |
|---|---|---|
| Custom `Sparkline` / `UsageBar` instead of LiveCharts2 | Not buildable or measurable where this was written; SkiaSharp natives cost RAM against a tight budget. The controls are ~100 lines each and used by one view. | Replace the two controls in `ResourcesView.xaml`; nothing else depends on them. |
| Solid translucent backdrop, not Mica/Acrylic | WPF has no native Mica; DWM backdrops need an HWND-level hack that conflicts with a layered, per-pixel-alpha window. | Not planned. |
| Tray icon via `Shell_NotifyIcon`, not WinForms | Avoids loading WinForms (several MB) for one icon. | `Interop/TrayIcon.cs` |
| Arrow keys as temporary global hotkeys | The window must never steal focus, so it receives no key events. | See *Input* above. |
| GPU load from the "GPU Engine" PDH counters | Windows has no simple API; this is what Task Manager reads. Instances are re-read every 20 s because new processes bring new instances. | `Services/Monitoring/GpuCounter.cs` |
| Disk = used space of the system drive | Cheap and stable; activity-% needs another counter set. | `ResourceSampler.SampleDisk` |
| Plugins in their own `AssemblyLoadContext`, contract shared | Private dependencies cannot clash; interface types stay identical. | `Services/Plugins/PluginLoader.cs` |
| The top bar is an app bar (`SHAppBarMessage`), not a window that sits there | It is the documented way to own a strip of the screen: maximized windows stop below it and the work area shrinks, and the shell tells the bar about fullscreen apps. It has costs: a killed process cannot give the strip back, and the shell may refuse | **Reserve the space** off: the bar is then an ordinary topmost window (`TopBarController.Place`) |
| Layered window for the bar, no blur | Same reason as the island: per-pixel alpha is what makes the translucent look and the rounded pill work. A blurred bar needs a non-layered window type or an undocumented API | Not planned in this step; a "frosted" variant would be a separate window type |
| The bar has its own stats sampler | Rates are differences between consecutive readings of one sampler; two readers on one sampler would give each other wrong rates | `Services/Monitoring/SystemStatsService.cs` |
| Icons travel as `IconPixels`, not WPF images | Keeps `Services` free of WPF; the bar and the Music view build frozen images from the pixels on whatever thread asks | `Modules/Music/MusicImages.cs` |

## Resource budget: what is done for it

* No work while hidden; one polling thread (30 Hz) and nothing else.
* Module views are created on demand and released after the slide-out; module view models stay (so state is kept).
* Album art decodes at 128 px; the history buffers are 60 doubles.
* ReadyToRun on publish for startup time; no Generic Host defaults (no config files, no file watchers, no extra log providers).
* Not done / not measured: working set and startup time on a real machine.

## MSIX

`installer/build-msix.ps1` publishes self-contained, writes `AppxManifest.xml` (full-trust desktop app + a startup task
for "Start with Windows"), packs with `makeappx` and optionally signs. Packaged apps see `%APPDATA%` through MSIX file
virtualisation; reads fall through to the real folder, writes go to the package's private copy.

## Installer and uninstaller

`installer/WinIsland.iss` (Inno Setup) builds a per-user setup file with an uninstaller; `installer/build-setup.ps1` publishes
the app and runs the compiler (`installer/README.md` has the details). The app takes part in three small ways:

| Piece | Where | Why |
|---|---|---|
| Named kernel objects `Local\WinIsland.SingleInstance` (mutex), `.Activate` and `.Quit` (events) | `App/Shell/SingleInstance.cs` | Setup and the uninstaller find a running copy through the mutex. `.Activate` is "a second copy started: open Settings". `.Quit` is what `WinIsland.exe --quit` raises, so setup can close the app cleanly before it replaces or deletes the files |
| `--quit` switch | `App.OnStartup` | The copy that sends the signal uses a static call and never becomes "the first copy" itself, then leaves |
| One-shot registry request `HKCU\Software\WinIsland\EnableStartWithWindows` | `Services/Platform/InstallerRequest.cs`, applied in `App.ApplyInstallerRequestAsync` before `SettingsEffects.StartAsync` | `settings.json` is the source of truth for "Start with Windows": at every start `SettingsEffects` makes the Run key match it, so a Run value written by setup alone would be removed again at the first start. Setup writes both; the app turns the request into the setting once and deletes it |

The mutex name appears twice, in `SingleInstance.DefaultName` and as `AppMutex` in the script; both carry a comment saying so.
The uninstaller removes the Run value and `HKCU\Software\WinIsland` whoever wrote them, and deletes the two data folders
removed by default, so that nothing is left behind (a prompt that defaults to Yes; `/KEEPDATA` keeps it when silent).
