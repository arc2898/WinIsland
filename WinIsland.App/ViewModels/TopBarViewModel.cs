using System.Globalization;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using WinIsland.Core;
using WinIsland.Core.Interfaces;
using WinIsland.Core.Models;
using WinIsland.Modules.Clock;
using WinIsland.Modules.Music;

namespace WinIsland.App.ViewModels;

/// <summary>
/// What the top bar shows: the time and date, what is playing, and CPU, memory and network. It listens to the
/// settings, the stats service and the media session only between <see cref="Start"/> and <see cref="Stop"/>, so a
/// hidden bar costs nothing. Everything the window binds to is changed on the UI thread.
/// </summary>
public sealed partial class TopBarViewModel : ObservableObject, IDisposable
{
    private readonly ISettingsService _settings;
    private readonly ISystemStatsService _stats;
    private readonly IMediaSessionService _media;
    private readonly IUiDispatcher _ui;
    private readonly TimeProvider _time;
    private readonly object _gate = new();

    private ITimer? _clock;
    private bool _running;
    private bool _musicWanted = true;       // the setting; the chip also needs something to show
    private bool _hasMusic;

    // The pictures are decoded once per track and per app, however often the session reports a change.
    private byte[]? _artBytes;
    private ImageSource? _art;
    private IconPixels? _iconPixels;
    private ImageSource? _icon;

    [ObservableProperty] private string _clockText = "";
    [ObservableProperty] private string _dateText = "";
    [ObservableProperty] private bool _showClock = true;

    [ObservableProperty] private string _cpuText = TopBarFormat.Cpu((double?)null);
    [ObservableProperty] private string _ramText = TopBarFormat.Ram((double?)null);
    [ObservableProperty] private string _ramTip = "";
    [ObservableProperty] private string _netText = TopBarFormat.NetworkUnknown;
    [ObservableProperty] private bool _showStats = true;
    [ObservableProperty] private bool _showControlCenter = true;

    [ObservableProperty] private bool _showMusic;
    [ObservableProperty] private string _musicTitle = "";
    [ObservableProperty] private string _musicSubtitle = "";
    [ObservableProperty] private bool _hasMusicSubtitle;
    [ObservableProperty] private ImageSource? _musicImage;
    [ObservableProperty] private bool _isMusicPlaying;

    public TopBarViewModel(ISettingsService settings, ISystemStatsService stats, IMediaSessionService media,
        IUiDispatcher ui, TimeProvider time)
    {
        _settings = settings;
        _stats = stats;
        _media = media;
        _ui = ui;
        _time = time;
    }

