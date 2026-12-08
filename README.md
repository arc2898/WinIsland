 <div align="center">

<img src="docs/icon.png" alt="WinIsland App Icon" width="128" height="128" />

# WinIsland

A Windows Desktop Experience — Dynamic Island, Top Bar & macOS-Style Dock

![Platform](https://img.shields.io/badge/Platform-Windows%2011-0078D4?logo=windows11&logoColor=white) ![Language](https://img.shields.io/badge/Language-C%23-512BD4?logo=csharp&logoColor=white) ![Framework](https://img.shields.io/badge/.NET-8.0-512BD4?logo=dotnet&logoColor=white) ![UI](https://img.shields.io/badge/UI-WPF-0078D4) ![Open Source](https://img.shields.io/badge/Open%20Source-GitHub-181717?logo=github) ![Version](https://img.shields.io/badge/Version-1.3.0-orange)

Built by arc2898.

</div>

---

## Overview

WinIsland is a Windows desktop customization application that brings together a Dynamic Island-style interface, a translucent desktop top bar, and a macOS-inspired application dock.

Designed around native Windows functionality, WinIsland combines system monitoring, media controls, productivity tools, application management, and desktop customization into one integrated experience.

The application includes:

- An interactive Dynamic Island with expandable modules.
- A translucent top bar with clock, music and system statistics.
- A standalone application dock with window management.
- Live system resource monitoring.
- Windows media session integration.
- Persistent task management.
- Customizable themes, appearance and behavior.
- An extensible plugin architecture.

WinIsland is built using C#, .NET 8 and Windows Presentation Foundation (WPF).

## Key Features

### 1. Dynamic Island

An interactive desktop interface inspired by Apple's Dynamic Island.

- Expandable floating pill interface.
- Edge-hover activation.
- Automatic module rotation.
- Mouse-wheel and keyboard navigation.
- Configurable global hotkey.
- Multiple screen positions.
- Multi-monitor support.
- Customizable animations, opacity, size and appearance.
- Fullscreen application suppression.

### 2. Desktop Top Bar

A translucent horizontal bar positioned along the top edge of the screen, with the Dynamic Island integrated into its center.

**Clock**
- Live time and date.
- 12-hour and 24-hour formats.
- Optional seconds display.

**Music**
- Currently playing track.
- Album artwork or application icon.
- Track title and artist.
- Playback status.

**System Statistics**
- CPU utilization.
- Memory usage.
- Network upload and download speeds.

**Additional capabilities**
- Adjustable height and opacity.
- Independent visibility controls.
- Optional Windows work-area reservation.
- Fullscreen-aware behavior.
- Multi-monitor placement.

### 3. macOS-Style Application Dock

A native Windows application dock designed to provide a macOS-inspired desktop experience.

- Application grouping using Windows AppUserModelID.
- Pinned and running application management.
- Application icons and fallback icon generation.
- Live window previews.
- Multiple-window indicators.
- Application context menus.
- Minimized-window management.
- Animated minimize and restore effects (Magic Lamp).
- Optional Stage Manager-style window organization.
- Downloads and Recycle Bin sections.
- Configurable dock positioning and spacing.
- Optional Windows taskbar integration.

**Windows taskbar options**

- Keep the original Windows taskbar.
- Optionally hide the Windows taskbar.
- Use WinIsland's dock alongside Windows taskbar functionality.
- Restore original taskbar settings when WinIsland exits.

### 4. System Resource Monitoring

Real-time system information through the Resources module.

| Resource | Information |
|---|---|
| CPU | Processor utilization |
| Memory | RAM usage |
| GPU | GPU utilization |
| Disk | System drive usage |
| Network | Upload and download activity |
| Battery | Battery status |

Includes resource history visualizations and lightweight sampling while the relevant interface is active.

### 5. Music Integration

Control supported Windows media sessions directly from WinIsland.

- Track title and artist.
- Album artwork.
- Playback progress.
- Previous track.
- Play / Pause.
- Next track.
- Automatic track-change detection.
- Application icon fallback.

Works with applications that expose playback information through Windows media session controls.

### 6. Todo Manager

A lightweight productivity module with persistent local task storage.

- Add tasks.
- Maintain a task list.
- SQLite-based persistence.
- Keyboard-driven task entry.
- Tasks remain available after restarting WinIsland.

### 7. Customization

Configure the desktop experience through the Settings interface.

| Setting | Options |
|---|---|
| Theme | System, Light, Dark |
| Position | Top Center, Top Left, Top Right, Left Edge, Right Edge |
| Monitor | Primary, Specific, Follow Active |
| Opacity | Adjustable |
| Scale | Adjustable |
| Accent | Windows accent or custom color |
| Animations | Enable / Disable |
| Auto Rotation | Configurable interval |
| Global Hotkey | Customizable |
| Fullscreen Suppression | Enable / Disable |
| Startup | Start with Windows |
| Modules | Enable / Disable individual modules |

Settings are applied and saved automatically.

### 8. Plugin System

WinIsland supports external .NET plugins through its module architecture.

- Custom module development.
- Independent plugin assemblies.
- Plugin-specific dependencies.
- Dynamic module discovery.
- Configurable module activation.
- Sample plugin implementation.

Plugins can extend WinIsland without modifying its built-in modules.

See [docs/PLUGINS.md](docs/PLUGINS.md) for development instructions.

**Security:** Plugins execute within the WinIsland process with the current user's permissions. Only install plugins from trusted sources.

---

## Screenshots

Explore the WinIsland interface.

*Application screenshots can be added to `docs/screenshots/` as the visual layouts are validated on Windows.*

---

## Platform & Application Information

| Property | Details |
|---|---|
| Project | WinIsland |
| Developer | arc2898 |
| Version | 1.3.0 |
| Language | C# 12 |
| Framework | .NET 8 |
| UI Framework | Windows Presentation Foundation |
| Architecture | Modular application |
| Database | SQLite |
| Build System | .NET SDK |
| Testing | xUnit |
| Installer | Inno Setup / MSIX |
| Primary Platform | Windows |

## Supported Platform

| Platform | Availability |
|---|---|
| Windows 11 x64 | Primary target |
| Windows 10 | Windows 10 version 1809+ targeted; validate individual features |
| Linux | Not supported |
| macOS | Not supported |

The application uses Windows-specific APIs and WPF. It is not a cross-platform desktop application.

---

## How WinIsland Works

### 1. Modular Architecture

WinIsland separates its functionality into independent projects.

| Project | Responsibility |
|---|---|
| WinIsland.Core | Contracts, models and platform-independent logic |
| WinIsland.Services | Windows integration, monitoring, media and plugin services |
| WinIsland.Data | SQLite data persistence |
| WinIsland.Modules | Built-in modules and WPF views |
| WinIsland.App | Application windows, controllers, tray and startup |
| WinIsland.Tests | Automated tests |
| WinIsland.SamplePlugin | Example external plugin |

### 2. Dynamic Island Lifecycle

The island uses three primary states:

`Hidden → Collapsed → Expanded`

- Hidden: The island is not displayed.
- Collapsed: A small pill is visible.
- Expanded: The selected module is displayed.

Only the active module performs its periodic work while the island is visible.

### 3. Top Bar Integration

The top bar uses the Windows AppBar protocol through `SHAppBarMessage`.

This allows Windows to reserve desktop space for the bar, keeping maximized application windows below it.

The reservation can also be disabled, allowing the bar to operate as an ordinary topmost window.

### 4. Application Dock

The dock uses native Windows window-management capabilities.

- Tracks application windows.
- Groups applications using AppUserModelID.
- Retrieves application icons.
- Displays live window previews.
- Manages minimized windows.
- Supports optional taskbar integration.

The dock is independent of third-party taskbar themes and does not require Windhawk.

### 5. Local Data Storage

WinIsland stores its application data locally.

| Data | Location |
|---|---|
| Settings | `%APPDATA%\WinIsland\settings.json` |
| Plugins | `%APPDATA%\WinIsland\plugins\` |
| Todo Database | `%LOCALAPPDATA%\WinIsland\todo.db` |
| Logs | `%LOCALAPPDATA%\WinIsland\logs\` |
| Dock Diagnostics | `%LOCALAPPDATA%\WinIsland\dock-report.txt` |

No external database or cloud account is required for these features.

---

## Building From Source

WinIsland uses the .NET SDK and PowerShell build scripts.

### Requirements

- Windows 10 version 1809 or later (Windows 11 recommended).
- .NET 8 SDK.
- .NET 8 Desktop Runtime for framework-dependent builds.
- PowerShell 5.1 or later.
- Visual Studio 2022 (optional).
- Git.

### 1. Clone Repository

```bash
git clone https://github.com/arc2898/WinIsland.git

cd WinIsland
```

### 2. Build and Test

Run the build script in PowerShell:

```powershell
./build.ps1
```

This performs:

- Dependency restoration.
- Solution compilation.
- Automated testing.
- Framework-dependent publishing.
- ZIP package generation.

<details>
<summary><b>Build without running tests</b></summary>

```powershell
./build.ps1 -SkipTests
```

</details>

### 3. Build Standalone Application

Generate a self-contained single-file executable:

```powershell
./build.ps1 -Standalone
```

This includes the .NET runtime and does not require a separate .NET Desktop Runtime installation.

### 4. Build Setup Installer

Install Inno Setup 6.3 or later:

```powershell
winget install JRSoftware.InnoSetup
```

Build the installer:

```powershell
./installer/build-setup.ps1
```

The installer is generated as:

```text
artifacts/WinIsland-Setup-1.0.0.exe
```

The actual version is taken from `Directory.Build.props`.

### Build Output

```text
artifacts/
├── WinIsland/
│   └── WinIsland.exe
├── WinIsland-x64.zip
├── WinIsland-standalone/
└── WinIsland-Setup-<version>.exe
```

For additional information:

- [Installer Documentation](installer/README.md)
- [Architecture Documentation](docs/ARCHITECTURE.md)

---

## Plugin Development

WinIsland allows developers to create additional modules using .NET 8 class libraries.

A plugin must implement `IIslandModule` and provide a public parameterless constructor.

Example:

```csharp
public sealed class HelloModule : ModuleBase
{
    public HelloModule() : base("Hello") { }

    public override string Id => "me.hello";

    public override string DisplayName => "Hello";

    public override int Order => 500;

    public override object CreateView()
        => new TextBlock { Text = "Hello" };
}
```

Install plugins under:

```text
%APPDATA%\WinIsland\plugins\
```

Restart WinIsland and enable the plugin through Settings → Modules.

For complete instructions, see [docs/PLUGINS.md](docs/PLUGINS.md).

---

## Privacy & Data

WinIsland is designed around local desktop functionality.

- Settings are stored locally.
- Todo tasks use a local SQLite database.
- Logs are stored locally.
- Plugins are loaded from local directories.
- No external account is required.

Plugins execute with the permissions of the current Windows user. Review third-party plugins before installing them.

---

## Known Limitations & Verification

Some Windows-specific functionality requires validation on actual Windows installations.

In particular:

- Dock window management and live previews.
- Taskbar interaction and restoration.
- Fullscreen behavior.
- Multi-monitor and DPI scaling.
- AppBar work-area reservation.
- Installer behavior with the actual application.

The project includes automated tests and development verification tools, but simulated tests do not replace real Windows runtime testing.

See [docs/VERIFICATION.md](docs/VERIFICATION.md) and [docs/DOCK.md](docs/DOCK.md) for current verification details.

---

## Documentation

| Document | Description |
|---|---|
| [Architecture](docs/ARCHITECTURE.md) | Internal application architecture |
| [Settings](docs/SETTINGS.md) | Complete settings reference |
| [Plugins](docs/PLUGINS.md) | Plugin development |
| [Dock](docs/DOCK.md) | Dock functionality and limitations |
| [Verification](docs/VERIFICATION.md) | Testing and verification status |
| [Installer](installer/README.md) | Installation and uninstallation |

---

## Project Links

| Resource | Link |
|---|---|
| Source Code | [GitHub Repository](https://github.com/arc2898/WinIsland) |
| Releases | [GitHub Releases](https://github.com/arc2898/WinIsland/releases) |
| Issues | [Report an Issue](https://github.com/arc2898/WinIsland/issues) |
| Architecture | [Architecture Documentation](docs/ARCHITECTURE.md) |
| Plugin Development | [Plugin Documentation](docs/PLUGINS.md) |
| Build Instructions | [Build Script](build.ps1) |

---

<div align="center">

# WinIsland

A more integrated Windows desktop experience.

Built by **arc2898**.

![GitHub](https://img.shields.io/badge/GitHub-WinIsland-181717?logo=github) ![Platform](https://img.shields.io/badge/Platform-Windows-0078D4?logo=windows11&logoColor=white) ![Version](https://img.shields.io/badge/Version-1.3.0-orange)

</div>
