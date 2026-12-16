using WinIsland.Core.Interfaces;
using WinIsland.Services.Native;

namespace WinIsland.Services.Platform;

/// <summary>
/// Uses the shell's own "user notification state", the same signal that mutes toast notifications while a
/// game, a fullscreen video or a presentation owns the screen.
/// </summary>
public sealed class FullscreenDetector : IFullscreenDetector
{
    public bool IsFullscreenAppActive()
    {
        try
        {
            if (NativeMethods.SHQueryUserNotificationState(out int state) != 0) return false;
            return IsFullscreenState(state);
        }
        catch (Exception) { return false; }
    }

    // QUNS_BUSY = 2 (fullscreen app), QUNS_RUNNING_D3D_FULL_SCREEN = 3, QUNS_PRESENTATION_MODE = 4
    internal static bool IsFullscreenState(int state) => state is 2 or 3 or 4;
}
