using System.IO;
using WinIsland.Data.Todo;

namespace WinIsland.Tests;

// Needs the SQLite native library from Microsoft.Data.Sqlite, so these run on a Windows machine / in CI.
public class TodoRepositoryTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "winisland-todo-" + Guid.NewGuid().ToString("N"));
    private TodoRepository Create() => new(Path.Combine(_dir, "todo.db"));

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    [Fact]
    public async Task Starts_empty_and_adds_tasks_newest_first()
    {
        var repo = Create();
        Assert.Empty(await repo.GetAllAsync());

        var first = await repo.AddAsync("  buy milk ");
        var second = await repo.AddAsync("write tests");
        Assert.Equal("buy milk", first.Title);
        Assert.True(second.Id > first.Id);

        var all = await repo.GetAllAsync();
        Assert.Equal(new[] { "write tests", "buy milk" }, all.Select(t => t.Title));
    }

    [Fact]
    public async Task Completed_tasks_sink_to_the_bottom_and_can_be_reopened()
    {
        var repo = Create();
        var a = await repo.AddAsync("a");
        await repo.AddAsync("b");

        await repo.SetDoneAsync(a.Id, true);
        var all = await repo.GetAllAsync();
        Assert.Equal(new[] { "b", "a" }, all.Select(t => t.Title));
        Assert.True(all[1].Done);

        await repo.SetDoneAsync(a.Id, false);
        Assert.DoesNotContain(await repo.GetAllAsync(), t => t.Done);
    }

    [Fact]
    public async Task Delete_and_clear_completed()
    {
        var repo = Create();
        var a = await repo.AddAsync("a");
        var b = await repo.AddAsync("b");
        var c = await repo.AddAsync("c");

        await repo.DeleteAsync(b.Id);
        await repo.SetDoneAsync(a.Id, true);
        Assert.Equal(1, await repo.ClearCompletedAsync());
        Assert.Equal(new[] { "c" }, (await repo.GetAllAsync()).Select(t => t.Title));
        Assert.Equal(c.Id, (await repo.GetAllAsync())[0].Id);
    }

    [Fact]
    public async Task Rejects_empty_titles_and_survives_hostile_text()
    {
        var repo = Create();
        await Assert.ThrowsAsync<ArgumentException>(() => repo.AddAsync("   "));

        var nasty = "Robert'); DROP TABLE todos;--";
        var item = await repo.AddAsync(nasty);
        Assert.Equal(nasty, item.Title);
        Assert.Single(await repo.GetAllAsync());          // the table is still there
    }

    [Fact]
    public async Task Data_survives_a_new_repository_instance()
    {
        await Create().AddAsync("persisted");
        Assert.Equal("persisted", (await Create().GetAllAsync()).Single().Title);
    }
}
