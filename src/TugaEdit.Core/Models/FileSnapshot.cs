namespace TugaEdit.Core.Models;

/// <summary>A saved version of a file's content, used for local history.</summary>
public sealed record FileSnapshot(long Id, string Path, string ContentHash, DateTimeOffset CreatedAt, long SizeBytes);
