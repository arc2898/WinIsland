namespace WinIsland.App.ControlCenter;

/// <summary>
/// The brightness of a laptop's built-in screen, through WMI (late bound, so that no package is needed). A desktop with an
/// external monitor has no such control: <see cref="Get"/> then returns null and the panel hides the slider.
/// </summary>
internal sealed class BrightnessService
{
    private static dynamic? Connect()
    {
        var type = Type.GetTypeFromProgID("WbemScripting.SWbemLocator");
        if (type is null) return null;
        dynamic locator = Activator.CreateInstance(type)!;
        return locator.ConnectServer(".", @"root\wmi");
    }

    /// <summary>0 to 100, or null when this screen cannot be dimmed from here.</summary>
    public int? Get()
    {
        try
        {
            dynamic? wmi = Connect();
            if (wmi is null) return null;
            foreach (dynamic monitor in wmi.ExecQuery("SELECT CurrentBrightness FROM WmiMonitorBrightness WHERE Active = TRUE"))
                return (int)Convert.ToInt32(monitor.CurrentBrightness);
        }
        catch { /* not supported */ }
        return null;
    }

    public void Set(int percent)
    {
        try
        {
            dynamic? wmi = Connect();
            if (wmi is null) return;
            int level = Math.Clamp(percent, 0, 100);
            foreach (dynamic method in wmi.ExecQuery("SELECT * FROM WmiMonitorBrightnessMethods WHERE Active = TRUE"))
                method.WmiSetBrightness(1, level);
        }
        catch { /* not supported */ }
    }
}
