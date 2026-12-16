namespace WinIsland.App.Shell;

/// <summary>
/// One running copy only. Starting WinIsland again (Start menu, a shortcut) signals the first copy, which
/// opens its Settings window. That is the only way to "open" a program that lives in the tray.
/// <c>WinIsland.exe --quit</c> signals it to exit instead; setup and the uninstaller use that to close the app
/// before they replace or remove its files.
/// </summary>
internal sealed class SingleInstance : IDisposable
{
    // The three kernel objects are named <prefix>.SingleInstance / .Activate / .Quit. The installer looks for the
    // mutex by its full name (Local\WinIsland.SingleInstance), so the default prefix must not change.
    internal const string DefaultName = @"Local\WinIsland";

    private readonly Mutex _mutex;
    private readonly EventWaitHandle _activate;
    private readonly EventWaitHandle _quit;
    private readonly bool _owner;
    private volatile bool _disposed;

    /// <param name="name">Prefix of the kernel object names. Only tests use anything but the default.</param>
    public SingleInstance(string name = DefaultName)
    {
        _mutex = new Mutex(initiallyOwned: true, name + ".SingleInstance", out _owner);
        _activate = new EventWaitHandle(false, EventResetMode.AutoReset, name + ".Activate");
        _quit = new EventWaitHandle(false, EventResetMode.AutoReset, name + ".Quit");
    }

    public bool IsFirst => _owner;

    /// <summary>Called by a second copy: wakes the first one.</summary>
    public void SignalFirst() => _activate.Set();

    /// <summary>
    /// Asks the running copy, if there is one, to exit. Returns false when nothing is running.
    /// Static on purpose: the copy that sends the request must not become "the first copy" itself.
    /// </summary>
    public static bool SignalQuit(string name = DefaultName)
    {
        try
        {
            using var quit = EventWaitHandle.OpenExisting(name + ".Quit");
            return quit.Set();
        }
        catch (WaitHandleCannotBeOpenedException) { return false; }     // nothing is running
        catch (UnauthorizedAccessException) { return false; }           // belongs to somebody else
    }

    /// <summary>
    /// Called by the first copy. Runs <paramref name="onActivate"/> (on a background thread) whenever a second copy
    /// starts, and <paramref name="onQuit"/> once when somebody asks it to exit.
    /// </summary>
    public void Listen(Action onActivate, Action onQuit)
    {
        var thread = new Thread(() =>
        {
            var handles = new WaitHandle[] { _activate, _quit };
            try
            {
                while (!_disposed)
                {
                    int which = WaitHandle.WaitAny(handles);
                    if (_disposed) break;
                    if (which == 1)
                    {
                        onQuit();
                        break;
                    }
                    onActivate();
                }
            }
            catch (ObjectDisposedException) { /* shutting down */ }
        })
        { IsBackground = true, Name = "WinIsland.SingleInstance" };
        thread.Start();
    }

    public void Dispose()
    {
        _disposed = true;
        try { _activate.Set(); } catch (ObjectDisposedException) { }
        if (_owner)
        {
            try { _mutex.ReleaseMutex(); }
            catch (ApplicationException) { /* released from another thread: the OS frees it at exit */ }
        }
    }
}
