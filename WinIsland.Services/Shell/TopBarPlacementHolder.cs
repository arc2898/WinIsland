using WinIsland.Core.Interfaces;
using WinIsland.Core.Models;

namespace WinIsland.Services.Shell;

/// <summary>
/// The place where the top bar tells the rest of the app where it is. The bar publishes; the island controller
/// listens. Both live on the UI thread, so there is no locking here.
/// </summary>
public sealed class TopBarPlacementHolder : ITopBarPlacement
{
    private TopBarPlacement? _current;

    public TopBarPlacement? Current => _current;

    public event EventHandler? Changed;

    public event EventHandler? Raised;

    /// <summary>Tells the listeners that the bar is back on top of the other windows.</summary>
    public void Raise() => Raised?.Invoke(this, EventArgs.Empty);

    /// <summary>Records the new place (null: no bar) and tells listeners, unless nothing changed.</summary>
    public void Publish(TopBarPlacement? placement)
    {
        if (Equals(_current, placement)) return;
        _current = placement;
        Changed?.Invoke(this, EventArgs.Empty);
    }
}
