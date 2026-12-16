using System.Text.Json;
using Microsoft.Data.Sqlite;
using TugaEdit.Core.Database;
using TugaEdit.Core.Projects;

namespace TugaEdit.App.Tests;

/// <summary>Phase 5, without UI: schema, queries, safety checks, export, project.json.</summary>
public sealed class DatabaseCoreTests : IDisposable
{
    private readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory("tugaedit-db");

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        _dir.Delete(recursive: true);
    }

    /// <summary>A small shop database: two tables, a view, an index.</summary>
    internal static string CreateShop(string folder, string name = "shop.db")
    {
        var path = Path.Combine(folder, name);
        using var connection = new SqliteConnection($"Data Source={path}");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            CREATE TABLE customers (id INTEGER PRIMARY KEY, name TEXT NOT NULL, email TEXT);
            CREATE UNIQUE INDEX ix_customers_email ON customers(email);
            CREATE TABLE orders (id INTEGER PRIMARY KEY, customer_id INTEGER NOT NULL, total REAL, paid INTEGER);
            CREATE VIEW big_orders AS SELECT * FROM orders WHERE total > 100;
            INSERT INTO customers(name, email) VALUES ('Ana', 'ana@example.com'), ('Rui, "o Grande"', NULL), ('Zé', 'ze@example.com');
            INSERT INTO orders(customer_id, total, paid) VALUES (1, 50.5, 1), (1, 250, 0), (2, 120, 1);
            """;
        command.ExecuteNonQuery();
        return path;
    }

    private DbConnectionInfo Shop => new() { Name = "shop", Engine = DbEngine.Sqlite, File = "shop.db" };

    [Fact]
    public async Task Sqlite_schema_lists_tables_views_columns_and_indexes()
    {
        CreateShop(_dir.FullName);
        await using var connection = Shop.CreateConnection(_dir.FullName, null);
        await connection.OpenAsync();

        var top = await DbSchemaReader.TopLevelAsync(connection, DbEngine.Sqlite);
        Assert.Equal(["customers", "orders", "big_orders"], top.Select(o => o.Name));
        Assert.Equal(DbObjectKind.View, top[2].Kind);

        var columns = await DbSchemaReader.ColumnsAsync(connection, DbEngine.Sqlite, null, "customers");
        Assert.Equal(["id", "name", "email"], columns.Select(c => c.Name));
        Assert.Equal("integer · PK · null", columns[0].Detail); // SQLite allows NULL in an INTEGER PRIMARY KEY declaration
        Assert.Equal("text", columns[1].Detail);

        var indexes = await DbSchemaReader.IndexesAsync(connection, DbEngine.Sqlite, null, "customers");
        Assert.Equal("ix_customers_email", Assert.Single(indexes).Name);
        Assert.Equal("unique · email", indexes[0].Detail);
    }

    [Fact]
    public async Task Queries_return_every_result_with_a_row_limit_and_affected_counts()
    {
        CreateShop(_dir.FullName);
        await using var connection = Shop.CreateConnection(_dir.FullName, null);
        await connection.OpenAsync();

        var result = await DbQueryRunner.ExecuteAsync(connection, DbEngine.Sqlite,
            "SELECT name FROM customers ORDER BY id; SELECT COUNT(*) AS n FROM orders;", maxRows: 2);
        var sets = result.Sets.Where(s => s.HasRows).ToList();
        Assert.Equal(2, sets.Count);
        Assert.Equal(["Ana", "Rui, \"o Grande\""], sets[0].Rows.Select(r => (string)r[0]!));
        Assert.True(sets[0].Truncated);
        Assert.Equal(3L, sets[1].Rows[0][0]);

        var update = await DbQueryRunner.ExecuteAsync(connection, "UPDATE orders SET paid = 1 WHERE paid = 0", 100);
        Assert.Equal(1, update.TotalAffected);

        await Assert.ThrowsAsync<SqliteException>(() => DbQueryRunner.ExecuteAsync(connection, "SELECT * FROM nope", 100));
    }

    [Fact]
    public async Task Results_export_as_csv_and_json()
    {
        CreateShop(_dir.FullName);
        await using var connection = Shop.CreateConnection(_dir.FullName, null);
        await connection.OpenAsync();
        var set = (await DbQueryRunner.ExecuteAsync(connection, "SELECT id, name, email FROM customers ORDER BY id", 100)).Sets[0];

        Assert.Equal("id,name,email\r\n1,Ana,ana@example.com\r\n2,\"Rui, \"\"o Grande\"\"\",\r\n3,Zé,ze@example.com\r\n", set.ToCsv());

        using var json = JsonDocument.Parse(set.ToJson());
        var second = json.RootElement[1];
        Assert.Equal(2, second.GetProperty("id").GetInt32());
        Assert.Equal("Rui, \"o Grande\"", second.GetProperty("name").GetString());
        Assert.Equal(JsonValueKind.Null, second.GetProperty("email").ValueKind);
        Assert.Contains("\"Zé\"", set.ToJson()); // not escaped as é

        Assert.Equal("NULL", DbResultSet.Display(null));
        Assert.Equal("0x0A0B", DbResultSet.Display(new byte[] { 10, 11 }));
        Assert.Equal("2026-01-02", DbResultSet.Display(new DateTime(2026, 1, 2)));
        Assert.Equal("1.5", DbResultSet.Display(1.5m));
    }

    [Fact]
    public void Risky_statements_are_found_but_not_inside_strings_or_comments()
    {
        Assert.Equal([SqlRisk.DeleteWithoutWhere], SqlSafety.Check("delete from orders").Select(r => r.Risk));
        Assert.Equal([SqlRisk.UpdateWithoutWhere], SqlSafety.Check("UPDATE t SET note = 'WHERE x'").Select(r => r.Risk));
        Assert.Equal([SqlRisk.UpdateWithoutWhere], SqlSafety.Check("UPDATE t SET a = 1 -- WHERE id = 3").Select(r => r.Risk));
        Assert.Equal([SqlRisk.Drop, SqlRisk.Truncate], SqlSafety.Check("DROP TABLE a; select 1; TRUNCATE b;").Select(r => r.Risk));
        Assert.Empty(SqlSafety.Check("DELETE FROM orders WHERE id = 3"));
        Assert.Empty(SqlSafety.Check("SELECT 'DELETE FROM x; DROP TABLE y' AS s"));
        Assert.Empty(SqlSafety.Check("UPDATE t SET a = 1\nWHERE id IN (SELECT id FROM u)"));
        Assert.Empty(SqlSafety.Check("/* DROP TABLE x; */ SELECT 1"));
        Assert.Empty(SqlSafety.Check("INSERT INTO log VALUES ('it''s; DELETE FROM x')"));
        Assert.Equal("delete from orders", SqlSafety.Check("  delete from orders ;").Single().Statement);
    }

    [Fact]
    public void Sql_server_batches_split_on_go_lines()
    {
        Assert.Equal(["SELECT 1\n", "\nSELECT 'GO'\n"],
            DbQueryRunner.SplitGoBatches("SELECT 1\nGO\nSELECT 'GO'\ngo"));
        Assert.Equal(["SELECT category FROM t"], DbQueryRunner.SplitGoBatches("SELECT category FROM t"));
    }

    [Fact]
    public void Connections_dialects_and_project_json_never_hold_the_password()
    {
        Assert.Equal("SELECT * FROM `shop`.`order` LIMIT 100;", DbConnectionInfo.SelectTop(DbEngine.MySql, "shop", "order", 100));
        Assert.Equal("SELECT TOP 10 * FROM [dbo].[a]]b];", DbConnectionInfo.SelectTop(DbEngine.SqlServer, "dbo", "a]b", 10));
        Assert.Equal("SELECT * FROM \"t\" LIMIT 5;", DbConnectionInfo.SelectTop(DbEngine.Sqlite, null, "t", 5));

        var pg = new DbConnectionInfo { Name = "dev", Engine = DbEngine.PostgreSql, Host = "db.local", Database = "app", User = "me", Options = "SSL Mode=Disable" };
        var builder = new Npgsql.NpgsqlConnectionStringBuilder(pg.CreateConnection("/p", "pw").ConnectionString);
        Assert.Equal(5432, builder.Port);
        Assert.Equal("pw", builder.Password);
        Assert.Equal(Npgsql.SslMode.Disable, builder.SslMode);

        var config = new ProjectConfig { Databases = [pg] };
        config.Save(_dir.FullName);
        var saved = File.ReadAllText(ProjectConfig.PathFor(_dir.FullName));
        Assert.DoesNotContain("password", saved, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("summary", saved, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("\"engine\": \"postgreSql\"", saved);
        var loaded = ProjectConfig.Load(_dir.FullName)!;
        Assert.Equal("db.local", Assert.Single(loaded.Databases).Host);
        Assert.Contains("\"databases\"", File.ReadAllText(ProjectConfig.ExamplePathFor(_dir.FullName)));
    }

    /// <summary>
    /// Real servers, only when configured: TUGAEDIT_TEST_MYSQL / TUGAEDIT_TEST_POSTGRES / TUGAEDIT_TEST_SQLSERVER hold
    /// a connection as JSON, e.g. {"host":"localhost","user":"root","database":"test","password":"…"}.
    /// </summary>
    [Theory]
    [InlineData("TUGAEDIT_TEST_MYSQL", DbEngine.MySql)]
    [InlineData("TUGAEDIT_TEST_POSTGRES", DbEngine.PostgreSql)]
    [InlineData("TUGAEDIT_TEST_SQLSERVER", DbEngine.SqlServer)]
    public async Task Servers_when_configured(string variable, DbEngine engine)
    {
        if (Environment.GetEnvironmentVariable(variable) is not { Length: > 0 } json) return;
        using var doc = JsonDocument.Parse(json);
        var info = JsonSerializer.Deserialize<DbConnectionInfo>(json, ProjectConfig.Options)!;
        info.Engine = engine;
        var password = doc.RootElement.TryGetProperty("password", out var p) ? p.GetString() : null;

        await using var connection = info.CreateConnection(_dir.FullName, password);
        await connection.OpenAsync();
        var top = await DbSchemaReader.TopLevelAsync(connection, engine);
        Assert.NotEmpty(top);
        var result = await DbQueryRunner.ExecuteAsync(connection, engine, "SELECT 1 AS one", 10);
        Assert.Equal("1", DbResultSet.Display(result.Sets[0].Rows[0][0]));
    }
}
