namespace TugaEdit.Core.Abstractions;

/// <summary>
/// Things about a project's databases that never go into project.json: passwords and the query history.
/// Keyed by the project folder and the connection name.
/// </summary>
public interface IDbSecretsRepository
{
    Task<string?> GetPasswordAsync(string project, string connection, CancellationToken ct = default);
    Task SetPasswordAsync(string project, string connection, string password, CancellationToken ct = default);
    Task RemovePasswordAsync(string project, string connection, CancellationToken ct = default);

    /// <summary>Adds a query to the history (the same text again moves it to the top). Keeps the last 200.</summary>
    Task AddHistoryAsync(string project, string connection, string sql, CancellationToken ct = default);

    /// <summary>Most recent first.</summary>
    Task<IReadOnlyList<string>> HistoryAsync(string project, string connection, int limit = 100, CancellationToken ct = default);
}
