using System.Data.Common;

namespace TugaEdit.Core.Database;

public enum DbObjectKind
{
    /// <summary>MySQL database, PostgreSQL / SQL Server schema (SQLite has none).</summary>
    Schema,
    Table,
    View,
    Column,
    Index,
}

/// <summary>Something in the schema tree. <see cref="Schema"/> and <see cref="Table"/> say where it lives.</summary>
public sealed record DbObject(DbObjectKind Kind, string Name, string? Schema = null, string? Table = null, string? Detail = null);

/// <summary>Reads the schema tree, engine by engine (information_schema where it exists).</summary>
public static class DbSchemaReader
{
    private static readonly HashSet<string> SystemSchemas = new(StringComparer.OrdinalIgnoreCase)
    {
        "information_schema", "mysql", "performance_schema", "sys",           // MySQL / MariaDB / SQL Server
        "pg_catalog", "pg_toast", "crdb_internal", "pg_extension",            // PostgreSQL / CockroachDB
        "guest", "INFORMATION_SCHEMA", "db_owner", "db_accessadmin", "db_securityadmin", "db_ddladmin",
        "db_backupoperator", "db_datareader", "db_datawriter", "db_denydatareader", "db_denydatawriter",
    };

    /// <summary>Top level: schemas (or, for SQLite, the tables and views directly).</summary>
    public static async Task<IReadOnlyList<DbObject>> TopLevelAsync(DbConnection connection, DbEngine engine, CancellationToken cancel = default)
    {
        if (engine == DbEngine.Sqlite) return await TablesAsync(connection, engine, null, cancel);

        var sql = engine switch
        {
            DbEngine.MySql => "SELECT SCHEMA_NAME FROM information_schema.SCHEMATA ORDER BY SCHEMA_NAME",
            DbEngine.PostgreSql => "SELECT schema_name FROM information_schema.schemata ORDER BY schema_name",
            _ => "SELECT name FROM sys.schemas WHERE schema_id IN (SELECT schema_id FROM sys.objects WHERE type IN ('U','V')) ORDER BY name",
        };
        var names = await ReadAsync(connection, sql, [], r => r.GetString(0), cancel);
        return names.Where(n => !SystemSchemas.Contains(n) && !n.StartsWith("pg_temp") && !n.StartsWith("pg_toast"))
            .Select(n => new DbObject(DbObjectKind.Schema, n))
            .ToList();
    }

    public static async Task<IReadOnlyList<DbObject>> TablesAsync(DbConnection connection, DbEngine engine, string? schema, CancellationToken cancel = default)
    {
        if (engine == DbEngine.Sqlite)
        {
            return await ReadAsync(connection,
                "SELECT name, type FROM sqlite_master WHERE type IN ('table','view') AND name NOT LIKE 'sqlite_%' ORDER BY type, name", [],
                r => new DbObject(r.GetString(1) == "view" ? DbObjectKind.View : DbObjectKind.Table, r.GetString(0)), cancel);
        }
        return await ReadAsync(connection,
            "SELECT TABLE_NAME, TABLE_TYPE FROM INFORMATION_SCHEMA.TABLES WHERE TABLE_SCHEMA = @schema ORDER BY TABLE_TYPE, TABLE_NAME",
            [("@schema", schema!)],
            r => new DbObject(r.GetString(1).Contains("VIEW", StringComparison.OrdinalIgnoreCase) ? DbObjectKind.View : DbObjectKind.Table,
                r.GetString(0), schema), cancel);
    }

    public static async Task<IReadOnlyList<DbObject>> ColumnsAsync(DbConnection connection, DbEngine engine, string? schema, string table,
        CancellationToken cancel = default)
    {
        if (engine == DbEngine.Sqlite)
        {
            // cid, name, type, notnull, dflt_value, pk
            return await ReadAsync(connection, $"PRAGMA table_info({DbConnectionInfo.Quote(engine, table)})", [],
                r => new DbObject(DbObjectKind.Column, r.GetString(1), null, table,
                    Describe(r.IsDBNull(2) ? "" : r.GetString(2), r.GetInt64(3) == 0, r.GetInt64(5) > 0)), cancel);
        }
        return await ReadAsync(connection,
            "SELECT COLUMN_NAME, DATA_TYPE, IS_NULLABLE FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_SCHEMA = @schema AND TABLE_NAME = @table ORDER BY ORDINAL_POSITION",
            [("@schema", schema!), ("@table", table)],
            r => new DbObject(DbObjectKind.Column, r.GetString(0), schema, table,
                Describe(r.GetString(1), r.GetString(2).StartsWith("Y", StringComparison.OrdinalIgnoreCase), false)), cancel);
    }

