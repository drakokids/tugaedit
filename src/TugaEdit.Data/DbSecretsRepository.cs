using TugaEdit.Core.Abstractions;

namespace TugaEdit.Data;

public sealed class DbSecretsRepository(SqliteDatabase db, TimeProvider? clock = null) : IDbSecretsRepository
{
    private const int HistoryKept = 200;
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    public async Task<string?> GetPasswordAsync(string project, string connection, CancellationToken ct = default)
    {
        await using var conn = await db.OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT password FROM db_passwords WHERE project = $p AND connection = $c;";
        cmd.Parameters.AddWithValue("$p", project);
        cmd.Parameters.AddWithValue("$c", connection);
        return await cmd.ExecuteScalarAsync(ct) as string;
    }

    public async Task SetPasswordAsync(string project, string connection, string password, CancellationToken ct = default)
    {
        await using var conn = await db.OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO db_passwords(project, connection, password) VALUES ($p, $c, $pw)
            ON CONFLICT(project, connection) DO UPDATE SET password = excluded.password;
            """;
        cmd.Parameters.AddWithValue("$p", project);
        cmd.Parameters.AddWithValue("$c", connection);
        cmd.Parameters.AddWithValue("$pw", password);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task RemovePasswordAsync(string project, string connection, CancellationToken ct = default)
    {
        await using var conn = await db.OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM db_passwords WHERE project = $p AND connection = $c;";
        cmd.Parameters.AddWithValue("$p", project);
        cmd.Parameters.AddWithValue("$c", connection);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task AddHistoryAsync(string project, string connection, string sql, CancellationToken ct = default)
    {
        await using var conn = await db.OpenAsync(ct);
        await using var tx = conn.BeginTransaction();
        await using (var cmd = conn.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = """
                DELETE FROM db_query_history WHERE project = $p AND connection = $c AND sql = $sql;
                INSERT INTO db_query_history(project, connection, sql, ran_at) VALUES ($p, $c, $sql, $now);
                DELETE FROM db_query_history WHERE project = $p AND connection = $c AND id NOT IN (
                    SELECT id FROM db_query_history WHERE project = $p AND connection = $c ORDER BY id DESC LIMIT $keep);
                """;
            cmd.Parameters.AddWithValue("$p", project);
            cmd.Parameters.AddWithValue("$c", connection);
            cmd.Parameters.AddWithValue("$sql", sql);
            cmd.Parameters.AddWithValue("$now", _clock.GetUtcNow().ToUnixTimeMilliseconds());
            cmd.Parameters.AddWithValue("$keep", HistoryKept);
            await cmd.ExecuteNonQueryAsync(ct);
        }
        await tx.CommitAsync(ct);
    }

    public async Task<IReadOnlyList<string>> HistoryAsync(string project, string connection, int limit = 100, CancellationToken ct = default)
    {
        await using var conn = await db.OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT sql FROM db_query_history WHERE project = $p AND connection = $c ORDER BY id DESC LIMIT $limit;";
        cmd.Parameters.AddWithValue("$p", project);
        cmd.Parameters.AddWithValue("$c", connection);
        cmd.Parameters.AddWithValue("$limit", limit);
        var result = new List<string>();
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct)) result.Add(reader.GetString(0));
        return result;
    }
}
