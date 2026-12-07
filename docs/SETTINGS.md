# Settings reference

`%APPDATA%\WinIsland\settings.json`. The Settings window applies and saves changes immediately. Out-of-range values are
clamped on load, a broken file falls back to the defaults, and missing keys keep their defaults. Edit the file only while
WinIsland is closed (it is not watched).

| Key | Default | Allowed | Meaning |
|---|---|---|---|
| `Position` | `TopCenter` | `TopCenter`, `TopLeft`, `TopRight`, `LeftEdge`, `RightEdge` | Where the island sits |
| `MonitorMode` | `Primary` | `Primary`, `Specific`, `FollowActive` | Which screen |
| `MonitorDeviceName` | `null` | e.g. `\\.\DISPLAY2` | Used with `Specific` |
| `Theme` | `System` | `System`, `Dark`, `Light` | |
| `Opacity` | `0.85` | 0.2 - 1.0 | Background opacity |
| `Scale` | `1.0` | 0.5 - 2.0 | Overall size |
| `CornerRadius` | `22` | 4 - 40 | Expanded state |
| `CustomAccentHex` | `null` | `#RRGGBB` | Charts, bars, check marks; `null` = Windows accent |
| `AnimationsEnabled` | `true` | | |
| `AlwaysOnTop` | `true` | | |
| `AlwaysShowPill` | `false` | | Keep the small pill on screen instead of hiding |
| `CollapsedLingerMs` | `1500` | 0 - 30000 | How long the pill stays after the pointer leaves |
| `ActivationZonePx` | `4` | 1 - 32 | Thickness of the hover strip on the screen edge |
| `ActivationDwellMs` | `200` | 0 - 3000 | How long the pointer must rest in the strip |
| `AutoRotate` | `true` | | Switch modules automatically while visible |
| `RotationSeconds` | `10` | 1 - 3600 (the window offers 5/10/30/60) | |
| `GlobalHotkey` | `Ctrl+Alt+I` | modifiers + key, or empty | Show/hide. Needs at least one modifier |
| `EnabledModuleIds` | `["clock","resources","music","todo"]` | module ids, incl. plugins | Which modules cycle |
| `NotificationsEnabled` | `true` | | Open briefly when a new track starts |
| `SuppressInFullscreen` | `true` | | Never appear over fullscreen apps and games |
| `StartWithWindows` | `false` | | Run key (or StartupTask when packaged). The installer's *Start WinIsland when I sign in* task turns it on at the first start through a one-shot registry request (`installer/README.md`) |
| `ClockFormat` | `System` | `System`, `Hour12`, `Hour24` | Also the format of the time on the top bar |
| `ClockShowSeconds` | `true` | | Also on the top bar |
| `TopBarEnabled` | `true` | | The translucent bar across the top of the screen with the island in its middle. Off: the island floats at the screen edge (`Position`, `ActivationZonePx`, `ActivationDwellMs`, `CollapsedLingerMs` and `AlwaysShowPill` apply again) |
| `TopBarHeight` | `40` | 28 - 56 | Thickness in DIPs (scaled with the monitor's DPI). The island's pill is as tall as the bar leaves room for: this minus 8 |
| `TopBarOpacity` | `0.6` | 0.2 - 1.0 | The bar's own translucency, separate from the island's `Opacity` |
| `TopBarReserveSpace` | `true` | | Register the bar with Windows as an app bar: maximized windows stop below it and the work area shrinks. Off: the bar is an ordinary topmost window and windows may slide under it |
| `TopBarShowClock` | `true` | | Time and date, left |
| `TopBarShowMusic` | `true` | | The now-playing chip (album art or app icon, title, artist), left; only while something plays |
| `TopBarShowStats` | `true` | | CPU, memory and network, right. The one-second sampler behind them runs only while this is on |

While the bar is on it uses `MonitorMode` and `MonitorDeviceName` too, with one exception: `FollowActive` is treated as
`Primary` (an app bar belongs to one monitor). `Scale` still scales the island and the room the bar leaves for its pill, and
`SuppressInFullscreen` also decides whether the bar steps behind a fullscreen app.
