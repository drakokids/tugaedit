namespace TugaEdit.Core.Abstractions;

/// <summary>Simple key/value settings store (theme, font size, layout, ...).</summary>
public interface ISettingsRepository
{
    Task<string?> GetAsync(string key, CancellationToken ct = default);
    Task SetAsync(string key, string value, CancellationToken ct = default);
}
