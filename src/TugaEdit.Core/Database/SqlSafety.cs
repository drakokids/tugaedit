using System.Text;
using System.Text.RegularExpressions;

namespace TugaEdit.Core.Database;

public enum SqlRisk
{
    DeleteWithoutWhere,
    UpdateWithoutWhere,
    Drop,
    Truncate,
}

/// <summary>Finds statements that change or destroy a lot at once, to confirm them before running.</summary>
public static partial class SqlSafety
{
    /// <summary>Risky statements, in order (one entry per statement, with its first words for the message).</summary>
    public static IReadOnlyList<(SqlRisk Risk, string Statement)> Check(string sql)
    {
        var result = new List<(SqlRisk, string)>();
        foreach (var statement in Statements(StripCommentsAndStrings(sql)))
        {
            var text = statement.Trim();
            if (text.Length == 0) continue;
            var preview = Preview(text);
            if (DeleteRegex().IsMatch(text) && !WhereRegex().IsMatch(text)) result.Add((SqlRisk.DeleteWithoutWhere, preview));
            else if (UpdateRegex().IsMatch(text) && !WhereRegex().IsMatch(text)) result.Add((SqlRisk.UpdateWithoutWhere, preview));
            else if (DropRegex().IsMatch(text)) result.Add((SqlRisk.Drop, preview));
            else if (TruncateRegex().IsMatch(text)) result.Add((SqlRisk.Truncate, preview));
        }
        return result;
    }

    private static string Preview(string statement)
    {
        var oneLine = Regex.Replace(statement, @"\s+", " ");
        return oneLine.Length > 80 ? oneLine[..80] + "…" : oneLine;
    }

    /// <summary>Statements split on ';' (after comments and strings are blanked, so ';' inside them doesn't split).</summary>
    private static IEnumerable<string> Statements(string sql) => sql.Split(';');

    /// <summary>Comments removed and string/identifier contents replaced by spaces (positions don't matter here).</summary>
    internal static string StripCommentsAndStrings(string sql)
    {
        var sb = new StringBuilder(sql.Length);
        for (var i = 0; i < sql.Length; i++)
        {
            var c = sql[i];
            if (c == '-' && i + 1 < sql.Length && sql[i + 1] == '-' || c == '#')
            {
                while (i < sql.Length && sql[i] != '\n') i++;
                sb.Append('\n');
            }
            else if (c == '/' && i + 1 < sql.Length && sql[i + 1] == '*')
            {
                i += 2;
                while (i + 1 < sql.Length && !(sql[i] == '*' && sql[i + 1] == '/')) i++;
                i++;
                sb.Append(' ');
            }
            else if (c is '\'' or '"' or '`')
            {
                var quote = c;
                sb.Append(quote);
                i++;
                while (i < sql.Length)
                {
                    if (sql[i] == quote)
                    {
                        if (i + 1 < sql.Length && sql[i + 1] == quote) { i += 2; continue; } // doubled quote
                        break;
                    }
                    if (sql[i] == '\\' && quote == '\'' && i + 1 < sql.Length) i++; // MySQL escapes
                    i++;
                }
                sb.Append(quote);
            }
            else
            {
                sb.Append(c);
            }
        }
        return sb.ToString();
    }

    [GeneratedRegex(@"^\s*(WITH\b.*?\)\s*)?DELETE\b", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex DeleteRegex();

    [GeneratedRegex(@"^\s*(WITH\b.*?\)\s*)?UPDATE\b", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex UpdateRegex();

    [GeneratedRegex(@"\bWHERE\b", RegexOptions.IgnoreCase)]
    private static partial Regex WhereRegex();

    [GeneratedRegex(@"^\s*DROP\s+(TABLE|DATABASE|SCHEMA|VIEW|INDEX)\b", RegexOptions.IgnoreCase)]
    private static partial Regex DropRegex();

    [GeneratedRegex(@"^\s*TRUNCATE\b", RegexOptions.IgnoreCase)]
    private static partial Regex TruncateRegex();
}
