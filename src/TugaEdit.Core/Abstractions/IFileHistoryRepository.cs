using TugaEdit.Core.Models;

namespace TugaEdit.Core.Abstractions;

/// <summary>Local history: stores snapshots of file contents on each save.</summary>
public interface IFileHistoryRepository
{
    /// <summary>Stores a snapshot unless the content is identical to the latest one.</summary>
    Task<FileSnapshot?> AddSnapshotAsync(string path, string content, CancellationToken ct = default);
    Task<IReadOnlyList<FileSnapshot>> ListAsync(string path, int limit = 50, CancellationToken ct = default);
    Task<string?> GetContentAsync(long snapshotId, CancellationToken ct = default);
}
