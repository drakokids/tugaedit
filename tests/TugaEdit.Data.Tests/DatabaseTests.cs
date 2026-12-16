using Microsoft.Data.Sqlite;
using TugaEdit.Data.Migrations;

namespace TugaEdit.Data.Tests;

public sealed class DatabaseTests : IAsyncLifetime
{
    private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"tugaedit-test-{Guid.NewGuid():N}.db");
    private SqliteDatabase _db = default!;

    public async Task InitializeAsync()
    {
        _db = new SqliteDatabase(_dbPath);
        await _db.InitializeAsync();
    }

    public Task DisposeAsync()
    {
        SqliteConnection.ClearAllPools();
        foreach (var f in new[] { _dbPath, _dbPath + "-wal", _dbPath + "-shm" })
            if (File.Exists(f)) File.Delete(f);
        return Task.CompletedTask;
    }

    [Fact]
    public async Task Migrations_reach_latest_version_and_are_idempotent()
    {
        await _db.InitializeAsync(); // second run must be a no-op
        await using var conn = await _db.OpenAsync();
        Assert.Equal(Migrator.LatestVersion, await Migrator.GetVersionAsync(conn));
    }

    [Fact]
    public async Task Db_passwords_and_query_history_are_kept_per_project_and_connection()
    {
        var repo = new DbSecretsRepository(_db);
        Assert.Null(await repo.GetPasswordAsync("/p", "dev"));
        await repo.SetPasswordAsync("/p", "dev", "s3cret");
        await repo.SetPasswordAsync("/p", "dev", "new");
        await repo.SetPasswordAsync("/other", "dev", "x");
        Assert.Equal("new", await repo.GetPasswordAsync("/p", "dev"));
        await repo.RemovePasswordAsync("/p", "dev");
        Assert.Null(await repo.GetPasswordAsync("/p", "dev"));
        Assert.Equal("x", await repo.GetPasswordAsync("/other", "dev"));

        await repo.AddHistoryAsync("/p", "dev", "SELECT 1");
        await repo.AddHistoryAsync("/p", "dev", "SELECT 2");
        await repo.AddHistoryAsync("/p", "dev", "SELECT 1"); // again: moves to the top, no duplicate
        await repo.AddHistoryAsync("/p", "prod", "SELECT 3");
        Assert.Equal(["SELECT 1", "SELECT 2"], await repo.HistoryAsync("/p", "dev"));
        for (var i = 0; i < 210; i++) await repo.AddHistoryAsync("/p", "dev", $"SELECT {i + 10}");
        Assert.Equal(200, (await repo.HistoryAsync("/p", "dev", 1000)).Count);
    }

    [Fact]
    public async Task Settings_roundtrip_and_overwrite()
    {
        var repo = new SettingsRepository(_db);
        Assert.Null(await repo.GetAsync("theme"));

        await repo.SetAsync("theme", "dark");
        await repo.SetAsync("theme", "light");

        Assert.Equal("light", await repo.GetAsync("theme"));
    }

    [Fact]
    public async Task Recent_files_are_ordered_by_last_opened()
    {
        var clock = new ManualClock();
        var repo = new RecentFilesRepository(_db, clock);

        await repo.TouchAsync("/a.txt");
        clock.Advance();
        await repo.TouchAsync("/b.txt");
        clock.Advance();
        await repo.TouchAsync("/a.txt");

        var list = await repo.ListAsync();
        Assert.Equal(new[] { "/a.txt", "/b.txt" }, list.Select(r => r.Path));
    }

    [Fact]
    public async Task Recent_list_mixes_files_and_folders()
    {
        var clock = new ManualClock();
        var repo = new RecentFilesRepository(_db, clock);

        await repo.TouchAsync("/projects/web", isFolder: true);
        clock.Advance();
        await repo.TouchAsync("/projects/web/index.html");

        var list = await repo.ListAsync();
        Assert.Equal(new[] { ("/projects/web/index.html", false), ("/projects/web", true) },
            list.Select(r => (r.Path, r.IsFolder)));
        Assert.Equal("web", list[1].Name);
    }

    [Fact]
    public async Task History_skips_unchanged_content_and_returns_snapshots()
    {
        var clock = new ManualClock();
        var repo = new FileHistoryRepository(_db, clock);

        var first = await repo.AddSnapshotAsync("/f.cs", "v1");
        clock.Advance();
        var duplicate = await repo.AddSnapshotAsync("/f.cs", "v1");
        clock.Advance();
        var second = await repo.AddSnapshotAsync("/f.cs", "v2 ção");

        Assert.NotNull(first);
        Assert.Null(duplicate);
        Assert.NotNull(second);

        var list = await repo.ListAsync("/f.cs");
        Assert.Equal(new[] { second.Id, first.Id }, list.Select(s => s.Id));
        Assert.Equal("v2 ção", await repo.GetContentAsync(second.Id));
    }

    private sealed class ManualClock : TimeProvider
    {
        private DateTimeOffset _now = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        public void Advance() => _now = _now.AddSeconds(1);
        public override DateTimeOffset GetUtcNow() => _now;
    }
}