    /// <summary>UI thread. Takes over the current state and begins to follow the clock, the stats and the music.</summary>
    public void Start()
    {
        lock (_gate)
        {
            if (_running) return;
            _running = true;
        }

        _settings.Changed += OnSettingsChanged;
        _stats.Updated += OnStats;
        _media.Changed += OnMedia;

        ApplySettings();
        ShowLatestStats();
        PresentMusic(_media.Current);

        // The timer is made idle, stored, and only then started: a timer that is due at once can run its first tick on a
        // pool thread before CreateTimer has even returned here, and that tick must find the timer in _clock to arm it
        // for the next second. (Created due at once and stored afterwards, the clock stood still after that first tick.)
        var clock = _time.CreateTimer(OnClockTick, null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        lock (_gate)
        {
            if (!_running)
            {
                clock.Dispose();                // stopped while Start was still setting up
                return;
            }

            _clock = clock;
            clock.Change(TimeSpan.Zero, Timeout.InfiniteTimeSpan);   // under the lock, so Stop cannot dispose it in between
        }
    }

    public void Stop()
    {
        ITimer? clock;
        lock (_gate)
        {
            if (!_running) return;
            _running = false;
            clock = _clock;
            _clock = null;
        }

        _settings.Changed -= OnSettingsChanged;
        _stats.Updated -= OnStats;
        _media.Changed -= OnMedia;
        clock?.Dispose();
    }

    public void Dispose() => Stop();

    // ---- settings -------------------------------------------------------------------------------

    private void OnSettingsChanged(object? sender, AppSettings s) => _ui.Post(ApplySettings);

    private void ApplySettings()
    {
        var s = _settings.Current;
        bool statsComingBack = s.TopBarShowStats && !ShowStats;
        ShowClock = s.TopBarShowClock;
        ShowStats = s.TopBarShowStats;
        ShowControlCenter = s.ShowControlCenterButton;
        _musicWanted = s.TopBarShowMusic;
        ShowMusic = _musicWanted && _hasMusic;
        UpdateClock();

        // While the stats were off the sampler was stopped (it forgets its newest reading when it stops), so the texts
        // are as old as the moment they were switched off. Do not show them again as if they were current.
        if (statsComingBack) ShowLatestStats();
    }

    // ---- clock ----------------------------------------------------------------------------------

    private void OnClockTick(object? state)
    {
        lock (_gate)
        {
            if (!_running) return;
        }

        _ui.Post(UpdateClock);

        // aim a little after the next full second, so the shown second is never one behind
        var now = _time.GetLocalNow();
        var wait = TimeSpan.FromMilliseconds(1000 - now.Millisecond + 15);
        lock (_gate) _clock?.Change(wait, Timeout.InfiniteTimeSpan);
    }

    private void UpdateClock()
    {
        var s = _settings.Current;
        var now = _time.GetLocalNow();
        var culture = CultureInfo.CurrentCulture;
        var text = ClockFormatter.Format(now, _time.LocalTimeZone, s.ClockFormat, s.ClockShowSeconds, culture);

        ClockText = text.Suffix.Length > 0 ? text.Time + " " + text.Suffix : text.Time;
        DateText = TopBarFormat.ShortDate(now, culture);
    }

    // ---- CPU, memory, network ---------------------------------------------------------------------

    private void OnStats(object? sender, ResourceSnapshot snapshot) => _ui.Post(() => ApplyStats(snapshot));

    private void ApplyStats(ResourceSnapshot s)
    {
        CpuText = TopBarFormat.Cpu(s.CpuPercent);
        RamText = TopBarFormat.Ram(s.MemoryPercent);
        RamTip = TopBarFormat.RamDetail(s.MemoryUsedBytes, s.MemoryTotalBytes);
        NetText = TopBarFormat.Network(s.NetDownBytesPerSecond, s.NetUpBytesPerSecond);
    }

    /// <summary>UI thread. The newest reading, or the dashes when the sampler has none (it has just been started again).</summary>
    private void ShowLatestStats()
    {
        if (_stats.Latest is { } latest)
        {
            ApplyStats(latest);
            return;
        }

        CpuText = TopBarFormat.Cpu((double?)null);
        RamText = TopBarFormat.Ram((double?)null);
        RamTip = "";
        NetText = TopBarFormat.NetworkUnknown;
    }

    // ---- music ----------------------------------------------------------------------------------

    private void OnMedia(object? sender, MediaInfo? info) => PresentMusic(info);

    /// <summary>Any thread: decodes what needs decoding here, then shows the result on the UI thread.</summary>
    private void PresentMusic(MediaInfo? info)
    {
        ImageSource? art, icon;
        lock (_gate)
        {
            if (!ReferenceEquals(info?.Thumbnail, _artBytes))
            {
                _artBytes = info?.Thumbnail;
                _art = MusicImages.Decode(_artBytes);
            }
            if (!ReferenceEquals(info?.SourceIcon, _iconPixels))
            {
                _iconPixels = info?.SourceIcon;
                _icon = MusicImages.FromPixels(_iconPixels);
            }
            art = _art;
            icon = _icon;
        }

        _ui.Post(() => ApplyMusic(info, art, icon));
    }

    private void ApplyMusic(MediaInfo? info, ImageSource? art, ImageSource? icon)
    {
        if (info is { HasContent: true } track)
        {
            _hasMusic = true;
            MusicTitle = TopBarFormat.MusicTitle(track);
            MusicSubtitle = TopBarFormat.MusicSubtitle(track);
            MusicImage = art ?? icon;
            IsMusicPlaying = track.IsPlaying;
        }
        else
        {
            _hasMusic = false;
            MusicTitle = "";
            MusicSubtitle = "";
            MusicImage = null;
            IsMusicPlaying = false;
        }

        HasMusicSubtitle = MusicSubtitle.Length > 0;
        ShowMusic = _musicWanted && _hasMusic;
    }
}
