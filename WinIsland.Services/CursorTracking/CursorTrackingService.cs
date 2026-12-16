using Microsoft.Extensions.Logging;
using WinIsland.Core.Interfaces;
using WinIsland.Core.Models;
using WinIsland.Services.Native;

namespace WinIsland.Services.CursorTracking;

public sealed class CursorTrackingService : ICursorTrackingService, IDisposable
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(33); // ~30 Hz
    private const long FullscreenCheckMs = 500;

    private sealed record Regions(ScreenRect Activation, ScreenRect? Island);

    private readonly ISettingsService _settings;
    private readonly IFullscreenDetector _fullscreen;
    private readonly ILogger<CursorTrackingService> _log;
    private volatile Regions? _regions;
    private volatile bool _suppressed;
    private CancellationTokenSource? _cts;

    public event EventHandler? EdgeActivated;
    public event EventHandler<bool>? EngagedChanged;
    public event EventHandler<bool>? SuppressedChanged;

    public CursorTrackingService(ISettingsService settings, IFullscreenDetector fullscreen,
        ILogger<CursorTrackingService> log)
    {
        _settings = settings;
        _fullscreen = fullscreen;
        _log = log;
    }

    public bool Suppressed => _suppressed;

    public void SetRegions(ScreenRect activation, ScreenRect? island) =>
        _regions = new Regions(activation, island);

    public void Start()
    {
        if (_cts is not null) return;
        _cts = new CancellationTokenSource();
        var token = _cts.Token;
        _ = Task.Run(() => LoopAsync(token));
    }

    public void Stop()
    {
        _cts?.Cancel();
        _cts?.Dispose();
        _cts = null;
    }

    public void Dispose() => Stop();

    private async Task LoopAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(PollInterval);
        long enteredAt = 0, lastFullscreenCheck = 0;
        bool fired = false, dragSuppressed = false, engaged = false;

        while (!ct.IsCancellationRequested)
        {
            try
            {
                if (!await timer.WaitForNextTickAsync(ct)) break;

                long now = Environment.TickCount64;
                if (now - lastFullscreenCheck >= FullscreenCheckMs)
                {
                    lastFullscreenCheck = now;
                    UpdateSuppressed();
                }

                var r = _regions;
                if (r is null || !NativeMethods.GetCursorPos(out var p)) continue;

                bool down = NativeMethods.IsMouseButtonDown();
                bool inZone = r.Activation.Contains(p.X, p.Y);

                // Entering the zone with a button held (window drag/snap) suppresses
                // activation until the cursor leaves the zone again.
                if (!inZone) { enteredAt = 0; fired = false; dragSuppressed = false; }
                else if (down) { dragSuppressed = true; enteredAt = 0; }

                bool blocked = _suppressed;
                bool overIsland = !blocked && r.Island is { } isl && isl.Contains(p.X, p.Y);
                bool nowEngaged = overIsland || (inZone && !dragSuppressed && !down && !blocked);
                if (nowEngaged != engaged)
                {
                    engaged = nowEngaged;
                    EngagedChanged?.Invoke(this, engaged);
                }

                if (inZone && !dragSuppressed && !down && !fired && !blocked)
                {
                    if (enteredAt == 0) enteredAt = now;
                    else if (now - enteredAt >= _settings.Current.ActivationDwellMs)
                    {
                        fired = true;
                        EdgeActivated?.Invoke(this, EventArgs.Empty);
                    }
                }
            }
            catch (OperationCanceledException) { break; }
            catch (Exception ex) { _log.LogError(ex, "Cursor tracking tick failed"); }
        }
    }

    private void UpdateSuppressed()
    {
        bool now = _settings.Current.SuppressInFullscreen && _fullscreen.IsFullscreenAppActive();
        if (now == _suppressed) return;
        _suppressed = now;
        SuppressedChanged?.Invoke(this, now);
    }
}
