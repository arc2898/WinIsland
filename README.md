 <div align="center">

<img src="docs/icon.png" alt="WinIsland App Icon" width="128" height="128" />

# WinIsland

A Windows Desktop Experience — Dynamic Island, Top Bar & macOS-Style Dock

![Platform](https://img.shields.io/badge/Platform-Windows%2011-0078D4?logo=windows11&logoColor=white) ![Language](https://img.shields.io/badge/Language-C%23-512BD4?logo=csharp&logoColor=white) ![Framework](https://img.shields.io/badge/.NET-8.0-512BD4?logo=dotnet&logoColor=white) ![UI](https://img.shields.io/badge/UI-WPF-0078D4) ![Open Source](https://img.shields.io/badge/Open%20Source-GitHub-181717?logo=github) ![Version](https://img.shields.io/badge/Version-1.4.0-blue)

Built by arc2898.

</div>

---

## Overview
# WinIsland

A Dynamic Island-style widget for Windows 11. By default it adds a translucent **top bar** across the whole top of your
screen, with the island attached in the middle of it: the bar shows the time, what is playing and CPU / memory / network
all the time; the island opens when you point at it and cycles through four modules: **Clock**, **Resources** (CPU,
memory, GPU, disk, network, battery), **Music** (whatever is playing in Spotify, a browser, ...) and **Todo**. Switch the
bar off (Settings > Top bar) and the island floats at the screen edge instead, as it did before. C# / .NET 8 / WPF.

```
Top bar             → time and date and what is playing on the left, CPU / memory / network on the right, the island in the middle
Pointer on island   → it opens; the gear in its footer opens Settings      Mouse wheel → next / previous module (wraps around)
Pointer on island   → ← / → switch module                                  Ctrl+Alt+I  → open / close the island (configurable)
Tray icon           → left click toggles, right click = menu               Starting it again → opens Settings
No top bar          → hover the screen edge and the island opens there
```

## Run it

You need Windows 10 1809+ / Windows 11.

* **From a build:** unzip `WinIsland-x64.zip`, run `WinIsland.exe` (needs the
  [.NET 8 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/8.0)). A translucent bar appears across the top
  of the primary screen (maximized windows stop below it) and the tray icon shows it is running. The very first launch
  also opens Settings. With the bar switched off, nothing appears until you move the pointer to the top edge.
* **From source:** install the .NET 8 SDK, then `./build.ps1` (build + test + publish to `artifacts/WinIsland`).
  `./build.ps1 -Standalone` also makes a self-contained single-file exe that needs no .NET install.
* **No local tooling:** push this folder to GitHub; `.github/workflows/build.yml` builds, tests and uploads both exes as
  workflow artifacts.
* **Installer with an uninstaller:** `winget install JRSoftware.InnoSetup` once, then `./installer/build-setup.ps1`. It builds
  `artifacts\WinIsland-Setup-1.0.0.exe`: a setup wizard that installs for the current user (no administrator prompt),
  with the usual Start menu entries and an uninstaller listed under Settings > Apps. Details, silent switches and the
  uninstall options are in `installer/README.md`. The setup file is not code-signed, so SmartScreen may ask
  "More info > Run anyway".
* **MSIX:** `./installer/build-msix.ps1 -Sign` (details in `docs/ARCHITECTURE.md`). Do not keep the MSIX and the installer
  build installed at the same time; they share one settings file and one "already running" signal.

### Uninstall

* **Installed with the setup file:** Settings > Apps > Installed apps > WinIsland > Uninstall (or Start menu > WinIsland >
  Uninstall WinIsland). It closes the app, removes its files, shortcuts and start-up entry, then asks whether to delete
  your settings, to-do list and logs too; the pre-selected answer is **No** (keep them). Silent:
  `unins000.exe /VERYSILENT /SUPPRESSMSGBOXES` (removes your data too; add `/KEEPDATA` to keep it).
* **Only unzipped:** turn off *Start with Windows* in Settings, choose Exit from the tray menu, delete the folder. Your data
  stays in the folders listed under *Where things are stored* until you delete them.

## What it does

| Module | Shows | Notes |
|---|---|---|
| Clock | time, date, time zone | 12/24 h or follow Windows; seconds optional |
| Resources | CPU, memory, GPU, disk, network, battery | one-second samples while visible; sparklines for CPU and GPU |
| Music | title, artist, album art, progress, previous / play-pause / next | any app that reports to Windows' media controls; opens briefly when a new track starts |
| Todo | persistent task list | SQLite; click the box to type, Enter adds, Esc leaves |

### The top bar

A full-width, translucent bar along the top of one monitor. It is a Windows *app bar*: with **Reserve the space** on (the
default) maximized windows stop below it, the way they do above the taskbar. The island is its middle piece.

| Part | Where | Shows | Notes |
|---|---|---|---|
| Time and date | left | the time (Clock module's 12/24 h and seconds settings) and "Thu, Oct 22" | |
| Now playing | left | the album art, or the app's icon when there is none, plus title and artist | only while something plays; a paused player is dimmed |
| CPU, memory, network | right | `CPU 12%`, `RAM 54%` (tooltip: used / total), `↓ 1.2 MB/s ↑ 85 KB/s` | a one-second sampler that runs only while the bar shows them |
| Island | middle | the pill is always there; point at it and it opens | its footer has a gear that opens Settings |

The bar adapts. Its height (28-56 DIP) and opacity are settings, everything scales with the monitor's DPI, and when the
screen is too narrow for everything the least important parts go first (the date, then the music chip; the network
reading, then memory). A fullscreen app or game takes the screen as usual: while *Stay away from fullscreen apps and
games* is on, the bar steps behind it and comes back afterwards. Settings > Top bar switches the bar, its parts and the
reserved space on and off; `docs/SETTINGS.md` lists the keys.
While the bar is on, the island's position, hover zone and "keep the small pill" settings do not apply (the island sits
in the middle of the bar, its pill always there), and the bar stays on one monitor: *Follow the active window* keeps it on
the primary one.

Also: settings window (applies live), multi-monitor placement, four screen positions plus left/right edge (without the
bar), light/dark/system theme, accent colour, opacity, size, auto-rotation (5/10/30/60 s), start with Windows, global
hotkey, stays away from fullscreen apps and games, and a plugin system (`docs/PLUGINS.md`).

### The dock and the Control Center (1.4.0)

A macOS-style dock that is a real task manager (every window grouped like the taskbar groups them, Store apps included, live
previews on hover, minimised windows kept alive as live tiles, a magic-lamp animation, optional Stage Manager) and a **Control
Center** (Wi-Fi with a network list and password prompt, Bluetooth with the paired devices, airplane mode, sound, brightness,
battery, and lock / sleep / restart / shut down / sign out) that opens from a button in the top bar, from the dock, from the tray
menu or with Ctrl+Alt+C. The dock **never hides or moves the Windows taskbar window**; at most it switches on Windows' own
"Automatically hide the taskbar". Everything has a switch in Settings; details, limits and a 5-minute check are in
[docs/DOCK.md](docs/DOCK.md). If something is wrong, Settings > *Write dock report* and send the file. If an older build left your
taskbar hidden, Settings > *Repair Windows taskbar* (or the first start of 1.4.0, or `WinIsland.exe --restore-all`) puts it back.

## Where things are stored

| What | Where |
|---|---|
| Settings | `%APPDATA%\WinIsland\settings.json` (the Settings window edits it live; edit the file only while the app is closed) |
| Tasks | `%LOCALAPPDATA%\WinIsland\todo.db` |
| Logs | `%LOCALAPPDATA%\WinIsland\logs\` (7 days) |
| Plugins | `%APPDATA%\WinIsland\plugins\<Name>\<Name>.dll` |

Every setting is documented in `docs/SETTINGS.md`.

## Layout

```
WinIsland.Core       contracts, models, pure logic (no Windows dependencies)         net8.0
WinIsland.Services   settings, cursor tracking, navigation, rotation, sampler, media, plugins   net8.0-windows
WinIsland.Data       SQLite todo repository                                         net8.0
WinIsland.Modules    Clock / Resources / Music / Todo modules and their views        net8.0-windows (WPF)
WinIsland.App        the top bar, the island window, settings window, tray, hotkeys, startup   net8.0-windows (WPF)
WinIsland.Tests      xUnit tests
WinIsland.SamplePlugin   a complete example plugin
installer/           Inno Setup installer + uninstaller (WinIsland.iss, build-setup.ps1), MSIX packaging
docs/                architecture, plugins, settings, verification
tools/               dev checks for things that only fail at run time in WPF (python3 tools/<name>.py):
                       xamlvalues.py   attribute values (a FontWeight that does not exist, bad colours, enums)
                       bindingcheck.py every {Binding} against its view model; style triggers against the item class
                       xamlrefs.py     StaticResource keys defined before use, duplicate keys and names, trigger targets
```

## Honest notes

* **Performance targets are not measured.** The spec asked for under 50 MB RAM, under 1 % CPU and under 500 ms startup.
  A WPF app's own floor is roughly 60-90 MB working set, so the RAM target is not realistic for WPF and was flagged as such
  from the start. The design keeps everything else small (see `docs/ARCHITECTURE.md`), but the numbers have to be measured
  on Windows: Task Manager for RAM/CPU, and the time from launch to the tray icon for startup.
* **Charts are a small custom control, not LiveCharts2.** See the architecture notes for why and how to swap.
* **The top bar has never been run on Windows.** It was written, compiled against hand-written stand-ins for WPF and
  Win32, and its logic was tested (clock, stats, music chip, layout arithmetic, settings), but nothing here could open a
  window. What only a Windows screen can show is listed in `docs/VERIFICATION.md`, *Round 4*: above all whether the shell
  accepts the bar and shrinks the work area, whether the island sits above the bar, and how it looks.
* **The top bar is the first of three planned steps.** Not built yet: weather; volume, brightness, Wi-Fi and Bluetooth
  controls and a tray overflow on the bar; hiding Windows' own taskbar and replacing it with an apps-only one; a blurred
  (acrylic) bar background; clickable parts of the bar; any window management beyond reserving the strip (snapping,
  tiling).
* **Not everything in the original spec is built.** The four modules, navigation, positions, multi-monitor, tray, settings,
  plugins and MSIX scripts are there. These spec items are **not**:
  * Clock: world clocks.
  * Resources: trend indicators; mini-charts exist for CPU and GPU only.
  * Music: hotkeys for play / pause / next / previous (the on-island buttons work; the only hotkeys are the show / hide
    toggle and the temporary ← / →).
  * Todo: editing a task, categories, priorities, and the "today's tasks" / "next task" views. You can add, tick, delete
    and clear completed.
  * Tray menu: **Hide island** and **Restart** (menu is Show island / Settings / Start with Windows / Exit; a left click
    on the icon toggles the island).
  * Settings: the five-category layout (General / Appearance / Modules / Shortcuts / Display). It is one scrolling window
    with Appearance / Behaviour / Modules / Clock / System sections; every option from the spec is in it.
  * Windows 11 look: Mica / Acrylic (a solid translucent backdrop is used), toast notifications, Windows App SDK, NAudio.
  * A `WinIsland.Installer` project: the installer is an Inno Setup script instead (`installer/WinIsland.iss`), which gives
    the setup wizard, the desktop-shortcut option and the uninstaller; MSIX still comes from `installer/build-msix.ps1`.
  * Data: no `Migrations` folder (the todo table is created on first use).
* **The installer has not been run on Windows with the real app.** It was compiled with the real Inno Setup compiler and
  exercised under Wine against a stand-in program (fresh install, upgrade over a running copy, uninstall with and without
  deleting data, interactive wizard). `docs/VERIFICATION.md`, *Round 3*, lists what that does and does not show.
* See `docs/VERIFICATION.md` for exactly what was and was not verified before this was handed over.

## Troubleshooting

* *The island / pill never appears:* right-click the tray icon → **Show island**. If it still does not show, tray icon →
  **Open log folder**, open the newest `log-*.txt` and read the lines that start with `Island`;
  `docs/VERIFICATION.md` ("If the island still does not appear") explains each one. Settings → untick **Animations** is a
  quick way to rule animations in or out. If you send me the log, send the whole file.
* *Setup says WinIsland is still running and could not be closed:* choose **Exit WinIsland** from its tray icon (or end
  `WinIsland.exe` in Task Manager) and run setup again. `WinIsland-Setup-1.0.0.exe /LOG="C:\temp\setup.log"` records what it tried.
* *Windows says "Windows protected your PC" when I run the setup file:* it is not code-signed. *More info > Run anyway*.
* *Nothing happens at the top edge:* with the top bar on, the island opens when you point at its pill in the middle of the
  bar, not at the screen edge. Otherwise check the tray icon exists; try the hotkey; a fullscreen app (or "Stay away from
  fullscreen apps") may be suppressing it; look at the log folder.
* *The top bar is in the way:* Settings > Top bar. Untick **Reserve the space** to let windows use the strip under the bar,
  lower the height, or untick **Show the top bar** (also in the tray menu).
* *The bar shows no clock / music / network:* each part has its own switch in Settings > Top bar, and on a narrow screen the
  least important parts are left out (the log says where the bar was placed). The music chip only shows while something plays.
* *A strip of the screen stays empty after WinIsland was killed (End task, crash):* an app bar gives its strip back when it
  removes itself, which a killed app cannot do (Exit from the tray menu does). If the strip stays, restart Windows
  Explorer (Task Manager > Windows Explorer > Restart) or sign out and in. The next start of WinIsland then logs
  `Something else already reserves ... px at the top of this monitor` if a leftover is still counted. This is what I expect
  from how app bars work, not something I could try.
* *The hotkey does nothing:* another program owns that combination (the log says so). Pick another one in Settings.
* *GPU shows n/a:* Windows exposes no "GPU Engine" counters on this machine (VMs, very old drivers).
* *Music shows "Nothing playing":* the player does not report to Windows' media controls (check the volume flyout).
* *← / → are not reaching my app:* they are captured only while the pointer rests on the open island, and released
  the moment it leaves or you start typing in the Todo box.
