using Koukei.Data.Enums;

namespace Koukei.Data.Services;

internal sealed record SidecarWriteResult(Guid? FileId, bool HasChanges);

internal sealed class PreparedSidecarWrite(FileAttachmentState original, ImportProbeConfirmation? target,
    MediaFileRole role, string? path, bool replace, long? length, DateTimeOffset? modified) : IDisposable
{
    internal FileAttachmentState Original { get; } = original;
    internal ImportProbeConfirmation? Target { get; } = target;
    internal MediaFileRole Role { get; } = role;
    internal string? Path { get; } = path;
    internal bool Replace { get; } = replace;
    internal long? Length { get; } = length;
    internal DateTimeOffset? Modified { get; } = modified;
    private int _disposed;
    internal void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
    public void Dispose() => Interlocked.Exchange(ref _disposed, 1);
}
