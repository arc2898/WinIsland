using WinIsland.Services.Native;

namespace WinIsland.Services.Platform;

internal static class PackageIdentity
{
    private const int AppModelErrorNoPackage = 15700;

    /// <summary>True when running from an MSIX package (autostart then goes through a StartupTask).</summary>
    public static bool IsPackaged { get; } = Detect();

    private static bool Detect()
    {
        try
        {
            uint length = 0;
            return NativeMethods.GetCurrentPackageFullName(ref length, null) != AppModelErrorNoPackage;
        }
        catch (Exception) { return false; }
    }
}
