using System.Data.Common;
using System.Text.Json.Serialization;
using Microsoft.Data.SqlClient;
using Microsoft.Data.Sqlite;
using MySqlConnector;
using Npgsql;

namespace TugaEdit.Core.Database;

public enum DbEngine
{
    Sqlite,
    MySql,
    PostgreSql,
    SqlServer,
}

/// <summary>
/// A database of the project (project.json "databases"). Never holds the password: that is kept in the
/// app's own database, per project and connection name.
/// </summary>
public sealed class DbConnectionInfo
{
    public string Name { get; set; } = "";
    public DbEngine Engine { get; set; }

    public string Host { get; set; } = "";

    /// <summary>0 = the engine's default port.</summary>
    public int Port { get; set; }

    public string Database { get; set; } = "";
    public string User { get; set; } = "";

    /// <summary>SQLite: the database file (absolute or relative to the project).</summary>
    public string File { get; set; } = "";

    /// <summary>Extra connection-string settings, "Key=value; Key=value" (e.g. "SSL Mode=Require").</summary>
    public string Options { get; set; } = "";

    public DbConnectionInfo Clone() => new()
    {
        Name = Name, Engine = Engine, Host = Host, Port = Port, Database = Database, User = User, File = File, Options = Options,
    };

    [JsonIgnore]
    public bool NeedsPassword => Engine != DbEngine.Sqlite;

    public static int DefaultPort(DbEngine engine) => engine switch
    {
        DbEngine.MySql => 3306,
        DbEngine.PostgreSql => 5432,
        DbEngine.SqlServer => 1433,
        _ => 0,
    };

    [JsonIgnore]
    public int EffectivePort => Port > 0 ? Port : DefaultPort(Engine);

    public static string EngineName(DbEngine engine) => engine switch
    {
        DbEngine.Sqlite => "SQLite",
        DbEngine.MySql => "MySQL / MariaDB",
        DbEngine.PostgreSql => "PostgreSQL / CockroachDB",
        _ => "SQL Server",
    };

    /// <summary>Short label for the tree ("db@host" or the file name).</summary>
    [JsonIgnore]
    public string Summary => Engine == DbEngine.Sqlite
        ? System.IO.Path.GetFileName(File)
        : $"{(Database.Length > 0 ? Database + "@" : "")}{(Host.Length > 0 ? Host : "localhost")}";

    public string ResolveFile(string projectRoot) =>
        System.IO.Path.GetFullPath(System.IO.Path.Combine(projectRoot, File.Trim()));

    /// <summary>A connection (not opened). <paramref name="password"/> is null for SQLite or none.</summary>
    public DbConnection CreateConnection(string projectRoot, string? password)
    {
        DbConnectionStringBuilder builder;
        switch (Engine)
        {
            case DbEngine.Sqlite:
                var file = ResolveFile(projectRoot);
                builder = new SqliteConnectionStringBuilder { DataSource = file, Mode = SqliteOpenMode.ReadWrite };
                break;
            case DbEngine.MySql:
                builder = new MySqlConnectionStringBuilder
                {
                    Server = HostOrLocal, Port = (uint)EffectivePort, Database = Database, UserID = User, Password = password ?? "",
                    AllowUserVariables = true, ConnectionTimeout = 10,
                };
                break;
            case DbEngine.PostgreSql:
                builder = new NpgsqlConnectionStringBuilder
                {
                    Host = HostOrLocal, Port = EffectivePort, Database = Database.Length > 0 ? Database : null, Username = User,
                    Password = password, Timeout = 10,
                };
                break;
            default:
                var sql = new SqlConnectionStringBuilder
                {
                    DataSource = $"{HostOrLocal},{EffectivePort}", UserID = User, Password = password ?? "", ConnectTimeout = 10,
                    // Development servers usually have self-signed certificates.
                    TrustServerCertificate = IsLocalHost,
                };
                if (Database.Length > 0) sql.InitialCatalog = Database;
                if (User.Length == 0) sql.IntegratedSecurity = true;
                builder = sql;
                break;
        }
        foreach (var (key, value) in ParseOptions(Options)) builder[key] = value;

        DbConnection connection = Engine switch
        {
            DbEngine.Sqlite => new SqliteConnection(builder.ConnectionString),
            DbEngine.MySql => new MySqlConnection(builder.ConnectionString),
            DbEngine.PostgreSql => new NpgsqlConnection(builder.ConnectionString),
            _ => new SqlConnection(builder.ConnectionString),
        };
        return connection;
    }

    private string HostOrLocal => Host.Trim().Length > 0 ? Host.Trim() : "localhost";

    private bool IsLocalHost => HostOrLocal is "localhost" or "127.0.0.1" or "::1" || HostOrLocal.StartsWith("localhost,") || HostOrLocal.StartsWith(@".\");

    public static IEnumerable<(string Key, string Value)> ParseOptions(string options)
    {
        foreach (var part in options.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var eq = part.IndexOf('=');
            if (eq > 0) yield return (part[..eq].Trim(), part[(eq + 1)..].Trim());
        }
    }

    /// <summary>Identifier quoted for the engine ("name", `name`, [name]).</summary>
    public static string Quote(DbEngine engine, string name) => engine switch
    {
        DbEngine.MySql => "`" + name.Replace("`", "``") + "`",
        DbEngine.SqlServer => "[" + name.Replace("]", "]]") + "]",
        _ => "\"" + name.Replace("\"", "\"\"") + "\"",
    };

    /// <summary>"SELECT the first rows" for a table, in the engine's dialect.</summary>
    public static string SelectTop(DbEngine engine, string? schema, string table, int rows)
    {
        var name = (schema is { Length: > 0 } && engine != DbEngine.Sqlite ? Quote(engine, schema) + "." : "") + Quote(engine, table);
        return engine == DbEngine.SqlServer
            ? $"SELECT TOP {rows} * FROM {name};"
            : $"SELECT * FROM {name} LIMIT {rows};";
    }
}
