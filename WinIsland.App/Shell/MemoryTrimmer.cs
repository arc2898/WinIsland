using System.Runtime;
using System.Runtime.InteropServices;

namespace WinIsland.App.Shell;

/// <summary>
/// Keeps the resident memory low: after a burst of activity (the dock rebuilt, a genie played, settings changed) and
/// every few minutes, it collects garbage once, compacts the heap and hands unused pages back to Windows. The pages come
/// back by themselves, a little slower, when something needs them. One timer, no work in between.
/// </summary>
internal static class MemoryTrimmer
{
    private static readonly TimeSpan Quiet = TimeSpan.FromSeconds(20), Periodic = TimeSpan.FromMinutes(4);
    private static Timer? _timer;

    [DllImport("kernel32.dll")] private static extern IntPtr GetCurrentProcess();
    [DllImport("psapi.dll")] private static extern bool EmptyWorkingSet(IntPtr process);

    /// <summary>Asks for a trim once things have been quiet for a while. Cheap to call often.</summary>
    public static void Request()
    {
        _timer ??= new Timer(_ => Trim());
        _timer.Change(Quiet, Periodic);
    }

    private static void Trim()
    {
        try
        {
            GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
            GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);
            GC.WaitForPendingFinalizers();
            EmptyWorkingSet(GetCurrentProcess());
        }
        catch { /* only an optimisation */ }
    }
}
