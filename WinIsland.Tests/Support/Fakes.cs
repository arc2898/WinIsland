using System.Collections.Concurrent;
using System.IO;
using WinIsland.Core.Interfaces;
using WinIsland.Core.Models;

namespace WinIsland.Tests.Support;

public sealed class FakeSettings : ISettingsService
{
    public FakeSettings(AppSettings? initial = null) => Current = (initial ?? new AppSettings()).Normalized();

    public AppSettings Current { get; private set; }
    public event EventHandler<AppSettings>? Changed;

    /// <summary>How many handlers listen to <see cref="Changed"/> (a view model must let go of it when it stops).</summary>
    public int ChangedSubscribers => Changed?.GetInvocationList().Length ?? 0;

    public Task LoadAsync() => Task.CompletedTask;
    public Task FlushAsync() => Task.CompletedTask;

    /// <summary>How many times something wrote to the settings (a view that merely shows them must not).</summary>
    public int Updates { get; private set; }

    public Task UpdateAsync(Func<AppSettings, AppSettings> mutate)
    {
        Updates++;
        Current = mutate(Current).Normalized();
        Changed?.Invoke(this, Current);
        return Task.CompletedTask;
    }
}

/// <summary>Runs "UI thread" work immediately on the calling thread.</summary>
public sealed class InlineUi : IUiDispatcher
{
    public bool CheckAccess() => true;
    public void Post(Action action) => action();
}

/// <summary>Holds "UI thread" work until the test lets it run, to reproduce races between a post and what happens next.</summary>
public sealed class QueuedUi : IUiDispatcher
{
    private readonly Queue<Action> _queue = new();

    public bool CheckAccess() => true;
    public void Post(Action action) => _queue.Enqueue(action);
    public int Pending => _queue.Count;

    public void Flush()
    {
        while (_queue.Count > 0) _queue.Dequeue()();
    }
}

public sealed class FakeModule : IIslandModule
{
    private readonly ConcurrentQueue<string> _log;

    public FakeModule(string id, int order, ConcurrentQueue<string> log)
    {
        Id = id;
        Order = order;
        _log = log;
        Text = id;
    }

    public string Id { get; }
    public string DisplayName => Id;
    public int Order { get; }
    public string Text { get; set; }
    public string CollapsedText => Text;
    public CancellationToken LastToken { get; private set; }
    public bool ThrowOnCreateView { get; set; }
    public int ViewsCreated { get; private set; }

    public event EventHandler? CollapsedTextChanged;

    public void ChangeText(string text)
    {
        Text = text;
        CollapsedTextChanged?.Invoke(this, EventArgs.Empty);
    }

    public object CreateView()
    {
        if (ThrowOnCreateView) throw new InvalidOperationException("no view for you");
        ViewsCreated++;
        return new object();
    }

    public Task ActivateAsync(CancellationToken ct)
    {
        LastToken = ct;
        _log.Enqueue(Id + "+");
        return Task.CompletedTask;
    }

    public Task DeactivateAsync()
    {
        _log.Enqueue(Id + "-");
        return Task.CompletedTask;
    }
}

public static class Wait
{
    /// <summary>Polls until <paramref name="condition"/> holds (activation runs on the thread pool).</summary>
    public static async Task<bool> Until(Func<bool> condition, int timeoutMs = 3000)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        while (Environment.TickCount64 < deadline)
        {
            if (condition()) return true;
            await Task.Delay(5);
        }
        return condition();
    }
}

public sealed class FakeMonitors : IMonitorService
{
    public IReadOnlyList<MonitorInfo> Monitors { get; set; } = new[]
    {
        new MonitorInfo(@"\\.\DISPLAY1", new ScreenRect(0, 0, 1920, 1080), new ScreenRect(0, 0, 1920, 1040), true, 96),
        new MonitorInfo(@"\\.\DISPLAY2", new ScreenRect(1920, 0, 4480, 1440), new ScreenRect(1920, 0, 4480, 1400), false, 120),
    };

    public IReadOnlyList<MonitorInfo> GetMonitors() => Monitors;
    public MonitorInfo Resolve(AppSettings settings) => Monitors[0];
}

