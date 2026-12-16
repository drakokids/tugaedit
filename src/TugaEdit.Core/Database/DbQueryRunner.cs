using System.Data.Common;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace TugaEdit.Core.Database;

/// <summary>One result of a query: rows (up to the limit) or, for INSERT/UPDATE/…, the affected count.</summary>
public sealed class DbResultSet
{
    public IReadOnlyList<string> Columns { get; init; } = [];

    /// <summary>Raw values (DBNull → null) for export.</summary>
    public IReadOnlyList<object?[]> Rows { get; init; } = [];

    /// <summary>More rows existed than the limit (they were not read).</summary>
    public bool Truncated { get; init; }

    /// <summary>Rows changed by a statement that returns no rows (-1 when not applicable).</summary>
    public int RecordsAffected { get; init; } = -1;

    public bool HasRows => Columns.Count > 0;

    /// <summary>A value as shown in the grid.</summary>
    public static string Display(object? value) => value switch
    {
        null => "NULL",
        byte[] bytes => "0x" + Convert.ToHexString(bytes.AsSpan(0, Math.Min(bytes.Length, 32))) + (bytes.Length > 32 ? "…" : ""),
        DateTime d => d.TimeOfDay == TimeSpan.Zero ? d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : d.ToString("yyyy-MM-dd HH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture),
        DateTimeOffset d => d.ToString("yyyy-MM-dd HH:mm:ss.FFFFFFFzzz", CultureInfo.InvariantCulture),
        bool b => b ? "true" : "false",
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString() ?? "",
    };

    /// <summary>CSV (RFC 4180: comma, quotes doubled, CRLF), header included.</summary>
    public string ToCsv()
    {
        var sb = new StringBuilder();
        static string Field(string s) =>
            s.IndexOfAny([',', '"', '\n', '\r']) >= 0 ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;
        sb.Append(string.Join(",", Columns.Select(Field))).Append("\r\n");
        foreach (var row in Rows)
            sb.Append(string.Join(",", row.Select(v => v is null ? "" : Field(Display(v))))).Append("\r\n");
        return sb.ToString();
    }

    /// <summary>JSON array of objects (column → value; numbers and booleans stay numbers and booleans).</summary>
    public string ToJson()
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions
               { Indented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
        {
            writer.WriteStartArray();
            foreach (var row in Rows)
            {
                writer.WriteStartObject();
                for (var i = 0; i < Columns.Count; i++)
                {
                    writer.WritePropertyName(Columns[i]);
                    switch (row[i])
                    {
                        case null: writer.WriteNullValue(); break;
                        case bool b: writer.WriteBooleanValue(b); break;
                        case byte or sbyte or short or ushort or int or uint or long or ulong or float or double or decimal:
                            writer.WriteRawValue(((IFormattable)row[i]!).ToString(null, CultureInfo.InvariantCulture)); break;
                        default: writer.WriteStringValue(Display(row[i])); break;
                    }
                }
                writer.WriteEndObject();
            }
            writer.WriteEndArray();
        }
        return Encoding.UTF8.GetString(stream.ToArray());
    }
}

public sealed record DbQueryResult(IReadOnlyList<DbResultSet> Sets, TimeSpan Elapsed)
{
    public int TotalRows => Sets.Sum(s => s.Rows.Count);
    public int TotalAffected => Sets.Where(s => s.RecordsAffected > 0).Sum(s => s.RecordsAffected);
}

/// <summary>Runs SQL (one or more statements) and collects every result, with a row limit per result.</summary>
public static class DbQueryRunner
{
    /// <summary>
    /// Runs <paramref name="sql"/>. For SQL Server, lines with only "GO" split it into batches run one after the other
    /// (as in SSMS / sqlcmd); the other engines get the text as it is.
    /// </summary>
    public static async Task<DbQueryResult> ExecuteAsync(DbConnection connection, DbEngine engine, string sql, int maxRows,
        CancellationToken cancel = default)
    {
        if (engine != DbEngine.SqlServer) return await ExecuteAsync(connection, sql, maxRows, cancel);
        var watch = Stopwatch.StartNew();
        var sets = new List<DbResultSet>();
        foreach (var batch in SplitGoBatches(sql))
            sets.AddRange((await ExecuteAsync(connection, batch, maxRows, cancel)).Sets);
        return new DbQueryResult(sets, watch.Elapsed);
    }

    /// <summary>SQL Server batches: the text between lines that contain only "GO" (any case).</summary>
    public static IReadOnlyList<string> SplitGoBatches(string sql) =>
        System.Text.RegularExpressions.Regex.Split(sql, @"^[ \t]*GO[ \t]*;?[ \t]*\r?$",
                System.Text.RegularExpressions.RegexOptions.Multiline | System.Text.RegularExpressions.RegexOptions.IgnoreCase)
            .Where(b => b.Trim().Length > 0)
            .ToList();

    public static async Task<DbQueryResult> ExecuteAsync(DbConnection connection, string sql, int maxRows, CancellationToken cancel = default)
    {
        var watch = Stopwatch.StartNew();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.CommandTimeout = 0; // the user cancels
        var sets = new List<DbResultSet>();
        await using (var reader = await command.ExecuteReaderAsync(cancel))
        {
            do
            {
                if (reader.FieldCount == 0)
                {
                    sets.Add(new DbResultSet { RecordsAffected = reader.RecordsAffected });
                    continue;
                }
                var columns = Enumerable.Range(0, reader.FieldCount).Select(reader.GetName).ToList();
                var rows = new List<object?[]>();
                var truncated = false;
                while (await reader.ReadAsync(cancel))
                {
                    if (rows.Count >= maxRows)
                    {
                        truncated = true;
                        break;
                    }
                    var values = new object?[reader.FieldCount];
                    for (var i = 0; i < values.Length; i++)
                    {
                        object? value;
                        try { value = reader.IsDBNull(i) ? null : reader.GetValue(i); }
                        catch (Exception e) when (e is InvalidCastException or OverflowException or FormatException)
                        {
                            value = reader.GetString(i); // e.g. MySQL zero dates, huge decimals
                        }
                        values[i] = value;
                    }
                    rows.Add(values);
                }
                sets.Add(new DbResultSet { Columns = columns, Rows = rows, Truncated = truncated });
            } while (await reader.NextResultAsync(cancel));

            // Some drivers only report the total for the batch.
            if (sets.Count == 1 && !sets[0].HasRows && sets[0].RecordsAffected < 0 && reader.RecordsAffected >= 0)
                sets[0] = new DbResultSet { RecordsAffected = reader.RecordsAffected };
        }
        return new DbQueryResult(sets, watch.Elapsed);
    }
}
