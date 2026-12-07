# Writing a plugin

A plugin is a .NET 8 class library with one or more **public classes that implement `IIslandModule` and have a public
parameterless constructor**. See `WinIsland.SamplePlugin` for a complete 60-line example (system uptime).

## Install layout

```
%APPDATA%\WinIsland\plugins\MyPlugin\MyPlugin.dll     (the folder name and the dll name must match)
%APPDATA%\WinIsland\plugins\MyPlugin\<its own dependencies, MyPlugin.deps.json>
```

Restart WinIsland, then switch the module on in **Settings → Modules**. New plugins are off until you enable them.

## Minimum code

```csharp
public sealed class HelloModule : ModuleBase                 // or LoopingModule for "do something every second"
{
    public HelloModule() : base("Hello") { }                  // text on the pill
    public override string Id => "me.hello";                  // unique, stable: Settings stores it
    public override string DisplayName => "Hello";
    public override int Order => 500;                         // built-ins use 10-40
    public override object CreateView() => new TextBlock { Text = "Hello" };   // a NEW element each call
}
```

## Rules

* Reference **WinIsland.Core only**, with `<Private>false</Private>` so your build does not copy it. The host's copy is
  always used; that is what makes `is IIslandModule` true across the load-context boundary.
* `CreateView()` runs on the UI thread. Touch UI elements only there or via `Application.Current.Dispatcher`.
* `ActivateAsync` / `DeactivateAsync` run on the thread pool, one at a time. Start timers in Activate, stop them in Deactivate.
  Do nothing in your constructor except cheap setup: it runs at startup.
* Raise `CollapsedTextChanged` (or call `SetCollapsedText`) from any thread to change the pill text.
* A plugin that throws while loading is logged and skipped; one that throws later is logged and the island keeps running.
* The ids of two modules must not clash; the first one found wins and the other is logged and ignored.

## Trust

Plugins run **in the WinIsland process with your user's full permissions**. Only install plugins you trust.

## Build and install the sample

```
dotnet build WinIsland.SamplePlugin -c Release -p:InstallPlugin=true
```
