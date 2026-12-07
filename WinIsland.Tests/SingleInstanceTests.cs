using WinIsland.App.Shell;

namespace WinIsland.Tests;

/// <summary>
/// Every test uses its own kernel-object names, so these never talk to a WinIsland that happens to be running on
/// the machine that runs the tests (a "quit" sent to the real names would close it).
/// </summary>
public class SingleInstanceTests
{
    private static string UniqueName() => @"Local\WinIslandTest." + Guid.NewGuid().ToString("N");

    [Fact]
    public void Only_the_first_copy_is_first()
    {
        string name = UniqueName();
        using var first = new SingleInstance(name);
        using var second = new SingleInstance(name);

        Assert.True(first.IsFirst);
        Assert.False(second.IsFirst);
    }

    [Fact]
    public void A_second_copy_wakes_the_first()
    {
        string name = UniqueName();
        using var first = new SingleInstance(name);
        using var woken = new ManualResetEventSlim();
        first.Listen(onActivate: woken.Set, onQuit: () => { });

        using var second = new SingleInstance(name);
        second.SignalFirst();

        Assert.True(woken.Wait(TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public void A_quit_request_reaches_the_first_copy_and_is_not_mistaken_for_a_second_start()
    {
        string name = UniqueName();
        using var first = new SingleInstance(name);
        using var quit = new ManualResetEventSlim();
        int activations = 0;
        first.Listen(onActivate: () => Interlocked.Increment(ref activations), onQuit: quit.Set);

        Assert.True(SingleInstance.SignalQuit(name));

        Assert.True(quit.Wait(TimeSpan.FromSeconds(5)));
        Assert.Equal(0, Volatile.Read(ref activations));
    }

    [Fact]
    public void Asking_nothing_to_quit_is_harmless()
    {
        Assert.False(SingleInstance.SignalQuit(UniqueName()));
    }
}
