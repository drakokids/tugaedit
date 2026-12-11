using System.Text.Json;
using System.Text.Json.Serialization;
using TugaEdit.Core.Abstractions;

namespace TugaEdit.Core.Settings;

/// <summary>Loads/saves <see cref="AppSettings"/> and notifies listeners when they change.</summary>
public sealed class SettingsService(ISettingsRepository repository)
{
    private const string Key = "app.settings";

    internal static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() },
    };

    public AppSettings Current { get; private set; } = new();

    public event EventHandler? Changed;

    public async Task LoadAsync(CancellationToken ct = default)
    {
        var json = await repository.GetAsync(Key, ct);
        if (string.IsNullOrWhiteSpace(json)) return;
        try
        {
            Current = JsonSerializer.Deserialize<AppSettings>(json, Json) ?? new AppSettings();
        }
        catch (JsonException)
        {
            Current = new AppSettings(); // corrupt settings: fall back to defaults
        }
    }

    /// <summary>
    /// Persists session state (open projects, ...) without raising <see cref="Changed"/>: nothing
    /// visual depends on it, and restyling every editor on each tab open would be wasteful.
    /// </summary>
    public Task SaveStateAsync(Action<AppSettings> change, CancellationToken ct = default)
    {
        change(Current);
        return repository.SetAsync(Key, JsonSerializer.Serialize(Current, Json), ct);
    }

    /// <summary>Applies <paramref name="change"/> to the current settings, persists and notifies.</summary>
    public async Task UpdateAsync(Action<AppSettings> change, CancellationToken ct = default)
    {
        change(Current);
        await repository.SetAsync(Key, JsonSerializer.Serialize(Current, Json), ct);
        Changed?.Invoke(this, EventArgs.Empty);
    }
}
