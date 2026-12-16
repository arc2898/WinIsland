using WinIsland.Core.Interfaces;

namespace WinIsland.Tests.Support;

/// <summary>
/// A UI thread the test steps by hand. <see cref="Post"/> queues work from any thread; <see cref="Flush"/> and
/// <see cref="Run"/> carry out work "on the UI thread", and <see cref="CheckAccess"/> is true only while they do. That
/// lets a test see which thread changed what: an event raised from a background thread must reach the view model's
/// properties through a Post, never directly.
/// </summary>
public sealed class SteppedUi : IUiDispatcher
{
    [ThreadStatic] private static int _depth;      // above zero while this thread is carrying out UI work

    private readonly Queue<Action> _queue = new();

    public bool CheckAccess() => _depth > 0;

    public void Post(Action action)
    {
        lock (_queue) _queue.Enqueue(action);
    }

    public int Pending
    {
        get { lock (_queue) return _queue.Count; }
    }

    /// <summary>Does <paramref name="action"/> as UI work.</summary>
    public void Run(Action action)
    {
        _depth++;
        try { action(); }
        finally { _depth--; }
    }

    /// <summary>Carries out everything posted so far (and whatever that posts), in the order it was posted.</summary>
    public void Flush() => Run(() =>
    {
        while (true)
        {
            Action next;
            lock (_queue)
            {
                if (_queue.Count == 0) return;
                next = _queue.Dequeue();
            }
            next();
        }
    });
}
