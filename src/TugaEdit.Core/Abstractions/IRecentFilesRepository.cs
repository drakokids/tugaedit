using TugaEdit.Core.Models;

namespace TugaEdit.Core.Abstractions;

public interface IRecentFilesRepository
{
    /// <summary>Records that <paramref name="path"/> (a file, or a folder) was just opened.</summary>
    Task TouchAsync(string path, bool isFolder = false, CancellationToken ct = default);
    Task<IReadOnlyList<RecentFile>> ListAsync(int limit = 20, CancellationToken ct = default);
    Task RemoveAsync(string path, CancellationToken ct = default);
}
