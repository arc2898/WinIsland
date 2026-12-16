using System.Runtime.InteropServices;

namespace WinIsland.App.ControlCenter;

/// <summary>The volume and mute of the default speakers, through the Windows Core Audio API.</summary>
internal sealed class AudioService
{
    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] private class MMDeviceEnumeratorCom { }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int dataFlow, int stateMask, out IntPtr devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice endpoint);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, int clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object endpoint);
    }

    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioEndpointVolume
    {
        [PreserveSig] int RegisterControlChangeNotify(IntPtr notify);
        [PreserveSig] int UnregisterControlChangeNotify(IntPtr notify);
        [PreserveSig] int GetChannelCount(out uint count);
        [PreserveSig] int SetMasterVolumeLevel(float db, ref Guid context);
        [PreserveSig] int SetMasterVolumeLevelScalar(float level, ref Guid context);
        [PreserveSig] int GetMasterVolumeLevel(out float db);
        [PreserveSig] int GetMasterVolumeLevelScalar(out float level);
        [PreserveSig] int SetChannelVolumeLevel(uint channel, float db, ref Guid context);
        [PreserveSig] int SetChannelVolumeLevelScalar(uint channel, float level, ref Guid context);
        [PreserveSig] int GetChannelVolumeLevel(uint channel, out float db);
        [PreserveSig] int GetChannelVolumeLevelScalar(uint channel, out float level);
        [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid context);
        [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
    }

    private static readonly Guid IidEndpointVolume = new("5CDF2C82-841E-4546-9722-0CF74078229A");
    private Guid _context = Guid.Empty;

    /// <summary>Runs <paramref name="use"/> with the default speakers' volume control; false when there is none.</summary>
    private bool WithVolume(Func<IAudioEndpointVolume, bool> use)
    {
        object? enumerator = null, device = null, endpoint = null;
        try
        {
            enumerator = new MMDeviceEnumeratorCom();
            if (((IMMDeviceEnumerator)enumerator).GetDefaultAudioEndpoint(0, 1, out var dev) != 0 || dev is null) return false;   // render, multimedia
            device = dev;
            var iid = IidEndpointVolume;
            if (dev.Activate(ref iid, 23, IntPtr.Zero, out endpoint) != 0 || endpoint is null) return false;                      // CLSCTX_ALL
            return use((IAudioEndpointVolume)endpoint);
        }
        catch { return false; }
        finally
        {
            foreach (var o in new[] { endpoint, device, enumerator })
                if (o is not null && Marshal.IsComObject(o)) Marshal.ReleaseComObject(o);
        }
    }

    /// <summary>0 to 1, or null when there is no sound device.</summary>
    public float? GetVolume()
    {
        float v = 0;
        return WithVolume(e => e.GetMasterVolumeLevelScalar(out v) == 0) ? v : null;
    }

    public void SetVolume(float level) =>
        WithVolume(e => { float v = Math.Clamp(level, 0f, 1f); return e.SetMasterVolumeLevelScalar(v, ref _context) == 0; });

    public bool? GetMute()
    {
        bool m = false;
        return WithVolume(e => e.GetMute(out m) == 0) ? m : null;
    }

    public void SetMute(bool mute) => WithVolume(e => e.SetMute(mute, ref _context) == 0);
}
