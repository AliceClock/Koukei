using Koukei.Data.Dtos;
using Koukei.Data.Entities;

namespace Koukei.Data.Services;

internal sealed record FileRegistrationConfirmation(Guid ItemId, long ExpectedRevision,
    ImportProbeConfirmation Target, MediaFileAttachOptions Options, FileAttachmentState? Attachments);
internal sealed record FileRegistrationResult(MediaFile File, bool HasChanges);
internal sealed class PreparedFileRegistration(FileRegistrationConfirmation original,
    PreparedSidecarWrite? sidecar, long? length, DateTimeOffset? modified) : IDisposable
{
    internal FileRegistrationConfirmation Original { get; } = original;
    internal PreparedSidecarWrite? Sidecar { get; } = sidecar;
    internal long? Length { get; } = length;
    internal DateTimeOffset? Modified { get; } = modified;
    private int _disposed;
    internal void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
    public void Dispose() { if (Interlocked.Exchange(ref _disposed, 1) == 0) Sidecar?.Dispose(); }
}