public sealed class FakeSampler : IResourceSampler
{
    private readonly Queue<ResourceSnapshot> _script;
    public int Resets, Samples;

    public FakeSampler(params ResourceSnapshot[] script) => _script = new Queue<ResourceSnapshot>(script);

    public void Reset() => Interlocked.Increment(ref Resets);

    public ResourceSnapshot Sample()
    {
        Interlocked.Increment(ref Samples);
        lock (_script) return _script.Count > 1 ? _script.Dequeue() : _script.Peek();
    }
}

public sealed class FakeMedia : IMediaSessionService
{
    public MediaInfo? Current { get; private set; }
    public event EventHandler<MediaInfo?>? Changed;
    public int PlayPauses, Nexts, Previouses;

    public int ChangedSubscribers => Changed?.GetInvocationList().Length ?? 0;

    public Task StartAsync() => Task.CompletedTask;
    public Task PlayPauseAsync() { Interlocked.Increment(ref PlayPauses); return Task.CompletedTask; }
    public Task NextAsync() { Interlocked.Increment(ref Nexts); return Task.CompletedTask; }
    public Task PreviousAsync() { Interlocked.Increment(ref Previouses); return Task.CompletedTask; }

    public void Raise(MediaInfo? info)
    {
        Current = info;
        Changed?.Invoke(this, info);
    }
}

/// <summary>In-memory twin of the SQLite repository, with the same ordering: open tasks first, newest first.</summary>
public sealed class FakeTodoRepository : ITodoRepository
{
    private readonly List<TodoItem> _items = new();
    private long _nextId = 1;
    public bool Fail { get; set; }

    public FakeTodoRepository(params (string Title, bool Done)[] seed)
    {
        foreach (var (title, done) in seed) _items.Add(new TodoItem(_nextId++, title, done, DateTime.UtcNow));
    }

    private void Check() { if (Fail) throw new IOException("disk on fire"); }

    public Task<IReadOnlyList<TodoItem>> GetAllAsync(CancellationToken ct = default)
    {
        Check();
        IReadOnlyList<TodoItem> result = _items.OrderBy(i => i.Done).ThenByDescending(i => i.Id).ToList();
        return Task.FromResult(result);
    }

    public Task<TodoItem> AddAsync(string title, CancellationToken ct = default)
    {
        Check();
        var item = new TodoItem(_nextId++, TodoText.Clean(title), false, DateTime.UtcNow);
        _items.Add(item);
        return Task.FromResult(item);
    }

    public Task SetDoneAsync(long id, bool done, CancellationToken ct = default)
    {
        Check();
        int i = _items.FindIndex(t => t.Id == id);
        if (i >= 0) _items[i] = _items[i] with { Done = done };
        return Task.CompletedTask;
    }

    public Task DeleteAsync(long id, CancellationToken ct = default)
    {
        Check();
        _items.RemoveAll(t => t.Id == id);
        return Task.CompletedTask;
    }

    public Task<int> ClearCompletedAsync(CancellationToken ct = default)
    {
        Check();
        return Task.FromResult(_items.RemoveAll(t => t.Done));
    }
}

public sealed class FakeAlerts : IIslandAlerts
{
    public List<(string ModuleId, TimeSpan Duration)> Peeks { get; } = new();
    public event EventHandler<WinIsland.Core.Events.PeekRequest>? PeekRequested;

    public void Peek(string moduleId, TimeSpan duration)
    {
        lock (Peeks) Peeks.Add((moduleId, duration));
        PeekRequested?.Invoke(this, new WinIsland.Core.Events.PeekRequest(moduleId, duration));
    }
}

/// <summary>A stats service the test drives by hand.</summary>
public sealed class FakeStatsService : ISystemStatsService
{
    public ResourceSnapshot? Latest { get; set; }
    public event EventHandler<ResourceSnapshot>? Updated;
    public int Starts, Stops;

    public int UpdatedSubscribers => Updated?.GetInvocationList().Length ?? 0;

    public void Start() => Starts++;
    public void Stop() => Stops++;

    /// <summary>A new reading, as the sampler would publish it.</summary>
    public void Raise(ResourceSnapshot snapshot)
    {
        Latest = snapshot;
        Updated?.Invoke(this, snapshot);
    }
}
