using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging;
using WinIsland.Core;
using WinIsland.Services.Native;

namespace WinIsland.Services.Monitoring;

/// <summary>
/// GPU utilisation through the "GPU Engine" performance counters (PDH). There is no simple API for this.
/// The query is recreated every 20 s because new processes bring new counter instances, and the counter is
/// read at most every 2 s because enumerating instances is not free. Returns null when unavailable.
/// </summary>
internal sealed class GpuCounter : IDisposable
{
    private const string CounterPath = @"\GPU Engine(*)\Utilization Percentage";
    private const uint PDH_FMT_DOUBLE = 0x00000200;
    private const uint PDH_MORE_DATA = 0x800007D2;
    private static readonly TimeSpan Reopen = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan MinInterval = TimeSpan.FromSeconds(2);

    private readonly TimeProvider _time;
    private readonly ILogger _log;
    private IntPtr _query, _counter;
    private long _openedAt, _readAt;
    private int _failures;
    private bool _disabled;
    private double? _last;

    public GpuCounter(TimeProvider time, ILogger log)
    {
        _time = time;
        _log = log;
    }

    public double? Read()
    {
        if (_disabled) return null;
        try
        {
            if (_query != IntPtr.Zero && _time.GetElapsedTime(_readAt) < MinInterval) return _last;

            if (_query == IntPtr.Zero || _time.GetElapsedTime(_openedAt) > Reopen)
            {
                Close();
                if (!Open()) return Fail();
                _readAt = _time.GetTimestamp();
                return _last;    // a rate counter needs two samples; keep showing the last value meanwhile
            }

            _readAt = _time.GetTimestamp();
            if (NativeMethods.PdhCollectQueryData(_query) != 0) return Fail();

            uint size = 0, count;
            uint rc = NativeMethods.PdhGetFormattedCounterArray(_counter, PDH_FMT_DOUBLE, ref size, out count, IntPtr.Zero);
            if (rc != PDH_MORE_DATA || size == 0) return _last;

            IntPtr buffer = Marshal.AllocHGlobal((int)size);
            try
            {
                rc = NativeMethods.PdhGetFormattedCounterArray(_counter, PDH_FMT_DOUBLE, ref size, out count, buffer);
                if (rc != 0) return _last;
                _last = ResourceMath.GpuPercent(ReadItems(buffer, (int)count));
                _failures = 0;
                return _last;
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }
        catch (Exception ex)
        {
            _log.LogDebug(ex, "GPU counter read failed");
            return Fail();
        }
    }

    // PDH_FMT_COUNTERVALUE_ITEM_W: { LPWSTR szName; PDH_FMT_COUNTERVALUE { DWORD CStatus; union { ..., double } } }.
    // The union is 8-byte aligned, so the value sits at offset 16 on x64 and 8 on x86.
    private static IEnumerable<KeyValuePair<string, double>> ReadItems(IntPtr buffer, int count)
    {
        int statusOffset = IntPtr.Size;
        int valueOffset = IntPtr.Size == 8 ? 16 : 8;
        int stride = valueOffset + 8;

        for (int i = 0; i < count; i++)
        {
            IntPtr item = buffer + i * stride;
            string? name = Marshal.PtrToStringUni(Marshal.ReadIntPtr(item));
            int status = Marshal.ReadInt32(item, statusOffset);      // 0 = valid data, 1 = new data
            if (name is null || (status != 0 && status != 1)) continue;
            double value = BitConverter.Int64BitsToDouble(Marshal.ReadInt64(item, valueOffset));
            yield return new KeyValuePair<string, double>(name, value);
        }
    }

    private bool Open()
    {
        if (NativeMethods.PdhOpenQuery(null, IntPtr.Zero, out _query) != 0) { _query = IntPtr.Zero; return false; }
        if (NativeMethods.PdhAddEnglishCounter(_query, CounterPath, IntPtr.Zero, out _counter) != 0)
        {
            Close();
            return false;
        }
        NativeMethods.PdhCollectQueryData(_query);   // prime
        _openedAt = _time.GetTimestamp();
        return true;
    }

    private double? Fail()
    {
        if (++_failures >= 3)
        {
            _disabled = true;     // no GPU counters on this machine (VM, old driver): stop trying
            Close();
        }
        return _last;
    }

    private void Close()
    {
        if (_query != IntPtr.Zero) NativeMethods.PdhCloseQuery(_query);
        _query = _counter = IntPtr.Zero;
    }

    public void Dispose() => Close();
}
