# Installer and uninstaller

`WinIsland.iss` is an [Inno Setup](https://jrsoftware.org/isinfo.php) script. It builds one file,
`WinIsland-Setup-<version>.exe`, that installs WinIsland the way most Windows programs install, and adds an uninstaller
that Windows lists under **Settings → Apps → Installed apps**.

The MSIX route (`build-msix.ps1`) still exists and is independent of this one.

## Build the setup file

You need Windows, the .NET 8 SDK (the same one `build.ps1` uses) and Inno Setup 6.3 or newer:

```powershell
winget install JRSoftware.InnoSetup     # once
./installer/build-setup.ps1             # publishes the app, then builds artifacts\WinIsland-Setup-1.0.0.exe
```

| Option | Effect |
|---|---|
| *(none)* | Publishes self-contained (win-x64, ReadyToRun): the installed app needs **no** .NET install. The setup file is large because the .NET runtime is inside it (tens of MB; I could not measure the real size here) |
| `-FrameworkDependent` | Much smaller setup file; the PC needs the [.NET 8 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/8.0) |
| `-SkipPublish` | Packages what is already in `artifacts\setup-payload` |
| `-Iscc <path>` | Use this `ISCC.exe` (otherwise: on `PATH`, then the usual Inno Setup folders) |
| `-Configuration <name>` | Default `Release` |

The version comes from `Directory.Build.props`. By hand, without the script:

```
ISCC.exe /DSourceDir=<folder with the published WinIsland.exe> /DAppVersion=1.0.0 /DAppVersion4=1.0.0.0 installer\WinIsland.iss
```

The setup file is **not code-signed**. Windows SmartScreen may show "Windows protected your PC" the first time:
*More info → Run anyway*. Signing needs a code-signing certificate; Inno Setup supports it through its `SignTool`
directive and `/S` switch, which this script does not set up.

## What setup does

* **Per user, no administrator prompt.** Files go to `%LOCALAPPDATA%\Programs\WinIsland` (the wizard lets you pick another
  folder). Everything else it writes is under `HKCU`, the Start menu and, optionally, the desktop.
* **Wizard pages:** welcome, folder, tasks, ready, install, finish (with *Launch WinIsland*).
* **Tasks:** *Start WinIsland when I sign in to Windows* (ticked) and *Create a desktop shortcut* (not ticked).
* **Start menu:** a `WinIsland` group with *WinIsland* and *Uninstall WinIsland*.
* **Installed apps entry** (HKCU `…\Uninstall\{3089A61E-…}_is1`) with the icon, publisher and version.
* **Upgrade:** run a newer setup file over an old install. A running WinIsland is closed first (see below) and, after a
  *silent* upgrade, started again. Settings, tasks and logs are not touched. The `AppId` in the script must never change,
  because it is how setup recognises an existing install.

### Closing a running WinIsland

A running copy holds its own files open, so setup (and the uninstaller) stop it first:

1. If this setup's own `WinIsland.exe` is already installed, setup runs `WinIsland.exe --quit`. That second copy sends a
   "quit" signal to the running one (a named event, next to the mutex and "activate" event it already uses) and exits;
   the running copy shuts down cleanly and saves its settings.
2. A copy from somewhere else (the zip, the MSIX build), an older build that does not know `--quit`, or one that is stuck:
   setup ends the process with `taskkill`, first limited to your account; if that does not end it (for example because
   `taskkill` rejects the filter), once more without the filter. (Without administrator rights that can only end your own
   processes.)
3. If it is still running after that, setup stops with "WinIsland is still running and could not be closed" and changes
   nothing.

**The top bar and `taskkill`.** The top bar is a Windows *app bar*: a strip of the screen that maximized windows stay out of.
A copy that shuts down by itself (step 1, or *Exit* in the tray menu) gives the strip back. A copy that is ended with
`taskkill` (step 2) cannot, and from how app bars work I expect Windows to keep the strip reserved until Explorer restarts or
you sign out. The new copy then logs `Something else already reserves ... px at the top of this monitor`, and a restart of
Windows Explorer (Task Manager > Windows Explorer > Restart) clears it. I could not try this: the installer was exercised
against a stand-in program, which has no top bar.

Setup finds the running copy through the single-instance mutex `Local\WinIsland.SingleInstance`
(`WinIsland.App/Shell/SingleInstance.cs`). Do not rename it without changing `AppMutex` in the script.

### "Start with Windows"

The app keeps this switch in `settings.json` and, at every start, makes the registry's Run entry match it. A Run entry
written by setup alone would therefore be removed again at the first start. So when the task is ticked, setup writes
**both** the Run entry and a one-shot request, `HKCU\Software\WinIsland\EnableStartWithWindows = 1`. On its first start the
app reads the request, turns the setting on, and deletes the request (`WinIsland.Services/Platform/InstallerRequest.cs`).
After that the setting belongs to the user again: Settings or the tray menu can turn it off.

Setup does the same on an upgrade whenever the task is ticked. Inno Setup normally pre-selects the choices of the previous
run, so if you turned the option off in Settings and want it to stay off, untick the task on the next upgrade.

If an older "Start with Windows" entry already exists, an upgrade rewrites it to the new install folder.

### Silent install

```
WinIsland-Setup-1.0.0.exe /VERYSILENT /SUPPRESSMSGBOXES /NORESTART
WinIsland-Setup-1.0.0.exe /VERYSILENT /SUPPRESSMSGBOXES /NORESTART /TASKS="startup,desktopicon" /DIR="D:\Apps\WinIsland"
WinIsland-Setup-1.0.0.exe /VERYSILENT /SUPPRESSMSGBOXES /NORESTART /TASKS="desktopicon"          (no start-with-Windows)
```

`/LOG="C:\temp\setup.log"` writes a log of what setup did, including the lines about closing a running copy. Without
`/TASKS`, the default tasks apply (start with Windows on, desktop shortcut off). Exit code 0 is success; 7 means setup
could not get ready to install, which in this script only happens when WinIsland is still running and could not be
closed (see above).

## Uninstall

Any of:

* **Settings → Apps → Installed apps → WinIsland → Uninstall**
* **Start menu → WinIsland → Uninstall WinIsland**
* run `unins000.exe` from the install folder

The uninstaller closes a running WinIsland, removes the program files, shortcuts, the Installed-apps entry, the
"Start with Windows" entry (including one that was switched on from WinIsland's own Settings window) and
`HKCU\Software\WinIsland`, and the install folder if it is then empty.

It then asks **"Do you also want to delete your WinIsland settings, to-do list and logs?"**. The pre-selected answer is
**No**, so pressing Enter keeps your data, which is what you want if you reinstall later. **Yes** deletes
`%APPDATA%\WinIsland` (settings, plugins) and `%LOCALAPPDATA%\WinIsland` (to-do list, logs).

Silent: `unins000.exe /VERYSILENT /SUPPRESSMSGBOXES /NORESTART` removes everything, your data included (settings, to-do list, logs); add **`/KEEPDATA`** to keep it. Before any file is removed the uninstaller runs `WinIsland.exe --restore-all`, which brings back windows left out of sight, shows the Windows taskbar again and restores the minimise animation, and it deletes the registry entries Windows made about the app (tray icon history, start-up approval, compatibility records). Prefetch and Recent-files traces need administrator rights to remove and are left alone.
`unins000.exe` hands the work to a temporary copy of itself and can return before the uninstall has finished (under Wine it
did); a script that must wait for the end should wait until the install folder is gone.

## If you also have the MSIX build

The two packages use the same single-instance names and the same settings file, so only one of them can run at a time
(whichever starts first; starting the other opens Settings in the first). Uninstall one before using the other.

## How this was checked, and what was not

See `docs/VERIFICATION.md`, *Round 3*. In short: the script was compiled by the real Inno Setup compiler and run under Wine
against a small stand-in program that speaks the same single-instance protocol, for a fresh install, an upgrade over a
running copy, a copy that ignores the quit request, a copy running from another folder, an interactive wizard,
and uninstalls with and without `/PURGE`. It has **not** been run on Windows with the real `WinIsland.exe`, and the
`taskkill` account filter, `runasoriginaluser`, SmartScreen and the Installed-apps entry are Windows behaviour that Wine
only partly reproduces.
