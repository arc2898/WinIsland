using WinIsland.Core.Modules;
using WinIsland.Tests.Support;

namespace WinIsland.Tests;

public class ModuleBaseTests
{
    private sealed class Probe : LoopingModule
    {
        private readonly TimeSpan _delay;
        public int Ticks;
        public bool Throw;
        public int Failures;
        public int InFlight, MaxInFlight;

        public Probe(TimeProvider time, TimeSpan? delay = null) : base("start", time) => _delay = delay ?? TimeSpan.FromSeconds(1);

        public override string Id => "probe";
        public override string DisplayName => "Probe";
        public override int Order => 1;
        public override object CreateView() => new object();

        public void SetText(string text) => SetCollapsedText(text);

        protected override void Tick()
        {
            int now = Interlocked.Increment(ref InFlight);
            MaxInFlight = Math.Max(MaxInFlight, now);
            Interlocked.Increment(ref Ticks);
            Interlocked.Decrement(ref InFlight);
            if (Throw) throw new InvalidOperationException("boom");
        }

        protected override TimeSpan NextDelay() => _delay;
        protected override void OnTickFailed(Exception ex) => Interlocked.Increment(ref Failures);
    }

    [Fact]
    public void Pill_text_changes_raise_the_event_once_and_only_for_real_changes()
    {
        var probe = new Probe(new FakeTimeProvider());
        int raised = 0;
        probe.CollapsedTextChanged += (_, _) => raised++;

        Assert.Equal("start", probe.CollapsedText);
        probe.SetText("start");
        Assert.Equal(0, raised);
        probe.SetText("next");
        probe.SetText("next");
        Assert.Equal(1, raised);
        Assert.Equal("next", probe.CollapsedText);
    }

    [Fact]
    public async Task Ticks_immediately_then_once_per_delay_while_active()
    {
        var time = new FakeTimeProvider();
        var probe = new Probe(time);

        await probe.ActivateAsync(CancellationToken.None);
        Assert.Equal(1, probe.Ticks);

        time.Advance(TimeSpan.FromSeconds(1));
        Assert.True(await Wait.Until(() => probe.Ticks == 2));
        time.Advance(TimeSpan.FromSeconds(1));
        Assert.True(await Wait.Until(() => probe.Ticks == 3));

        await probe.DeactivateAsync();
    }

    [Fact]
    public async Task Deactivate_stops_ticking_and_activate_can_start_again()
    {
        var time = new FakeTimeProvider();
        var probe = new Probe(time);

        await probe.ActivateAsync(CancellationToken.None);
        await probe.DeactivateAsync();
        int after = probe.Ticks;
        time.Advance(TimeSpan.FromSeconds(30));
        await Task.Delay(50);
        Assert.Equal(after, probe.Ticks);

        await probe.ActivateAsync(CancellationToken.None);
        Assert.Equal(after + 1, probe.Ticks);
        await probe.DeactivateAsync();
    }

    [Fact]
    public async Task A_cancelled_token_stops_the_loop_too()
    {
        var time = new FakeTimeProvider();
        var probe = new Probe(time);
        using var cts = new CancellationTokenSource();

        await probe.ActivateAsync(cts.Token);
        cts.Cancel();
        await Task.Delay(30);
        time.Advance(TimeSpan.FromSeconds(10));
        await Task.Delay(50);
        Assert.Equal(1, probe.Ticks);
        await probe.DeactivateAsync();
    }

    [Fact]
    public async Task A_failing_tick_is_reported_and_does_not_stop_the_loop()
    {
        var time = new FakeTimeProvider();
        var probe = new Probe(time) { Throw = true };

        await probe.ActivateAsync(CancellationToken.None);
        Assert.Equal(1, probe.Failures);
        time.Advance(TimeSpan.FromSeconds(1));
        Assert.True(await Wait.Until(() => probe.Failures == 2));
        await probe.DeactivateAsync();
    }

    [Fact]
    public async Task Activating_twice_never_runs_two_loops()
    {
        var time = new FakeTimeProvider();
        var probe = new Probe(time);

        await probe.ActivateAsync(CancellationToken.None);
        await probe.ActivateAsync(CancellationToken.None);
        int before = probe.Ticks;
        time.Advance(TimeSpan.FromSeconds(1));
        Assert.True(await Wait.Until(() => probe.Ticks >= before + 1));   // the surviving loop ticks (polled, so a slow machine can't fail this)
        await Task.Delay(100);                                            // room for a stray second loop to add its own tick
        Assert.Equal(before + 1, probe.Ticks);                            // only the second loop is alive
        await probe.DeactivateAsync();
    }
}
