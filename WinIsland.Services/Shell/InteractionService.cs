using WinIsland.Core.Interfaces;

namespace WinIsland.Services.Shell;

/// <summary>Counts active interaction leases. UI thread only.</summary>
public sealed class InteractionService : IInteractionService
{
    private int _leases;

    public bool IsActive => _leases > 0;
    public event EventHandler? ActiveChanged;

    public IDisposable Begin()
    {
        if (++_leases == 1) ActiveChanged?.Invoke(this, EventArgs.Empty);
        return new Lease(this);
    }

    private void End()
    {
        if (--_leases == 0) ActiveChanged?.Invoke(this, EventArgs.Empty);
    }

    private sealed class Lease(InteractionService owner) : IDisposable
    {
        private bool _done;

        public void Dispose()
        {
            if (_done) return;
            _done = true;
            owner.End();
        }
    }
}
