using WinIsland.Core.Events;
using WinIsland.Core.Interfaces;

namespace WinIsland.Services.Shell;

public sealed class IslandAlerts : IIslandAlerts
{
    public event EventHandler<PeekRequest>? PeekRequested;

    public void Peek(string moduleId, TimeSpan duration) =>
        PeekRequested?.Invoke(this, new PeekRequest(moduleId, duration));
}
