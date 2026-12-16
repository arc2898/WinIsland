using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using WinIsland.Core.Interfaces;
using WinIsland.Core.Models;

namespace WinIsland.Services.Settings;

/// <summary>
/// Settings in %APPDATA%\WinIsland\settings.json. Updates apply and notify immediately; the file is
/// written ~400 ms later, so dragging a slider does not hammer the disk.
/// </summary>
public sealed class JsonSettingsService : ISettingsService
{
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private static readonly TimeSpan SaveDelay = TimeSpan.FromMilliseconds(400);

    public static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "WinIsland", "settings.json");

    private readonly string _path;
    private readonly ILogger<JsonSettingsService> _log;
    private readonly object _lock = new();
    private readonly SemaphoreSlim _fileGate = new(1, 1);
    private CancellationTokenSource? _saveCts;
    private AppSettings _current = new();
    private bool _dirty;

    public JsonSettingsService(ILogger<JsonSettingsService> log) : this(DefaultPath, log) { }

    internal JsonSettingsService(string path, ILogger<JsonSettingsService> log)
    {
        _path = path;
        _log = log;
    }

    public AppSettings Current => Volatile.Read(ref _current);
    public event EventHandler<AppSettings>? Changed;

    public async Task LoadAsync()
    {
        if (!File.Exists(_path))
        {
            await SaveNowAsync().ConfigureAwait(false);   // first run: write the defaults so the file can be edited
            return;
        }

        try
        {
            await using var fs = File.OpenRead(_path);
            var loaded = await JsonSerializer.DeserializeAsync<AppSettings>(fs, Json).ConfigureAwait(false) ?? new();
            lock (_lock) _current = loaded.Normalized();
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            _log.LogWarning(ex, "Settings file is unreadable; using defaults");
        }
    }

    public Task UpdateAsync(Func<AppSettings, AppSettings> mutate)
    {
        AppSettings updated;
        lock (_lock)
        {
            updated = mutate(_current).Normalized();
            _current = updated;
            _dirty = true;
        }

        Changed?.Invoke(this, updated);
        ScheduleSave();
        return Task.CompletedTask;
    }

    public async Task FlushAsync()
    {
        lock (_lock)
        {
            _saveCts?.Cancel();
            _saveCts?.Dispose();
            _saveCts = null;
            if (!_dirty && File.Exists(_path)) return;
        }

        try { await SaveNowAsync().ConfigureAwait(false); }
        catch (Exception ex) { _log.LogError(ex, "Saving settings failed"); }
    }

    private void ScheduleSave()
    {
        CancellationToken token;
        lock (_lock)
        {
            _saveCts?.Cancel();
            _saveCts?.Dispose();
            _saveCts = new CancellationTokenSource();
            token = _saveCts.Token;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(SaveDelay, token).ConfigureAwait(false);
                await SaveNowAsync().ConfigureAwait(false);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { _log.LogError(ex, "Saving settings failed"); }
        });
    }

    private async Task SaveNowAsync()
    {
        await _fileGate.WaitAsync().ConfigureAwait(false);
        try
        {
            AppSettings snapshot;
            lock (_lock)
            {
                snapshot = _current;
                _dirty = false;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            var tmp = _path + ".tmp";
            await File.WriteAllTextAsync(tmp, JsonSerializer.Serialize(snapshot, Json)).ConfigureAwait(false);
            File.Move(tmp, _path, overwrite: true);
        }
        finally { _fileGate.Release(); }
    }
}
