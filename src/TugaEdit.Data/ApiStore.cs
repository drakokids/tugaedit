using TugaEdit.Core.Abstractions;

namespace TugaEdit.Data;

public sealed class ApiStore(SqliteDatabase db) : IApiStore
{
    public async Task<string?> GetSecretAsync(string project, string environment, string name, CancellationToken ct = default)
    {
        await using var conn = await db.OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT value FROM api_secrets WHERE project = $p AND environment = $e AND name = $n;";
        cmd.Parameters.AddWithValue("$p", project);
        cmd.Parameters.AddWithValue("$e", environment);
        cmd.Parameters.AddWithValue("$n", name);
        return await cmd.ExecuteScalarAsync(ct) as string;
    }

    public async Task SetSecretAsync(string project, string environment, string name, string value, CancellationToken ct = default)
    {
        await using var conn = await db.OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = value.Length == 0
            ? "DELETE FROM api_secrets WHERE project = $p AND environment = $e AND name = $n;"
            : """
              INSERT INTO api_secrets(project, environment, name, value) VALUES ($p, $e, $n, $v)
              ON CONFLICT(project, environment, name) DO UPDATE SET value = excluded.value;
              """;
        cmd.Parameters.AddWithValue("$p", project);
        cmd.Parameters.AddWithValue("$e", environment);
        cmd.Parameters.AddWithValue("$n", name);
        cmd.Parameters.AddWithValue("$v", value);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<string?> GetValuesAsync(string project, string environment, string key, CancellationToken ct = default)
    {
        await using var conn = await db.OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT json FROM api_values WHERE project = $p AND environment = $e AND key = $k;";
        cmd.Parameters.AddWithValue("$p", project);
        cmd.Parameters.AddWithValue("$e", environment);
        cmd.Parameters.AddWithValue("$k", key);
        return await cmd.ExecuteScalarAsync(ct) as string;
    }

    public async Task SetValuesAsync(string project, string environment, string key, string? json, CancellationToken ct = default)
    {
        await using var conn = await db.OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = json is null
            ? "DELETE FROM api_values WHERE project = $p AND environment = $e AND key = $k;"
            : """
              INSERT INTO api_values(project, environment, key, json) VALUES ($p, $e, $k, $j)
              ON CONFLICT(project, environment, key) DO UPDATE SET json = excluded.json;
              """;
        cmd.Parameters.AddWithValue("$p", project);
        cmd.Parameters.AddWithValue("$e", environment);
        cmd.Parameters.AddWithValue("$k", key);
        cmd.Parameters.AddWithValue("$j", (object?)json ?? DBNull.Value);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task RenameValuesAsync(string project, string oldKey, string newKey, CancellationToken ct = default)
    {
        if (oldKey == newKey) return;
        await using var conn = await db.OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            DELETE FROM api_values WHERE project = $p AND key = $new
                AND environment IN (SELECT environment FROM api_values WHERE project = $p AND key = $old);
            UPDATE api_values SET key = $new WHERE project = $p AND key = $old;
            """;
        cmd.Parameters.AddWithValue("$p", project);
        cmd.Parameters.AddWithValue("$old", oldKey);
        cmd.Parameters.AddWithValue("$new", newKey);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task RenameEnvironmentAsync(string project, string oldName, string? newName, CancellationToken ct = default)
    {
        if (oldName == newName) return;
        await using var conn = await db.OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = newName is null
            ? """
              DELETE FROM api_secrets WHERE project = $p AND environment = $old;
              DELETE FROM api_values WHERE project = $p AND environment = $old;
              """
            : """
              DELETE FROM api_secrets WHERE project = $p AND environment = $new;
              DELETE FROM api_values WHERE project = $p AND environment = $new;
              UPDATE api_secrets SET environment = $new WHERE project = $p AND environment = $old;
              UPDATE api_values SET environment = $new WHERE project = $p AND environment = $old;
              """;
        cmd.Parameters.AddWithValue("$p", project);
        cmd.Parameters.AddWithValue("$old", oldName);
        cmd.Parameters.AddWithValue("$new", (object?)newName ?? DBNull.Value);
        await cmd.ExecuteNonQueryAsync(ct);
    }
}
