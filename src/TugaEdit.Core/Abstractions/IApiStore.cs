namespace TugaEdit.Core.Abstractions;

/// <summary>
/// What the API page keeps out of project.json: secrets (login password, HMAC secret, secret variables) and each
/// person's own values of requests (body, headers, parameters). Keyed by project folder and environment name.
/// </summary>
public interface IApiStore
{
    /// <summary>Kinds of secret: "login", "hmac", or "var:" + variable name.</summary>
    Task<string?> GetSecretAsync(string project, string environment, string name, CancellationToken ct = default);

    /// <summary>An empty value removes the secret.</summary>
    Task SetSecretAsync(string project, string environment, string name, string value, CancellationToken ct = default);

    /// <summary>A request's own values (JSON), or null.</summary>
    Task<string?> GetValuesAsync(string project, string environment, string key, CancellationToken ct = default);

    /// <summary>Null removes them.</summary>
    Task SetValuesAsync(string project, string environment, string key, string? json, CancellationToken ct = default);

    /// <summary>The request's values follow it when its key changes (method or URL saved), in every environment.</summary>
    Task RenameValuesAsync(string project, string oldKey, string newKey, CancellationToken ct = default);

    /// <summary>Secrets and values follow a renamed environment; with <paramref name="newName"/> null they are removed.</summary>
    Task RenameEnvironmentAsync(string project, string oldName, string? newName, CancellationToken ct = default);
}
