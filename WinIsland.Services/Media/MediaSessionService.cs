using Microsoft.Extensions.Logging;
using Windows.Media.Control;
using Windows.Storage.Streams;
using WinIsland.Core.Interfaces;
using WinIsland.Core.Models;

namespace WinIsland.Services.Media;

/// <summary>
/// Follows the system's current media session (Spotify, browsers, Groove, ...) through the Windows
/// SMTC API. Change events are debounced because players fire several in a row for one track change.
/// The icon of the playing app comes from <see cref="IAppIconProvider"/>, which caches it.
/// </summary>
public sealed class MediaSessionService : IMediaSessionService, IDisposable
{
    private static readonly TimeSpan Debounce = TimeSpan.FromMilliseconds(150);

    private readonly ILogger<MediaSessionService> _log;
    private readonly IAppIconProvider _icons;
    private readonly object _gate = new();
    private readonly SemaphoreSlim _refreshGate = new(1, 1);

    private GlobalSystemMediaTransportControlsSessionManager? _manager;
    private GlobalSystemMediaTransportControlsSession? _session;
    private SessionHook? _hook;
    private CancellationTokenSource? _debounce;
    private bool _disposed;

    private string _thumbKey = "";
    private byte[]? _thumb;
    private volatile MediaInfo? _current;

    public MediaSessionService(ILogger<MediaSessionService> log, IAppIconProvider icons)
    {
        _log = log;
        _icons = icons;
    }

    public MediaInfo? Current => _current;
    public event EventHandler<MediaInfo?>? Changed;

    public async Task StartAsync()
    {
        try
        {
            _manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            _manager.CurrentSessionChanged += (_, _) => AttachSession();
            AttachSession();
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Media session manager is unavailable; the Music module will stay empty");
        }
    }

    public Task PlayPauseAsync() => Command(s => s.TryTogglePlayPauseAsync().AsTask());
    public Task NextAsync() => Command(s => s.TrySkipNextAsync().AsTask());
    public Task PreviousAsync() => Command(s => s.TrySkipPreviousAsync().AsTask());

    private async Task Command(Func<GlobalSystemMediaTransportControlsSession, Task> action)
    {
        var session = _session;
        if (session is null) return;
        try { await action(session); }
        catch (Exception ex) { _log.LogDebug(ex, "Media command failed"); }
    }

    private void AttachSession()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _hook?.Dispose();
            _hook = null;

            _session = _manager?.GetCurrentSession();
            if (_session is not null) _hook = new SessionHook(_session, ScheduleRefresh);
        }
        ScheduleRefresh();
    }

    private void ScheduleRefresh()
    {
        CancellationToken token;
        lock (_gate)
        {
            if (_disposed) return;
            _debounce?.Cancel();
            _debounce?.Dispose();
            _debounce = new CancellationTokenSource();
            token = _debounce.Token;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(Debounce, token).ConfigureAwait(false);
                await RefreshAsync().ConfigureAwait(false);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { _log.LogDebug(ex, "Media refresh failed"); }
        });
    }

    private async Task RefreshAsync()
    {
        await _refreshGate.WaitAsync().ConfigureAwait(false);
        try
        {
            var session = _session;
            if (session is null)
            {
                Publish(null);
                return;
            }

            var props = await session.TryGetMediaPropertiesAsync();
            var playback = session.GetPlaybackInfo();
            var timeline = session.GetTimelineProperties();
            var controls = playback.Controls;

            string key = string.Join('\u001f', props.Title, props.Artist, props.AlbumTitle);
            if (key != _thumbKey)
            {
                _thumb = await ReadThumbnailAsync(props.Thumbnail);
                _thumbKey = key;
            }

            string? appId = session.SourceAppUserModelId;
            var icon = LookUpIcon(appId);      // cached per app, so only the first track of an app pays for it

            var length = timeline.EndTime - timeline.StartTime;
            Publish(new MediaInfo(
                props.Title ?? "", props.Artist ?? "", props.AlbumTitle ?? "",
                playback.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing,
                timeline.Position - timeline.StartTime,
                length > TimeSpan.Zero ? length : TimeSpan.Zero,
                timeline.LastUpdatedTime,
                controls.IsPreviousEnabled, controls.IsNextEnabled,
                controls.IsPlayEnabled || controls.IsPauseEnabled,
                _thumb, MediaSource.Friendly(appId))
            {
                SourceIcon = icon,
            });
        }
        catch (Exception ex)
        {
            _log.LogDebug(ex, "Reading the media session failed");
        }
        finally { _refreshGate.Release(); }
    }

    private IconPixels? LookUpIcon(string? appId)
    {
        try { return _icons.Get(appId); }
        catch (Exception ex)
        {
            _log.LogDebug(ex, "Looking up the app icon failed");
            return null;
        }
    }

    private void Publish(MediaInfo? info)
    {
        _current = info;
        Changed?.Invoke(this, info);
    }

    private static async Task<byte[]?> ReadThumbnailAsync(IRandomAccessStreamReference? reference)
    {
        if (reference is null) return null;
        try
        {
            using var stream = await reference.OpenReadAsync();
            ulong size = stream.Size;
            if (size == 0 || size > 8 * 1024 * 1024) return null;

            using var reader = new DataReader(stream.GetInputStreamAt(0));
            await reader.LoadAsync((uint)size);
            var bytes = new byte[size];
            reader.ReadBytes(bytes);
            return bytes;
        }
        catch { return null; }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            _debounce?.Cancel();
            _debounce?.Dispose();
            _hook?.Dispose();
            _hook = null;
        }
    }

    private sealed class SessionHook : IDisposable
    {
        private readonly GlobalSystemMediaTransportControlsSession _session;
        private readonly Action _changed;

        public SessionHook(GlobalSystemMediaTransportControlsSession session, Action changed)
        {
            _session = session;
            _changed = changed;
            session.MediaPropertiesChanged += OnProperties;
            session.PlaybackInfoChanged += OnPlayback;
            session.TimelinePropertiesChanged += OnTimeline;
        }

        private void OnProperties(GlobalSystemMediaTransportControlsSession s, MediaPropertiesChangedEventArgs e) => _changed();
        private void OnPlayback(GlobalSystemMediaTransportControlsSession s, PlaybackInfoChangedEventArgs e) => _changed();
        private void OnTimeline(GlobalSystemMediaTransportControlsSession s, TimelinePropertiesChangedEventArgs e) => _changed();

        public void Dispose()
        {
            _session.MediaPropertiesChanged -= OnProperties;
            _session.PlaybackInfoChanged -= OnPlayback;
            _session.TimelinePropertiesChanged -= OnTimeline;
        }
    }
}
