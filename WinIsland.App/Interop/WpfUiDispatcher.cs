using System.Windows;
using WinIsland.Core.Interfaces;

namespace WinIsland.App.Interop;

public sealed class WpfUiDispatcher : IUiDispatcher
{
    public bool CheckAccess() => Application.Current?.Dispatcher.CheckAccess() ?? false;

    public void Post(Action action)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.HasShutdownStarted) return;
        dispatcher.InvokeAsync(action);
    }
}