    public static async Task<IReadOnlyList<DbObject>> IndexesAsync(DbConnection connection, DbEngine engine, string? schema, string table,
        CancellationToken cancel = default)
    {
        switch (engine)
        {
            case DbEngine.Sqlite:
            {
                // seq, name, unique, origin, partial
                var list = await ReadAsync(connection, $"PRAGMA index_list({DbConnectionInfo.Quote(engine, table)})", [],
                    r => (Name: r.GetString(1), Unique: r.GetInt64(2) == 1), cancel);
                var result = new List<DbObject>();
                foreach (var (name, unique) in list)
                {
                    var columns = await ReadAsync(connection, $"PRAGMA index_info({DbConnectionInfo.Quote(engine, name)})", [],
                        r => r.IsDBNull(2) ? "(expr)" : r.GetString(2), cancel);
                    result.Add(new DbObject(DbObjectKind.Index, name, null, table, IndexDetail(columns, unique)));
                }
                return result;
            }
            case DbEngine.MySql:
                return await ReadAsync(connection,
                    "SELECT INDEX_NAME, GROUP_CONCAT(COLUMN_NAME ORDER BY SEQ_IN_INDEX SEPARATOR ', '), MIN(NON_UNIQUE) " +
                    "FROM information_schema.STATISTICS WHERE TABLE_SCHEMA = @schema AND TABLE_NAME = @table GROUP BY INDEX_NAME ORDER BY INDEX_NAME",
                    [("@schema", schema!), ("@table", table)],
                    r => new DbObject(DbObjectKind.Index, r.GetString(0), schema, table,
                        IndexDetail([r.GetString(1)], Convert.ToInt64(r.GetValue(2)) == 0)), cancel);
            case DbEngine.PostgreSql:
                return await ReadAsync(connection,
                    "SELECT indexname, indexdef FROM pg_indexes WHERE schemaname = @schema AND tablename = @table ORDER BY indexname",
                    [("@schema", schema!), ("@table", table)],
                    r => new DbObject(DbObjectKind.Index, r.GetString(0), schema, table, PgIndexDetail(r.GetString(1))), cancel);
            default:
                return await ReadAsync(connection,
                    "SELECT i.name, i.is_unique, STRING_AGG(c.name, ', ') WITHIN GROUP (ORDER BY ic.key_ordinal) " +
                    "FROM sys.indexes i JOIN sys.index_columns ic ON ic.object_id = i.object_id AND ic.index_id = i.index_id " +
                    "JOIN sys.columns c ON c.object_id = ic.object_id AND c.column_id = ic.column_id " +
                    "WHERE i.object_id = OBJECT_ID(@full) AND i.name IS NOT NULL GROUP BY i.name, i.is_unique ORDER BY i.name",
                    [("@full", $"{DbConnectionInfo.Quote(engine, schema!)}.{DbConnectionInfo.Quote(engine, table)}")],
                    r => new DbObject(DbObjectKind.Index, r.GetString(0), schema, table, IndexDetail([r.GetString(2)], r.GetBoolean(1))), cancel);
        }
    }

    private static string Describe(string type, bool nullable, bool primaryKey) =>
        (type.Length > 0 ? type.ToLowerInvariant() : "any") + (primaryKey ? " · PK" : "") + (nullable ? " · null" : "");

    private static string IndexDetail(IEnumerable<string> columns, bool unique) =>
        (unique ? "unique · " : "") + string.Join(", ", columns);

    /// <summary>"CREATE UNIQUE INDEX x ON t USING btree (a, b)" → "unique · a, b".</summary>
    private static string PgIndexDetail(string definition)
    {
        var open = definition.LastIndexOf('(');
        var close = definition.LastIndexOf(')');
        var columns = open >= 0 && close > open ? definition[(open + 1)..close] : definition;
        return (definition.Contains("UNIQUE", StringComparison.OrdinalIgnoreCase) ? "unique · " : "") + columns;
    }

    private static async Task<List<T>> ReadAsync<T>(DbConnection connection, string sql, (string Name, string Value)[] parameters,
        Func<DbDataReader, T> map, CancellationToken cancel)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            var p = command.CreateParameter();
            p.ParameterName = name;
            p.Value = value;
            command.Parameters.Add(p);
        }
        var result = new List<T>();
        await using var reader = await command.ExecuteReaderAsync(cancel);
        while (await reader.ReadAsync(cancel)) result.Add(map(reader));
        return result;
    }
}
