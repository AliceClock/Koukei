namespace Koukei.Application.Models;

/// <summary>Original registration target and choices. Preserve through preparation and commit.</summary>
public sealed class FileRegistrationConfirmation
{
    public Guid ItemId { get; }
    public long ExpectedRevision { get; }
    public string Path { get; }
    public MediaFileRole Role { get; }
    public Guid? OwnerFileId { get; }
    internal object Payload { get; }
    internal FileRegistrationConfirmation(Guid itemId, long revision, string path, MediaFileRole role, Guid? owner, object payload)
    { ItemId = itemId; ExpectedRevision = revision; Path = path; Role = role; OwnerFileId = owner; Payload = payload; }
}

public sealed class FileRegistrationPreparedWrite : IDisposable
{
    public Guid ItemId { get; }
    internal object Payload { get; }
    internal FileRegistrationPreparedWrite(Guid itemId, object payload) { ItemId = itemId; Payload = payload; }
    public void Dispose() => ((IDisposable)Payload).Dispose();
}
