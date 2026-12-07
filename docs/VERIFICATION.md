# What was verified, and what was not

This code was written on **Linux, without Windows, without NuGet access and without the Windows Desktop SDK**, so most
of it could only be checked against hand-written stand-ins for the Windows APIs. Two rounds on the project owner's own
Windows machine have shown what that catches and what it cannot. A third round (the installer) and a fourth (the top bar)
have had no Windows run at all. `docs/verification-log.txt` is the raw output.

| Round | What happened | Where it stands |
|---|---|---|
| 1. First Windows build | The six production projects and the sample plugin compiled (0 errors, 0 warnings). `WinIsland.Tests` did not (23 errors, 6 warnings, all test code) | Fixed in the previous revision |
| 2. First run | The owner reports the build worked and the app installed, **but the island (the pill) never appeared, with any setting** | Two bugs found by reading the code and fixed. **Not compiled and not run by me: a `./build.ps1` and a look at the screen are the check.** The owner's only message since, "This was good", I read as "the island appears now"; I did not get that confirmed, so this stays listed as unconfirmed |
| 3. Installer and uninstaller | The owner asked for an uninstaller together with an installer | Built, and exercised under Wine against a stand-in app (82 checks, all pass; see *Round 3*). **Never run on Windows and never with the real exe: `./installer/build-setup.ps1` and steps 11-14 of the smoke test are the check** |
| 4. The top bar (phase 1 of 3) | The owner asked for a translucent full-width top bar with the island attached to it, showing the time, the music and CPU / memory / network | Built, compiled against stand-ins, 322 tests run and 95 deliberate bugs caught (see *Round 4*). **Never run on Windows: steps 15-26 of the smoke test are the check.** Phases 2 and 3 (weather and controls, the apps-only taskbar) are not started and wait for you to see this one |

## Round 2: why the island never appeared

| # | Where | What was wrong | Effect |
|---|---|---|---|
| 1 | `IslandWindow.Tween` | Every animation was built with `BeginTime = delay`, and `delay` is `null` when no delay is wanted. In WPF a null `BeginTime` does not mean "no delay": Microsoft's reference says *"a null value means the timeline never plays"*. WPF accepts such an animation without complaint and simply never runs it | Before it shows the window, `ApplyState` sets the island to opacity 0 and relies on a fade-in to 1. The fade never ran, so Windows showed a fully transparent window. Every route that shows the island (hover, hotkey, tray, "Keep the small pill on screen", the first-run hello) goes through this method, which is why no setting made any difference. The **Animations** switch is the one exception: it takes a different branch that assigns the values directly (that is a conclusion from reading the code, not something I ran) |
| 2 | `ClockView.xaml` | `FontWeight="SemiLight"`. That name exists in WinUI/UWP, not in WPF (`FontWeights` has Thin, ExtraLight, UltraLight, Light, Normal, Regular, Medium, DemiBold, SemiBold, Bold, ExtraBold, UltraBold, Black, Heavy, ExtraBlack, UltraBlack). The XAML compiler does not check the value, so the build was clean; the exception comes when the view is created | `IslandViewModel.BuildPage` catches it, so the app still starts. The log gets `Module clock failed to create its view` and the first page, the Clock, reads "Clock failed to load". With bug 1 alone fixed, the island would have opened on an error message |

**Why the earlier checks could not see either.** The stand-in for WPF's animation classes only stored values; nothing
ever played an animation. A compiler cannot know what `null` means to WPF. The tests do not render anything. And the XAML
cross-check verified names, bindings and resources, not whether attribute values convert. These are the same kind of
problem as the `System.IO` implicit-usings difference in round 1: behaviour of the real framework that a stand-in
reproduces only as far as someone thought to copy it.

### What changed

* **`IslandAnimation.EaseTo`** (new, `WinIsland.App/Views/IslandAnimation.cs`) builds every island animation; a missing
  delay becomes `TimeSpan.Zero`. Three tests (`IslandAnimationTests`) keep it that way and run in `./build.ps1`.
* **A backstop in `IslandWindow.EnsureSettled`.** About 0.6 s after every transition the window checks that it really is
  visible and at full size (or gone, for Hidden). If not, it applies the end state directly and logs a warning. Whatever
  else goes wrong with animations, the island still ends up where it was asked to be.
