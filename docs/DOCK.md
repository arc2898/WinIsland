# The dock (1.3.0)

WinIsland's own dock: a macOS-style dock that is a **real task manager** and that **never touches the Windows taskbar** unless
you ask it to. It is not a Windhawk theme and does not depend on one.

**Everything here was written without a Windows machine to run it on.** The pure logic (`WinIsland.Core/Dock`: grouping,
ordering, hover timing, tile sizes, the genie warp, Stage Manager state, the park journal) has unit tests that pass, and all of the
Windows-facing code (`WinIsland.App/Dock`) compiles against the real WPF assemblies, but nobody has run it on a desktop yet.
Tray menu > **Write dock report** writes `%LOCALAPPDATA%\WinIsland\dock-report.txt` (windows, identities, icons and why one failed,
where the taskbar is, how much room the dock reserved): send me that and I can fix what is wrong without guessing.

## What it does

* **Lists every app window the way the Windows taskbar groups them**: by AppUserModelID, so Store apps (Settings, Calculator, ...) are
  there too, with the right icon and name; classic apps by their exe. Pinned apps keep the order you gave; other running apps keep
  the order they started in (they do not jump around when you switch windows).
* **Icons are never blank.** Each icon is looked up in order (the Store tile, the icon the shortcut names, the exe's own icon, the
  icon the window itself uses); until one loads, or if none does, a coloured tile with the app's first letter stands in. A failed
  lookup is retried after a minute.
* **Click** an app: starts it; brings its newest window forward; if it is the only window and already active, minimises it. A
  minimised window comes back from its tile. **Middle click** starts another copy. **Right click**: its windows, keep in / remove from
  the dock, open a new window, close all windows. Dots under an icon show how many windows (up to 3); the active app's are brighter.
* **Hover** an app that is running: after a moment a preview shows one card per window with its title, a close button and a **live
  thumbnail** (DWM draws it; it costs nothing here). Moving to the next icon switches at once; it goes away shortly after the pointer
  leaves. Minimised windows show their app icon behind the thumbnail, so a card is never an empty box.
* **Sections like macOS**: apps | up to 3 recent apps (closed, not pinned) | Downloads, minimised windows, Recycle Bin.
* **Live minimised windows**: minimising a window parks it (restored invisibly and moved far to the right of the last monitor, still
  drawing) and its tile in the dock shows it live. Click the tile (or Alt+Tab) and it comes back. If it cannot be parked (a Store or
  elevated window), it gets a dimmed icon slot instead and is minimised the normal way.
* **Magic lamp**: the window is captured and a transparent overlay squeezes 40 strips of it into its tile (and pulls it back out, 0.36 s).
  Nothing exists between animations. Show desktop / Win+M minimise many windows at once; those are left to Windows.
* **Stage Manager** (off by default): one window in the centre, the others parked and shown as live thumbnails in a strip on the left that
  reserves its own space.
* **Space**: maximised windows stop above the dock (`DockReserveSpace`). The dock stands just above the Windows taskbar when that is at the
  bottom and visible, and at the screen's bottom when it is auto-hidden or elsewhere. After reserving, it reads the work area back and
  corrects it if Windows kept more room free than asked for (the "band above the dock" of 1.1.0). A fullscreen app hides the dock.

## The Windows taskbar

Left alone by default. Your options, in the tray menu:

* **Hide the Windows taskbar (optional)**: sets it to auto-hide and hides its window, remembering how it was
  (`HKCU\Software\WinIsland\Restore`); put back on exit, on the next start after a crash, by `WinIsland.exe --restore-all`, and by the
  uninstaller. Do not combine it with a Windhawk taskbar theme.
* **Hide it yourself** with Windows' own *Automatically hide the taskbar* setting; the dock follows it.
* **No dock: only add effects to the Windows taskbar**: the dock is off; WinIsland only adds the lamp, live minimise and Stage Manager
  on top of the real taskbar (`TaskbarCompanion`), which is what 1.2.0 did.

If you still run a Windhawk Mac-dock theme, you will see two docks: turn that mod off, or use the last option.

## Known limits

* No system tray (keep the Windows taskbar for it, or hide it only when you do not need it), no taskbar jump lists, no flashing/badges,
  no drag to reorder the pinned apps yet.
* Windows' own minimise animation is switched off for the session while live minimise is on (it cannot be intercepted, only replaced);
  it is restored on exit. The lamp starts about 0.1 s after the window disappears. Store and elevated windows therefore minimise with no
  animation at all.
* "Live" depends on the app: Chromium browsers and some Electron apps pause drawing when they think they are off-screen; their tiles stay still.
* More than 8 minimised windows: the rest are minimised the normal way. The lamp only plays on the primary monitor, where the dock is.
* A parked window looks "not minimised" to Windows and to Alt+Tab / Task View.
* The pill is a translucent dark layered window, not real blur.

## Memory

`runtimeconfig.template.json` and the project file set: workstation, non-concurrent GC, `ConserveMemory`, no tiered PGO, and NLS instead
of ICU. `MemoryTrimmer` collects, compacts and trims the working set after activity and every 4 minutes. Window changes arrive from
WinEvent hooks, not polling; the dock's animation runs only while something moves; the preview window exists only for 45 s after it was
last shown; thumbnails are drawn by DWM. The 128 MB target has **not** been measured: Task Manager, *Details > Memory (private working set)*.

## Checking it (a 5-minute list)

1. Start WinIsland: the dock appears above the taskbar; every pinned app has an icon (a letter tile means a lookup failed: see the report).
2. Open Settings (a Store app): it gets a slot with its own icon and name. Open two Explorer windows: one slot, two dots.
3. Hover that slot: the preview shows two live thumbnails. Click one.
4. Minimise a window: the lamp flies into a tile on the right; the tile is live. Click it: it flies back.
5. Win+D: everything minimises the normal way, and Win+D brings it back.
6. Maximise a window: it ends right above the dock, with no empty band. If not, send the report.
7. Tray > Exit: windows come back, the taskbar is as it was.
