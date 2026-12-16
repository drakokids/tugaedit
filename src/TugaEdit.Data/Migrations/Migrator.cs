using Microsoft.Data.Sqlite;

namespace TugaEdit.Data.Migrations;

/// <summary>
/// Minimal forward-only migrator. The schema version lives in PRAGMA user_version.
/// To change the schema, append a new entry to <see cref="Steps"/>; never edit an existing one.
/// </summary>
internal static class Migrator
{
    internal static readonly string[] Steps =
    [
        // v1: initial schema
        """
        CREATE TABLE settings (
            key   TEXT PRIMARY KEY,
            value TEXT NOT NULL
        );

        CREATE TABLE recent_files (
            path           TEXT PRIMARY KEY,
            last_opened_at INTEGER NOT NULL   -- unix ms
        );

        CREATE TABLE file_snapshots (
            id           INTEGER PRIMARY KEY AUTOINCREMENT,
            path         TEXT    NOT NULL,
            content_hash TEXT    NOT NULL,
            content      BLOB    NOT NULL,
            size_bytes   INTEGER NOT NULL,
            created_at   INTEGER NOT NULL     -- unix ms
        );
        CREATE INDEX ix_file_snapshots_path_created ON file_snapshots(path, created_at DESC);
        """,

        // v2: recent folders live in the same list as recent files
        """
        ALTER TABLE recent_files ADD COLUMN is_folder INTEGER NOT NULL DEFAULT 0;
        """,

        // v3: the Database page — passwords (never in project.json) and query history, per project + connection
        """
        CREATE TABLE db_passwords (
            project    TEXT NOT NULL,
            connection TEXT NOT NULL,
            password   TEXT NOT NULL,
            PRIMARY KEY (project, connection)
        );

        CREATE TABLE db_query_history (
            id         INTEGER PRIMARY KEY AUTOINCREMENT,
            project    TEXT    NOT NULL,
            connection TEXT    NOT NULL,
            sql        TEXT    NOT NULL,
            ran_at     INTEGER NOT NULL   -- unix ms
        );
        CREATE INDEX ix_db_query_history ON db_query_history(project, connection, id DESC);
        """,

        // v4: the API page — secrets and each request's own values, per project + environment
        """
        CREATE TABLE api_secrets (
            project     TEXT NOT NULL,
            environment TEXT NOT NULL,
            name        TEXT NOT NULL,   -- login | hmac | var:<name>
            value       TEXT NOT NULL,
            PRIMARY KEY (project, environment, name)
        );

        CREATE TABLE api_values (
            project     TEXT NOT NULL,
            environment TEXT NOT NULL,
            key         TEXT NOT NULL,   -- collection|METHOD url
            json        TEXT NOT NULL,
            PRIMARY KEY (project, environment, key)
        );
        """,
    ];

    public static int LatestVersion => Steps.Length;

    public static async Task MigrateAsync(SqliteConnection conn, CancellationToken ct = default)
    {
        var current = await GetVersionAsync(conn, ct);

        for (var v = current; v < Steps.Length; v++)
        {
            await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync(ct);

            await using (var cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = Steps[v];
                await cmd.ExecuteNonQueryAsync(ct);
            }

            await using (var setVersion = conn.CreateCommand())
            {
                setVersion.Transaction = tx;
                // PRAGMA does not accept parameters; v is an int we control.
                setVersion.CommandText = $"PRAGMA user_version = {v + 1};";
                await setVersion.ExecuteNonQueryAsync(ct);
            }

            await tx.CommitAsync(ct);
        }
    }

    public static async Task<int> GetVersionAsync(SqliteConnection conn, CancellationToken ct = default)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "PRAGMA user_version;";
        return Convert.ToInt32(await cmd.ExecuteScalarAsync(ct));
    }
}
