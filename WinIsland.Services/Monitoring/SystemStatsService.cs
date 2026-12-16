using Microsoft.Extensions.Logging;
using WinIsland.Core.Interfaces;
using WinIsland.Core.Models;

namespace WinIsland.Services.Monitoring;

/// <summary>
/// Feeds the top bar's CPU, memory and network readings. It owns a lite <see cref="ResourceSampler"/> of its own, so the
/// rates the Resources module computes are not disturbed (rates come from the difference between two consecutive
/// readings of one sampler). Reads once a second while started; the first reading only sets the baseline for the rates
/// and is not published.
/// </summary>
public sealed class SystemStatsService : ISystemStatsService, IDisposable
{
    // The baseline reading comes soon after Start; the first published one a period later.
    private static readonly TimeSpan FirstDelay = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan Period = TimeSpan.FromSeconds(1);

    private readonly IResourceSampler _sampler;
    private readonly TimeProvider _time;
    private readonly ILogger<SystemStatsService> _log;
    private readonly object _gate = new();

    private ITimer? _timer;
    private int _generation;        // bumped by every Start and Stop; guarded by _gate
    private int _busy;              // 1 while a reading runs, so a slow one is never overlapped by the next
    private int _sampledGeneration; // only touched by the reading that holds _busy
    private bool _baselineTaken;    // same
    private ResourceSnapshot? _latest;

    public SystemStatsService(TimeProvider time, ILogger<SystemStatsService> log, ILoggerFactory loggers)
        : this(new ResourceSampler(time, loggers.CreateLogger<ResourceSampler>(), lite: true), time, log)
    {
    }

    internal SystemStatsService(IResourceSampler sampler, TimeProvider time, ILogger<SystemStatsService> log)
    {
        _sampler = sampler;
        _time = time;
        _log = log;
    }

    public ResourceSnapshot? Latest => Volatile.Read(ref _latest);

    public event EventHandler<ResourceSnapshot>? Updated;

    public void Start()
    {
        lock (_gate)
        {
            if (_timer is not null) return;
            _generation++;
            _timer = _time.CreateTimer(OnTimer, null, FirstDelay, Period);
        }
    }

    public void Stop()
    {
        ITimer? timer;
        lock (_gate)
        {
            timer = _timer;
            if (timer is null) return;
            _timer = null;
            _generation++;
            Volatile.Write(ref _latest, null);      // a restart must not show stale numbers
        }
        timer.Dispose();
    }

    public void Dispose() => Stop();

    private void OnTimer(object? state)
    {
        if (Interlocked.CompareExchange(ref _busy, 1, 0) != 0) return;

        try
        {
            int generation;
            lock (_gate)
            {
                if (_timer is null) return;     // stopped while this tick was queued
                generation = _generation;
            }

            if (generation != _sampledGeneration)
            {
                _sampler.Reset();               // a new run starts from a fresh baseline
                _sampledGeneration = generation;
                _baselineTaken = false;
            }

            var snapshot = _sampler.Sample();
            if (!_baselineTaken)
            {
                _baselineTaken = true;
                return;
            }

            lock (_gate)
            {
                if (_timer is null || generation != _generation) return;    // stopped or restarted meanwhile
                Volatile.Write(ref _latest, snapshot);
            }

            Updated?.Invoke(this, snapshot);
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Reading the top bar's system stats failed");
        }
        finally
        {
            Volatile.Write(ref _busy, 0);
        }
    }
}
