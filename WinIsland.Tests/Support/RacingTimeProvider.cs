namespace WinIsland.Tests.Support;

/// <summary>
/// A <see cref="FakeTimeProvider"/> whose timers can run their callback while the code that created (or re-armed) them
/// is still busy, as a real timer does when its callback reaches a thread-pool thread before the creating thread has
/// moved on. A timer that becomes due at once runs its callback right inside <c>CreateTimer</c> or <c>Change</c>, before
/// the call returns; every other due time is left to the fake clock and fires from <see cref="FakeTimeProvider.Advance"/>.
/// Tests can also run a callback by hand with <see cref="RacingTimer.Fire"/>, e.g. to play a tick that was already on its
/// way when its owner stopped.
/// </summary>
public sealed class RacingTimeProvider : TimeProvider
{
    private readonly FakeTimeProvider _clock;
    private readonly List<RacingTimer> _timers = new();

    public RacingTimeProvider(FakeTimeProvider clock) => _clock = clock;

    public override DateTimeOffset GetUtcNow() => _clock.GetUtcNow();
    public override long GetTimestamp() => _clock.GetTimestamp();
    public override long TimestampFrequency => _clock.TimestampFrequency;
    public override TimeZoneInfo LocalTimeZone => _clock.LocalTimeZone;

    public IReadOnlyList<RacingTimer> Timers => _timers;

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        var timer = new RacingTimer(_clock, callback, state);
        _timers.Add(timer);
        timer.Change(dueTime, period);      // a timer due at once has already run when this returns: the caller has no handle yet
        return timer;
    }
}

public sealed class RacingTimer : ITimer
{
    private readonly ITimer _scheduled;     // a plain fake timer, for every due time other than "now"
    private readonly TimerCallback _callback;
    private readonly object? _state;

    internal RacingTimer(FakeTimeProvider clock, TimerCallback callback, object? state)
    {
        _callback = callback;
        _state = state;
        _scheduled = clock.CreateTimer(callback, state, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
    }

    public int Fired { get; private set; }
    public bool IsDisposed { get; private set; }

    public bool Change(TimeSpan dueTime, TimeSpan period)
    {
        if (IsDisposed) return false;
        if (dueTime != TimeSpan.Zero) return _scheduled.Change(dueTime, period);

        _scheduled.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        Fire();
        return true;
    }

    // A callback that arms its timer for "now" again, from inside the callback, would recurse until the stack runs out and
    // take the whole test run down with it. Nothing legitimate nests this deep, so it fails with a message instead.
    private const int MaxNesting = 100;
    private int _nesting;

    /// <summary>Runs the callback now, whatever the state of the timer: the tick that was already on its way.</summary>
    public void Fire()
    {
        if (_nesting >= MaxNesting)
            throw new InvalidOperationException(
                $"The timer's callback re-armed it for the current time {MaxNesting} times in a row, each from inside the last.");

        Fired++;
        _nesting++;
        try { _callback(_state); }
        finally { _nesting--; }
    }

    public void Dispose()
    {
        IsDisposed = true;
        _scheduled.Dispose();
    }

    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }
}
