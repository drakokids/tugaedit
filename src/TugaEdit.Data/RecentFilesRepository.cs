using TugaEdit.Core.Abstractions;
using TugaEdit.Core.Models;

namespace TugaEdit.Data;

public sealed class RecentFilesRepository(SqliteDatabase db, TimeProvider? clock = null) : IRecentFilesRepository
{
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    public async Task TouchAsync(string path, bool isFolder = false, CancellationToken ct = default)
    {
        await using var conn = await db.OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO recent_files(path, last_opened_at, is_folder) VALUES ($path, $now, $folder)
            ON CONFLICT(path) DO UPDATE SET last_opened_at = excluded.last_opened_at, is_folder = excluded.is_folder;
            """;
        cmd.Parameters.AddWithValue("$path", path);
        cmd.Parameters.AddWithValue("$now", _clock.GetUtcNow().ToUnixTimeMilliseconds());
        cmd.Parameters.AddWithValue("$folder", isFolder ? 1 : 0);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<IReadOnlyList<RecentFile>> ListAsync(int limit = 20, CancellationToken ct = default)
    {
        await using var conn = await db.OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT path, last_opened_at, is_folder FROM recent_files ORDER BY last_opened_at DESC, rowid DESC LIMIT $limit;";
        cmd.Parameters.AddWithValue("$limit", limit);

        var result = new List<RecentFile>();
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            result.Add(new RecentFile(
                reader.GetString(0),
                DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(1)),
                reader.GetInt64(2) != 0));
        }
        return result;
    }

    public async Task RemoveAsync(string path, CancellationToken ct = default)
    {
        await using var conn = await db.OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM recent_files WHERE path = $path;";
        cmd.Parameters.AddWithValue("$path", path);
        await cmd.ExecuteNonQueryAsync(ct);
    }
}
