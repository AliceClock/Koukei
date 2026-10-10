using Koukei.Data.Dtos;

namespace Koukei.Data.Services;

/// <summary>Frozen probe values and resources; retained across failed commits and outer rollbacks.</summary>
internal sealed class PreparedProbeWrite(ProbeConfirmation confirmation, MediaProbeRequest request,
    string assetRoot, string[] inventoryPaths, string inventoryFingerprint, IDisposable? resources) : IDisposable
{
    internal ProbeConfirmation Confirmation { get; } = confirmation;
    internal MediaProbeRequest Request { get; } = request;
    internal string AssetRoot { get; } = assetRoot;
    internal string[] InventoryPaths { get; } = inventoryPaths;
    internal string InventoryFingerprint { get; } = inventoryFingerprint;
    private readonly PreparedProbeResourceLease _resources = new(request, resources);
    internal IDisposable Acquire() => _resources.Acquire();
    public void Dispose() => _resources.Dispose();

    internal static MediaProbeRequest Freeze(MediaProbeRequest source)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(source.File);
        return new()
        {
            MediaItemId = source.MediaItemId, ExistingAlbumId = source.ExistingAlbumId,
            NewAlbumDraftId = source.NewAlbumDraftId, NewAlbumName = source.NewAlbumName,
            Media = source.Media is { } media ? new()
            {
                Kind = media.Kind, Name = media.Name, DateCreated = media.DateCreated,
                Artist = media.Artist, Album = media.Album
            } : null,
            File = new()
            {
                Path = source.File.Path, Extension = source.File.Extension, Container = source.File.Container,
                MimeType = source.File.MimeType, FileSize = source.File.FileSize,
                FileCreatedAt = source.File.FileCreatedAt, FileModifiedAt = source.File.FileModifiedAt,
                Hash = source.File.Hash, Duration = source.File.Duration, Width = source.File.Width,
                Height = source.File.Height, Availability = source.File.Availability,
                Attachments = source.File.Attachments.Select(x => new MediaAttachmentFileProbeResult
                {
                    Path = x.Path, Role = x.Role, FileSize = x.FileSize, FileCreatedAt = x.FileCreatedAt,
                    FileModifiedAt = x.FileModifiedAt, Hash = x.Hash
                }).ToArray(),
                Streams = source.File.Streams.Select(x => new MediaStreamProbeResult
                {
                    Type = x.Type, StreamIndex = x.StreamIndex, Duration = x.Duration,
                    Codec = x.Codec, CodecProfile = x.CodecProfile, Language = x.Language,
                    BitRate = x.BitRate, IsDefault = x.IsDefault, IsForced = x.IsForced, Title = x.Title,
                    Width = x.Width, Height = x.Height, FrameRate = x.FrameRate,
                    PixelFormat = x.PixelFormat, Rotation = x.Rotation, Channels = x.Channels,
                    ChannelLayout = x.ChannelLayout, SampleRate = x.SampleRate, BitDepth = x.BitDepth
                }).ToArray()
            },
            ArtworkFiles = source.ArtworkFiles.Select(x => new MediaArtworkFileProbeResult
            {
                Path = x.Path, IsDerived = x.IsDerived, ImageType = x.ImageType, ImageIndex = x.ImageIndex,
                PreparedAsset = x.PreparedAsset, PreparedDerivedObservation = x.PreparedDerivedObservation
            }).ToArray()
        };
    }
}

/// <summary>Resource lifetime shared by registered-file probes and path-based imports.</summary>
internal sealed class PreparedProbeResourceLease(MediaProbeRequest request, IDisposable? resources) : IDisposable
{
    private readonly object _gate = new();
    private int _users;
    private bool _disposed;

    internal IDisposable Acquire()
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _users++;
            return new UseLease(this);
        }
    }
    private void Release()
    {
        lock (_gate) { _users--; if (_disposed && _users == 0) Close(); }
    }
    public void Dispose()
    {
        lock (_gate) { if (_disposed) return; _disposed = true; if (_users == 0) Close(); }
    }
    private void Close()
    {
        if (resources is not null) resources.Dispose();
        else foreach (var asset in request.ArtworkFiles.Select(x => x.PreparedAsset).OfType<PreparedArtworkAsset>().Distinct()) asset.Dispose();
    }
    private sealed class UseLease(PreparedProbeResourceLease owner) : IDisposable
    {
        private PreparedProbeResourceLease? _owner = owner;
        public void Dispose() => Interlocked.Exchange(ref _owner, null)?.Release();
    }

}
