namespace WinIsland.Tests.Support;

/// <summary>A clock that only moves when the test says so. Timers fire from <see cref="Advance"/>.</summary>
public sealed class FakeTimeProvider : TimeProvider
{
    private readonly List<FakeTimer> _timers = new();
    private DateTimeOffset _now;
    private TimeZoneInfo _zone = TimeZoneInfo.Utc;

    public FakeTimeProvider(DateTimeOffset? start = null) =>
        _now = start ?? new DateTimeOffset(2026, 9, 30, 12, 0, 0, TimeSpan.Zero);

    public override DateTimeOffset GetUtcNow() => _now;
    public override long GetTimestamp() => _now.UtcTicks;
    public override long TimestampFrequency => TimeSpan.TicksPerSecond;   // timestamps are clock ticks
    public override TimeZoneInfo LocalTimeZone => _zone;
    public void SetLocalTimeZone(TimeZoneInfo zone) => _zone = zone;

    public IReadOnlyList<FakeTimer> Timers => _timers;
    public int ActiveTimerCount { get { lock (_timers) return _timers.Count(t => t.IsActive); } }

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        var timer = new FakeTimer(this, callback, state);
        timer.Change(dueTime, period);
        lock (_timers) _timers.Add(timer);
        return timer;
    }

    // A timer that arms itself for "now" again and again would keep Advance going for ever, and a hung test run says
    // nothing about why. Far more firings than any test needs means exactly that, so it fails with a message instead.
    private const int MaxFiringsPerAdvance = 100_000;

    public void Advance(TimeSpan by)
    {
        var target = _now + by;
        int firings = 0;
        while (true)
        {
            FakeTimer? next = null;
            lock (_timers)
            {
                foreach (var t in _timers)
                    if (t.IsActive && t.Due!.Value <= target && (next is null || t.Due < next.Due)) next = t;
            }
            if (next is null) break;

            if (++firings > MaxFiringsPerAdvance)
                throw new InvalidOperationException(
                    $"A timer fired more than {MaxFiringsPerAdvance} times in one Advance({by}): it keeps arming itself for the current time.");

            _now = next.Due!.Value;
            next.Fire();
        }
        _now = target;
    }
}

public sealed class FakeTimer : ITimer
{
    private readonly FakeTimeProvider _owner;
    private readonly TimerCallback _callback;
    private readonly object? _state;

    internal FakeTimer(FakeTimeProvider owner, TimerCallback callback, object? state)
    {
        _owner = owner;
        _callback = callback;
        _state = state;
    }

    public DateTimeOffset? Due { get; private set; }
    public TimeSpan Period { get; private set; }
    public bool IsDisposed { get; private set; }
    public bool IsActive => !IsDisposed && Due is not null;

    public bool Change(TimeSpan dueTime, TimeSpan period)
    {
        if (IsDisposed) return false;
        Due = dueTime == Timeout.InfiniteTimeSpan ? null : _owner.GetUtcNow() + dueTime;
        Period = period == Timeout.InfiniteTimeSpan ? TimeSpan.Zero : period;
        return true;
    }

    internal void Fire()
    {
        // Reschedule first: the callback may call Change or Dispose, and that must win.
        Due = Period > TimeSpan.Zero ? Due + Period : null;
        _callback(_state);
    }

    public void Dispose()
    {
        IsDisposed = true;
        Due = null;
    }

    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }
}