* **`ClockView.xaml`**: `SemiLight` → `Light`.
* **Logging**, so the next problem can be diagnosed from a file instead of a guess (`%LOCALAPPDATA%\WinIsland\logs`):
  a start-up banner; `Island ready: …` with the settings in force; `Island window placed at …` with monitor, work area,
  DPI and scale; every state change (`Island Hidden -> Expanded …`); fullscreen suppression turning on and off; and, for
  the first 8 transitions, `Island window after the transition: state=… opacity=… native visible=… rect=… exstyle=…`,
  which is what **Windows itself** reports for the window (WPF's own view of it can be wrong).
* **Tray menu → Open log folder.**
* **`tools/xamlvalues.py`**: the checker that finds attribute values WPF only converts at run time (bad `FontWeight`,
  enum names, colours, thicknesses, grid lengths). It is also a step in `.github/workflows/build.yml`.

### If the island still does not appear

Tray icon → **Open log folder**, open the newest `log-*.txt`, and read the lines that start with `Island`:

| What the log says | What it means |
|---|---|
| No `Island ready` line | The controller never started. Look for `WinIsland failed to start` or `Unhandled UI exception` above it |
| `Fullscreen check: the island is held back` | Windows believes a fullscreen app or a presentation is in front. Untick *Stay away from fullscreen apps and games*, or leave that app |
| `Island Hidden -> Collapsed` (or `Expanded`) and then `native visible=False` | The window was never shown |
| `native visible=True` with a `rect=` that is outside your screen | Placement or DPI problem. Send me the whole `placed at` line and the `rect` |
| `native visible=True`, on screen, `opacity=0` plus `The animations did not reach their end state` | The animation engine misbehaved; the backstop then applied the end state. The island should be visible from that moment |
| All of the above look right and you still see nothing | Send the log. Something drawn on top of the island (a full-screen overlay, a remote-desktop session) is the next suspect |

## Round 3: installer and uninstaller

New: `installer/WinIsland.iss` (an Inno Setup 6.3 script), `installer/build-setup.ps1` and `installer/README.md`. Changed in the
app, in three small places (`docs/ARCHITECTURE.md`, *Installer and uninstaller*): `SingleInstance` gained a `.Quit` event and a
static `SignalQuit`, `App` handles `WinIsland.exe --quit`, and a one-shot registry request turns "Start with Windows" on at the
first start (`InstallerRequest`). Eight tests were added: 4 `SingleInstanceTests`, 4 `InstallerRequestTests`.

### How it was checked

Still no Windows, but two things turned out to be available: the real Inno Setup compiler (6.3.1, the npm package
`innosetup-compiler`) runs under Wine 9, and PowerShell 7.4 runs on Linux. A small C program (not shipped) stands in for
`WinIsland.exe`: same mutex and event names, same `--quit` switch, same handling of the one-shot request, and it logs what
happens. The real `build-setup.ps1` packaged it with the real compiler, and the resulting setup file and uninstaller were run
under Wine, once by script (silent switches, plus scripted clicks on a virtual screen for the wizard) and once by hand with
screenshots of every wizard page and both uninstall prompts.

| | Scenario | What the checks showed |
|---|---|---|
| A | Fresh silent install, startup + desktop-shortcut tasks | Files (without `.pdb`), both Start-menu links, desktop shortcut, Run value (quoted install path), one-shot request, Installed-apps entry with name, version and publisher; the app is not launched; when the stand-in app starts it consumes the request |
| B | Silent upgrade while the app runs and understands `--quit` | Setup asks, the app exits cleanly, files are replaced, no `taskkill`, the app is started again |
| C | The same, but the app ignores `--quit` | After 6 s setup ends it with `taskkill` (with the account filter first; Wine's `taskkill` rejects `/FI`, so the retry without it did the work), installs, starts it again |
| C2 | First install while a copy from another folder runs (the zip or MSIX case) | No `--quit` attempt (there is no installed exe to ask with), `taskkill`, install, the installed copy starts |
| H | A process holds the mutex but can neither be asked nor ended | Exit code 7; nothing installed; no registry entries written |
| D | Silent uninstall while the app runs | The app is asked to quit; files, the `Programs` folder setup created, Start-menu group, shortcut, Run value, `HKCU\Software\WinIsland` and the Installed-apps entry are gone; settings, plugins, to-do list and logs are kept |
| E | Installed without the startup task, the app wrote its own Run value, silent uninstall (removes data by default) | The app's Run value is removed; both data folders are deleted |
| F | Interactive wizard | Welcome, folder, tasks (startup ticked, desktop shortcut not), ready, finish; *Launch WinIsland* starts the app; the setup process exits |
| G | Interactive uninstall | Confirmation, then "Do you also want to delete your WinIsland settings, to-do list and logs?" with **No** pre-selected: Enter keeps the data; the app was closed first |

Result: **82 checks, 82 passed** (`docs/verification-log.txt`, section 14). The first run of the suite failed 4 checks. All four
were my script looking at the result before the uninstaller's temporary second copy had finished; the script was fixed, the
installer was not touched. That behaviour is real and is mentioned in `installer/README.md`.

Also run:

* **PowerShell parse:** `build.ps1`, `installer/build-msix.ps1` and `installer/build-setup.ps1`, 0 parse errors (PowerShell
  7.4.6's parser; `build-setup.ps1` was also searched for PowerShell-7-only syntax, because it has to run on Windows
  PowerShell 5.1: none).
* **`build-setup.ps1`, end to end except `dotnet publish`** (`-SkipPublish`, compiler under Wine): finds the compiler with
  `-Iscc` and on `PATH`; a wrong `-Iscc`, no compiler, no published exe and no `<Version>` each stop with a clear message; version
  `2.0` becomes `2.0.0.0` and `WinIsland-Setup-2.0.exe`.
* **`SingleInstance` and its four tests, run on Linux.** .NET on Unix does not support named events, so the run used a small
  in-process stand-in for them. 4 pass, and 3 deliberate bugs (quit index wrong, quit never sent, activation ignored) each make
  the right test fail. That checks the listener, quit and dispose logic, not the Windows kernel objects.
* **Compiler:** the four new BCL-only C# files compile with the real C# compiler (the tests against an xUnit stub); the WPF
  part of `App.xaml.cs` was only syntax-parsed.

### Not verified (round 3)

1. **The real `WinIsland.exe` has never been packaged or installed.** `dotnet publish` of the WPF app cannot run here. The
   stand-in speaks the same protocol, but what the real app does on `--quit` is only what the C# says, and the C# was run in
   part (the `SingleInstance` logic, above), never as a whole app.
2. **Windows behaviour that Wine does not reproduce faithfully.** `taskkill /FI "USERNAME eq ..."` (Wine's `taskkill` rejects
   `/FI`, so what ran was the fallback without it; the quoting of the filtered command line was checked with a test program,
   not with Windows' `taskkill`); `runasoriginaluser`; how Settings > Apps shows the entry and its icon; SmartScreen and antivirus
   reaction to an unsigned setup file; AppLocker or similar policies; a real Start menu.
3. **`InstallerRequest` has not run at all.** There is no Windows registry here. The code is eight lines and the Wine scenarios
   exercised the same protocol only through the stand-in. Its four tests have never run.
4. **None of the eight new tests has run under xUnit.** Four ran in the hand-written runner described above.
5. **Size and build time of the real setup file** (self-contained payload, `lzma2/max`): not measured.
6. **Not tried:** an upgrade from the MSIX or zip builds with the real app; Windows on ARM; a non-English Windows (the wizard is
   English only); a per-machine install (the script is per-user only); installing into a folder with spaces or non-ASCII characters.

## Round 4: the top bar (phase 1)

New: the translucent bar across the top of the screen with the island attached to its middle (`TopBarController`,
`TopBarWindow`, `AppBar`, `TopBarViewModel`, `TopBarZone`), its clock, music chip and CPU / memory / network readings, the
app icon on the music chip (`AppIconProvider`), the gear and title on the island, the `TopBar*` settings and a "Top bar"
section in Settings. Against the last delivery that is 18 production files added and 17 changed (about 2,100 lines net), with
no new package and no new project. `docs/ARCHITECTURE.md`, *The top bar*, describes it. It is written from Microsoft's
documentation of the app-bar protocol and the other Win32 calls it uses; no code was taken from other projects.

### How it was checked

Same limits as before: no Windows, no WPF, no NuGet. This round the stand-in rig was extended so that the view-model code and
the bar's decisions are *run*, not only compiled, and then attacked with deliberate bugs. The rigs live in the sandbox and are
not part of the zip.

| Check | Result |
|---|---|
| The five production projects compiled with a real C# compiler against hand-written stand-ins for WPF, WinRT, Serilog, SQLite and the MVVM Toolkit (a script emulates the toolkit's generated members, following the toolkit's documented rules for property setters and commands) | 0 errors, 0 warnings |
| The app's real registrations (`App.Register`) validated by Microsoft's container with `ValidateOnBuild` | 40 registrations, every constructor satisfiable, no cycles |
| **Pure tests** (Core, the Windows-free parts of Services, pure module logic) on the real .NET 8 runtime | **248 pass** |
| **View-model tests** (settings, island, music, top bar) on the stand-ins, with a fake clock, fake sources and a stepped stand-in for the UI thread | **74 pass** |
| Syntax parse of every C# file (tree-sitter grammar) | 105 files, 11,488 lines, 0 errors |
| `tools/xamlvalues.py`, `tools/bindingcheck.py`, `tools/xamlrefs.py` on all XAML | 0 bad attribute values (8 files), 0 binding problems, 0 reference problems (resource keys defined before use, duplicate keys and names, trigger targets). Each checker was shown to fail on seeded errors |
| **Deliberate bugs, one at a time, in a copy of the code**: pure logic (bar geometry, text formats, icon pixel maths, the stats sampler, the placement holder, the fullscreen-stacking rule) | **26 of 26 make a test fail** |
| The same for the view models (the bar's, the settings', the island's, the music view's) | **53 of 53 make a test fail** |
| The same for the compile rig itself (misspelt members, missing usings, a service left out of the registrations, a changed signature, a renamed `x:Name`, ...) | **16 of 16 are noticed** |

A deliberate-bug run only shows that the tests can see the mistakes someone thought to plant; it says nothing about the
ones nobody thought of.

What the checking found in my own work, and what was done about it:

| # | Found by | What | Fix |
|---|---|---|---|
| 1 | Reading the code, then a test written to model it | **The bar's clock could freeze.** A real timer that is due at once can run its first tick on a pool thread *before* `Start` has stored the timer; the tick then finds no timer to arm for the next second and the clock stands still until the bar is switched off and on | The timer is created idle, stored, and only then started. The test failed on the old code and passes on the new |
| 2 | Reading the code | **Old numbers on the bar.** Switching CPU / memory / network off and on again (or the bar itself) showed the last readings from before for about 1.25 s, until the sampler's first fresh one | Dashes until a fresh reading arrives, the newest reading at once when the sampler never stopped. 3 tests |
| 3 | Reading the code | **The bar could cover the island.** Two topmost windows: a window that is shown lands on top of the others. With the island already up (*Keep the small pill on screen*, or the bar switched on again within the island's 1.5 s linger) the bar would have been shown above the island's pill | The bar tells the island to raise itself whenever it appears. **One call in `TopBarController.Place`; the controller cannot run here, so this is not tested** |
| 4 | Reading the code | **The bar could stay behind every window.** The shell reports "fullscreen app ended" only to a bar that is registered with it. If the registration was dropped in between (bar switched off, *Reserve the space* switched off, Explorer restarted) the report never came and the remembered "a fullscreen app is in front" kept the bar at the bottom | The rule moved into a small tested class (`TopBarStacking`) that forgets the shell's report when the registration goes. 10 tests, 5 deliberate bugs. **The three calls that use it in the controller are not tested** |
| 5 | The deliberate-bug run | **A test that passed for the wrong reason.** "No picture after playback ends" asserted `null` for a picture that had never been set | The test now sets a picture first. All 53 are caught |
| 6 | The deliberate-bug run | A planted mistake in the clock's re-arm time made the fake clock loop for ever (a hung test run says nothing) | The fake clock and the racing timer fail with a message when a timer re-arms itself for "now" over and over |

### Not verified (round 4)

1. **Whether the shell accepts the bar.** `SHAppBarMessage` is called in the order Microsoft's page *Using Application
   Desktop Toolbars* gives (register once with `ABM_NEW`, `ABM_QUERYPOS` with the whole monitor as the proposal, put the
   thickness back on the edge the shell returned because "the system adjusts the rectangle purely by rectangle subtraction",
   `ABM_SETPOS`, then move the window to what `ABM_SETPOS` returned). The same page asks for `ABM_ACTIVATE` and
   `ABM_WINDOWPOSCHANGED` on the matching window messages, for a fresh query / set on `ABN_POSCHANGED`, and for the bar to
   drop to the bottom of the z-order on `ABN_FULLSCREENAPP`; all of that is implemented. The struct layout is the documented
   one and the process is per-monitor DPI aware (the manifest says `PerMonitorV2`), so the coordinates are physical pixels.
   Nothing has ever called the real function. Whether maximized windows really stop below the bar, and whether the work area
   shrinks, is what step 16 of the smoke test shows.
2. **What happens to the reserved strip when WinIsland is killed** (End task, `taskkill`, a crash). The documentation says an
   app bar "should always send ABM_REMOVE" before it exits, and is silent about a process that ends without doing so. I expect
   the strip to stay reserved until Explorer restarts or you sign out; I could not try it. `installer/README.md` and the README's troubleshooting say what to do.
3. **The icon lookup** for the music chip: the shell call that turns an AppUserModelId into pixels (`IShellItemImageFactory`
   on its own STA thread), the fallback through a running process's exe, and the conversion of the bitmap it returns. The
   signatures match Microsoft's pages for `SHCreateItemFromParsingName` and `IShellItemImageFactory::GetImage`, which also says
   the call must not be made on a UI thread (it is not: every lookup has its own thread and a 3 s limit). Two things the pages
   do **not** say, and that only your machine can answer: whether `shell:AppsFolder\<id>` is accepted as a name for the ids
   media players report (it is widely used but not in the documentation of that function; when it fails the code falls back
   to the exe of a running process of that name), and what pixel format the returned bitmap has (the conversion copes with
   both premultiplied and plain alpha, and with a bitmap that has no alpha at all, but only on synthetic data). None of it has run.
4. **Everything WPF draws or does.** The bar's XAML, the layout panel (`TopBarZone`), the translucency and how readable the
   text is on your wallpaper, the music chip's clipped corners, the gear in the island's footer, the new Settings section,
   tooltips on a window that never takes focus, animations, the hit-testing of the layered windows. The XAML checkers cover
   names, bindings, resource keys and attribute values, not behaviour.
5. **Whether the island sits above the bar.** Both are topmost windows; which one is on top depends on the order they were last
   raised. The code raises the island after the bar everywhere I could find, but that is reasoning, not observation.
6. **DPI and several monitors**: the bar thickness and the island's rectangle are tested arithmetic, but the values come from
   Windows (per-monitor DPI, the monitor's bounds, the work area) and were never real.
7. **The behaviour around Explorer restarts, display changes and fullscreen apps** (`TaskbarCreated`, `WM_DISPLAYCHANGE`,
   the shell's fullscreen notification, the 150 ms settle, the flood limit): the code paths are written to the documentation;
   the controller that ties them together cannot run here.
8. **16 of the 338 tests never ran in the final checks**: `InstallerRequestTests` (4, registry), `IslandAnimationTests` (3, real
   WPF animations), `SingleInstanceTests` (4, named kernel events; they ran in round 3 against an in-process stand-in) and
   `TodoRepositoryTests` (5, native SQLite). And **none of the 338 has run under real xUnit on Windows**: the 322 that ran,
   ran on a small stand-in runner. `./build.ps1` is the first real run; a test that fails there is a finding, not a surprise.
9. **What the stand-ins cannot show.** They contain my reading of the WPF, WinRT, Serilog and toolkit APIs. A wrong reading
   (an overload that does not exist, a type name that clashes with a WPF type I did not stub, a property that behaves
   differently) compiles and passes here and fails on your machine. Round 1 and round 2 were exactly that.
10. **Performance.** The bar adds a clock timer and, while it shows the readings, a one-second sampler. Neither was measured.
11. **Not built, on purpose, in this step:** weather, volume / brightness / Wi-Fi / Bluetooth controls, the tray overflow,
    hiding Windows' own taskbar and the apps-only taskbar (phases 2 and 3); a blurred bar background; clicks on the bar's parts;
    window management beyond reserving the strip.

## Verified (and how)

This table and the *Not verified* list after it were written in rounds 1-3 and are kept as they were: "this revision" in them means
round 2 (or round 3 where it says so). Round 4 has its own checks and its own list above.

| Check | Result |
|---|---|
| **Real Windows build** of Core, Data, Services, Modules, App and the sample plugin (owner's machine, .NET 8 SDK, real WPF / WinRT / Win32 references), round 1 | compiles, 0 errors, 0 warnings |
| Real compile of `WinIsland.Core` with its shipped csproj (net8.0) | 0 errors, 0 warnings |
| Real compile of Core + the non-WinRT parts of Services + the pure logic of Modules (no stubs), on the real .NET 8 runtime, before this revision | builds clean; **109 tests pass** |
| Whole solution compiled against hand-written API stubs for WPF, WinRT, Serilog, SQLite and CommunityToolkit.Mvvm (a script emulates the toolkit's source generators: 59 observable properties, 12 commands), before this revision | 0 errors; **151 tests pass** (the 5 SQLite repository tests need the native library and are skipped there, so the shipped suite had 156) |
| The app's real DI registrations (`App.Register`) validated by Microsoft's container with `ValidateOnBuild`, before this revision | 33 registrations, every service constructible. *`IslandWindow` now also takes an `ILogger<IslandWindow>`; the logging registration that provides it is unchanged, but this was not re-run* |
| **Syntax parse of every C# file, this revision** (tree-sitter C# grammar; a deliberately broken file is flagged, so the check is not vacuous) | 84 files, 7,711 lines, 0 syntax errors |
| **XAML attribute values, this revision** (`tools/xamlvalues.py`) | 7 files, 0 problems. A control file with 10 deliberate bad values, including `SemiLight`, is flagged |
| XAML cross-check: well-formed, `x:Class` matches code-behind, event handlers exist, named elements exist, every `{Binding}` resolves to a member of its view model, no undefined static resources | 6 files, 82 bindings, all clear (before this revision; the only XAML change since is one attribute value) |
| Second read-through of all seven XAML files for run-time-only problems (template part names, trigger targets, setters on the wrong type, resource order, precedence of template triggers over template attributes) | nothing else found |
| Plugin loader against real plugin assemblies: private dependency resolved inside the plugin, contract shared with the host, corrupt DLL / empty folder / class without a parameterless constructor skipped without failing the load | passes |
| The Todo repository's exact SQL run on SQLite 3.45 (via Python) | passes |
| `.ico`: structure parsed by Pillow and by the shipped picker | passes |
| **Mutation check** (before this revision): 9 deliberate bugs injected one at a time | all 9 make a test fail |
| Diff against the previously delivered zip (the round 2 delivery) | 3 production files changed (`App.xaml.cs`, `SingleInstance.cs`, `WinIsland.App.csproj`), 1 production file added (`InstallerRequest.cs`), 2 test files added, plus `installer/` (3 new files), `README.md` and 3 docs |

## Not verified

1. **That the island now appears.** This is the whole point of the revision and I could not run WPF. The cause I found
   matches the symptom exactly and is documented by Microsoft, and there is a backstop and a log in case it is not the
   whole story, but "matches" is not "seen".
2. **Compilation of the changed files.** The sandbox cannot restore NuGet packages or the Windows Desktop targeting pack
   (its egress policy refuses `api.nuget.org` and the .NET download hosts). The new code was parsed and read against the
   APIs it uses, never compiled (round 3: four BCL-only files were compiled, `App.xaml.cs` was only parsed). The next
   `./build.ps1` is the check.
3. **Running the tests**, including the eleven new ones (3 in round 2, 8 in round 3). For me the suite has only ever run
   against a hand-written xUnit stand-in on Linux; the owner reported that the round 2 build worked, but I have not seen
   the test output. If a test fails, `./build.ps1` stops before publishing; `./build.ps1 -SkipTests` still produces the exe.
4. **Everything else at run time.** Window placement and DPI, the non-activating window, hover tracking, wheel and arrow
   keys, the tray menu, hotkey registration, focus hand-over when typing in the Todo box, media session events, the GPU
   counters (the PDH struct offsets are the part most worth a second look), the fullscreen detector, autostart, MSIX
   packaging and signing. A clean compile proves the calls exist with the right signatures, not that they behave.
5. **Performance.** RAM, CPU and startup time were never measured. The 50 MB target is not realistic for WPF.
6. **Visual design.** The layouts were designed to fit the 324×122 DIP content area but never seen rendered.
7. **Coverage of the original spec.** Several items are not built; the list is in the README under *Honest notes*.

## Smoke test to run on Windows (10 minutes)

1. `./build.ps1` → expect a clean build and all tests green (338 now). If a test fails, send me its name and message;
   `./build.ps1 -SkipTests` publishes anyway.
2. Run `artifacts\WinIsland\WinIsland.exe` → tray icon appears, Settings opens, **the island shows for about 4 s**.
   If it does not, see *If the island still does not appear* above and send me the log.
3. Settings → tick *Keep the small pill on screen*: a small pill with the module's text stays at the top of the screen.
4. Pointer to the top edge → the island opens. Mouse wheel switches modules and wraps. With the pointer on the island,
   ← / → switch too. The Clock page must show the time, not "Clock failed to load".
5. Play something in Spotify or a browser → Music shows it; the buttons work; a new track opens the island briefly.
6. Todo: click the box, type, Enter; Esc leaves the box; restart the app and the tasks are still there.
7. Play a fullscreen video → the island must not appear. `Ctrl+Alt+I` toggles it.
8. Change settings (position, theme, opacity, accent, module list) → they apply at once. "Start with Windows" writes
   `HKCU\Software\Microsoft\Windows\CurrentVersion\Run\WinIsland`.
9. Task Manager: working set after a minute idle, and CPU while the island is hidden (should read 0 %).
10. Anything odd → tray icon → Open log folder.
11. Installer: `winget install JRSoftware.InnoSetup`, then `./installer/build-setup.ps1` → `artifacts\WinIsland-Setup-1.0.0.exe`.
    (If Inno Setup complains that an architecture identifier is unknown, it is older than 6.3: update it.)
12. Run it: no administrator prompt; accept the defaults and tick *Launch WinIsland*. The tray icon appears; in Settings, *Start
    with Windows* is ticked and the log has "Setup asked for WinIsland to start with Windows".
13. Run the setup file again while WinIsland is running: it closes the app by itself (no "still running" message), and after
    *Finish* the app is back with the same settings and tasks.
14. Settings > Apps > Installed apps > WinIsland > Uninstall: the app closes. Answer **No** to the data question: `settings.json`
    and `todo.db` are still there and `reg query HKCU\Software\Microsoft\Windows\CurrentVersion\Run /v WinIsland` finds nothing.
    Install again: your settings and tasks are back. Uninstall once more with **Yes**: both data folders are gone.
15. **The bar.** Run the app (or the installed one): a translucent bar appears across the top of the primary screen with the small
    island pill in its middle. Left: the time with seconds and the date. Right: `CPU --`, `RAM --` and `↓ --   ↑ --` for about
    two seconds, then numbers. A screenshot of the whole top of the screen is the most useful thing you can send me.
16. **Reserved space.** Maximize any window: it must stop below the bar. Settings > Top bar > untick *Reserve the space*: windows
    may now slide under the bar. Tick it again.
17. **The island on the bar.** Point at the pill: the island opens (above the bar, not behind it) and its footer has a gear that
    opens Settings. `Ctrl+Alt+I` opens and closes it.
18. **Music.** Play something: a chip appears on the left with the album art (the app's icon when there is none), the title and
    the artist; pausing dims it; closing the player removes it. Try Spotify and a browser tab.
19. **Settings > Top bar.** Height and opacity apply while you drag; the clock, the music and the readings each switch off and
    on. Switch *Show the top bar* off (the strip is given back; the island goes back to the screen edge) and on again, also
    from the tray menu: the pill must not be hidden behind the bar. Switch the readings off and on: dashes first, then numbers.
20. **Fullscreen.** Play a fullscreen video or game: the bar and the island step out of the way, and are back when it ends.
21. **Explorer.** Task Manager > Windows Explorer > Restart: the bar comes back and maximized windows still stop below it
    (the log says `Explorer restarted`).
22. **Scale and width.** At 150 % or 200 % display scaling the bar keeps its proportions. On a narrow screen or a low
    resolution, parts drop out in this order: the date, the music chip, the network reading, the memory reading.
23. **Two monitors** (if you have them): the bar is on the monitor chosen in Settings (the primary by default) and the island
    is in the middle of it. Moving the Windows taskbar to the top (Settings > Personalization > Taskbar) puts the bar under it:
    the log says `Something else already reserves ... px`.
24. **Killing it.** End WinIsland.exe in Task Manager (End task) and look at whether the strip at the top stays empty. If it
    does, restart Explorer and tell me. That behaviour is the one thing I could only guess at.
25. **Free island.** With the bar switched off the island behaves as in steps 3 and 4 (pill at the edge, hover to open).
26. Anything odd: tray icon > Open log folder. The lines `Top bar placed at ...` and `Island window placed at ...` say where
    each window went. Send the whole file.
