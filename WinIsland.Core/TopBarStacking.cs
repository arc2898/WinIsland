namespace WinIsland.Core;

/// <summary>
/// Decides when the top bar steps behind every other window. Two sources can say that a fullscreen app is in front: the
/// shell, which tells a bar that is registered with it as an app bar (once when the app starts, once when it ends), and
/// the cursor tracker's own check. What the shell said is worth nothing once the registration is gone (taken back, or lost
/// when Explorer restarted): the "ended" report that was never sent would otherwise leave the bar at the bottom for good.
/// Pure, so the rule can be tested away from Windows.
/// </summary>
public sealed class TopBarStacking
{
    private bool _shellSaysFullscreen;

    /// <summary>The shell's latest word: a fullscreen app started (true) or ended (false).</summary>
    public void ShellReported(bool fullscreenAppRunning) => _shellSaysFullscreen = fullscreenAppRunning;

    /// <summary>The shell does not send reports to the bar any more; whatever it said before is forgotten.</summary>
    public void ShellLost() => _shellSaysFullscreen = false;

    /// <summary>True when the bar belongs at the bottom of the stack.</summary>
    /// <param name="stayAwayFromFullscreen">The "Stay away from fullscreen apps and games" setting.</param>
    /// <param name="trackerSuppressed">The cursor tracker's own fullscreen check.</param>
    public bool ShouldStepBack(bool stayAwayFromFullscreen, bool trackerSuppressed) =>
        stayAwayFromFullscreen && (_shellSaysFullscreen || trackerSuppressed);
}
