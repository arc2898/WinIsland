using System.IO;
using Microsoft.Extensions.Logging.Abstractions;
using WinIsland.Core.Models;
using WinIsland.Services.Settings;

namespace WinIsland.Tests;

public class JsonSettingsServiceTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "winisland-tests-" + Guid.NewGuid().ToString("N"));
    private string FilePath => Path.Combine(_dir, "settings.json");

    private JsonSettingsService Create() => new(FilePath, NullLogger<JsonSettingsService>.Instance);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    [Fact]
    public async Task First_run_writes_a_readable_file_with_the_defaults()
    {
        var service = Create();
        await service.LoadAsync();

        Assert.True(File.Exists(FilePath));
        var text = await File.ReadAllTextAsync(FilePath);
        Assert.Contains("\"Position\": \"TopCenter\"", text);       // enums are written as words
        Assert.Contains("\"ClockFormat\": \"System\"", text);
        Assert.Equal(new AppSettings().RotationSeconds, service.Current.RotationSeconds);
    }

    [Fact]
    public async Task Updates_apply_at_once_and_notify_and_flush_writes_them()
    {
        var service = Create();
        await service.LoadAsync();

        AppSettings? seen = null;
        service.Changed += (_, s) => seen = s;
        await service.UpdateAsync(s => s with { Opacity = 0.5, Position = IslandPosition.TopRight });

        Assert.Equal(0.5, service.Current.Opacity, 6);
        Assert.Equal(IslandPosition.TopRight, seen!.Position);

        await service.FlushAsync();
        var reloaded = Create();
        await reloaded.LoadAsync();
        Assert.Equal(0.5, reloaded.Current.Opacity, 6);
        Assert.Equal(IslandPosition.TopRight, reloaded.Current.Position);
    }

    [Fact]
    public async Task Writes_happen_by_themselves_a_moment_after_an_update()
    {
        var service = Create();
        await service.LoadAsync();
        await service.UpdateAsync(s => s with { Scale = 1.5 });

        var deadline = Environment.TickCount64 + 5000;
        while (Environment.TickCount64 < deadline && !(await File.ReadAllTextAsync(FilePath)).Contains("1.5"))
            await Task.Delay(50);
        Assert.Contains("\"Scale\": 1.5", await File.ReadAllTextAsync(FilePath));
    }

    [Fact]
    public async Task Hand_edited_values_are_clamped_on_load()
    {
        Directory.CreateDirectory(_dir);
        await File.WriteAllTextAsync(FilePath, "{ \"Opacity\": 9, \"RotationSeconds\": 0, \"Position\": \"TopLeft\" }");

        var service = Create();
        await service.LoadAsync();
        Assert.Equal(1.0, service.Current.Opacity, 6);
        Assert.Equal(1, service.Current.RotationSeconds);
        Assert.Equal(IslandPosition.TopLeft, service.Current.Position);
    }

    [Fact]
    public async Task A_corrupt_file_falls_back_to_the_defaults_instead_of_crashing()
    {
        Directory.CreateDirectory(_dir);
        await File.WriteAllTextAsync(FilePath, "{ this is not json");

        var service = Create();
        await service.LoadAsync();
        Assert.Equal(new AppSettings().RotationSeconds, service.Current.RotationSeconds);
    }

    [Fact]
    public async Task Missing_properties_keep_their_defaults()
    {
        Directory.CreateDirectory(_dir);
        await File.WriteAllTextAsync(FilePath, "{ \"Theme\": \"Dark\" }");

        var service = Create();
        await service.LoadAsync();
        Assert.Equal(AppTheme.Dark, service.Current.Theme);
        Assert.Equal(new[] { "clock", "resources", "music", "todo" }, service.Current.EnabledModuleIds);
    }
}
