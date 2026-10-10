namespace Koukei.Application.Models;

public sealed record StorageLocation(Guid Id, string Path, long Revision, int FileCount)
{ public StorageRelocationSource? Original { get; init; } }

public sealed class StorageRelocationSource
{
    public Guid Id { get; }
    public long Revision { get; }
    internal object Payload { get; }
    internal StorageRelocationSource(Guid id, long revision, object payload) { Id = id; Revision = revision; Payload = payload; }
}
public sealed class StorageRelocationConfirmation
{
    public Guid Id { get; }
    public long Revision { get; }
    public string Path { get; }
    internal object Payload { get; }
    internal StorageRelocationConfirmation(Guid id, long revision, string path, object payload) { Id = id; Revision = revision; Path = path; Payload = payload; }
}
public sealed record StorageLocationCursor(string Path, Guid Id);
public sealed record StorageLocationPage(IReadOnlyList<StorageLocation> Items, StorageLocationCursor? NextCursor);
public sealed class StorageLocationConflictException() : InvalidOperationException("The recorded location changed or conflicts with an existing location.");
