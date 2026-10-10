using System.Collections.ObjectModel;

namespace Koukei.Application.Models;

/// <summary>Original owner identities, versions and file inventory captured before attachment editing.</summary>
public sealed class FileAttachmentEditState
{
    public Guid OwnerFileId { get; }
    public IReadOnlyDictionary<Guid, long> ExpectedRevisions { get; }
    internal object Payload { get; }
    internal FileAttachmentEditState(Guid ownerFileId, IReadOnlyDictionary<Guid, long> revisions, object payload)
    {
        OwnerFileId = ownerFileId;
        ExpectedRevisions = new ReadOnlyDictionary<Guid, long>(revisions.ToDictionary(x => x.Key, x => x.Value));
        Payload = payload;
    }
}

/// <summary>Frozen attachment values; retain for retry, dispose after final commit or outer rollback.</summary>
public sealed class SidecarPreparedWrite : IDisposable
{
    public Guid OwnerFileId { get; }
    internal object Payload { get; }
    internal SidecarPreparedWrite(Guid ownerFileId, object payload) { OwnerFileId = ownerFileId; Payload = payload; }
    public void Dispose() => ((IDisposable)Payload).Dispose();
}
