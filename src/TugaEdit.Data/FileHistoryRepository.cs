using System.Security.Cryptography;
using System.Text;
using TugaEdit.Core.Abstractions;
using TugaEdit.Core.Models;

namespace TugaEdit.Data;

public sealed class FileHistoryRepository(SqliteDatabase db, TimeProvider? clock = null) : IFileHistoryRepository
{
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    public async Task<FileSnapshot?> AddSnapshotAsync(string path, string content, CancellationToken ct = default)
    {
        var bytes = Encoding.UTF8.GetBytes(content);
        var hash = Convert.ToHexString(SHA256.HashData(bytes));

        await using var conn = await db.OpenAsync(ct);

        await using (var latest = conn.CreateCommand())
        {
            latest.CommandText = """
                SELECT content_hash FROM file_snapshots
                WHERE path = $path ORDER BY created_at DESC, id DESC LIMIT 1;
                """;
            latest.Parameters.AddWithValue("$path", path);
            if (await latest.ExecuteScalarAsync(ct) as string == hash)
                return null; // unchanged since last snapshot
        }

        var now = _clock.GetUtcNow();
        await using var insert = conn.CreateCommand();
        insert.CommandText = """
            INSERT INTO file_snapshots(path, content_hash, content, size_bytes, created_at)
            VALUES ($path, $hash, $content, $size, $now)
            RETURNING id;
            """;
        insert.Parameters.AddWithValue("$path", path);
        insert.Parameters.AddWithValue("$hash", hash);
        insert.Parameters.AddWithValue("$content", bytes);
        insert.Parameters.AddWithValue("$size", bytes.LongLength);
        insert.Parameters.AddWithValue("$now", now.ToUnixTimeMilliseconds());
        var id = Convert.ToInt64(await insert.ExecuteScalarAsync(ct));

        return new FileSnapshot(id, path, hash, now, bytes.LongLength);
    }

    public async Task<IReadOnlyList<FileSnapshot>> ListAsync(string path, int limit = 50, CancellationToken ct = default)
    {
        await using var conn = await db.OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT id, path, content_hash, created_at, size_bytes FROM file_snapshots
            WHERE path = $path ORDER BY created_at DESC, id DESC LIMIT $limit;
            """;
        cmd.Parameters.AddWithValue("$path", path);
        cmd.Parameters.AddWithValue("$limit", limit);

        var result = new List<FileSnapshot>();
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            result.Add(new FileSnapshot(
                reader.GetInt64(0),
                reader.GetString(1),
                reader.GetString(2),
                DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(3)),
                reader.GetInt64(4)));
        }
        return result;
    }

    public async Task<string?> GetContentAsync(long snapshotId, CancellationToken ct = default)
    {
        await using var conn = await db.OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT content FROM file_snapshots WHERE id = $id;";
        cmd.Parameters.AddWithValue("$id", snapshotId);
        return await cmd.ExecuteScalarAsync(ct) is byte[] bytes ? Encoding.UTF8.GetString(bytes) : null;
    }
}
