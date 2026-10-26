using Koukei.Data.Entities;
using Koukei.Data.Entities.Audio;
using Koukei.Data.Entities.Audio.AudioBook;
using Koukei.Data.Entities.Audio.Music;
using Koukei.Data.Entities.Audio.Radio;
using Koukei.Data.Entities.Image;
using Koukei.Data.Entities.Video;
using Koukei.Data.Entities.Video.Movie;
using Koukei.Data.Entities.Video.TV;
using Koukei.Data.Enums;
using Koukei.Data.Dtos;

namespace Koukei.Data.Services;

internal static class MediaItemFactory
{
    public static MediaItem CreatePlayable(MediaItemKind kind) => kind switch
    {
        MediaItemKind.Generic => new GenericMediaEntry(),
        MediaItemKind.Audio => new Audio(),
        MediaItemKind.AudioRecording => new AudioRecording(),
        MediaItemKind.Music => new Music(),
        MediaItemKind.AudioBook => new AudioBook(),
        MediaItemKind.RadioEpisode => new RadioEpisode(),
        MediaItemKind.Video => new Video(),
        MediaItemKind.VideoRecording => new VideoRecording(),
        MediaItemKind.Movie => new Movie(),
        MediaItemKind.TvEpisode => new TvEpisode(),
        MediaItemKind.MusicVideo => new MusicVideo(),
        MediaItemKind.Image => new Image(),
        _ => throw new InvalidOperationException($"Media kind '{kind}' cannot be created from a file.")
    };

    public static MediaOrganizationStatus GetInitialOrganizationStatus(MediaItemKind kind) => kind switch
    {
        MediaItemKind.Audio or MediaItemKind.Video or MediaItemKind.TvEpisode =>
            MediaOrganizationStatus.NeedsAttention,
        _ => MediaOrganizationStatus.Resolved
    };

    public static MediaItem CreateFromProbe(MediaProbeRequest request, MediaItem? existing = null, bool allowUnpreparedDerived = false)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.File);
        var metadata = request.Media;
        var kind = metadata?.Kind ?? existing?.Kind ?? MediaItemKind.Unknown;
        var item = CreatePlayable(kind);
        if (existing is null && request.MediaItemId is { } itemId) item.Id = itemId;
        if (existing is not null) { item.PrimaryCategory = existing.PrimaryCategory; item.PrimaryCategoryOrigin = existing.PrimaryCategoryOrigin; item.ContentForm = existing.ContentForm; }
        item.Name = NormalizeText(metadata?.Name) ?? existing?.Name ??
            Path.GetFileNameWithoutExtension(request.File.Path);
        item.SortName = item.Name;
        item.DateCreated = metadata?.DateCreated ?? existing?.DateCreated ?? DateTimeOffset.UtcNow;
        if (item is Audio audio)
        {
            audio.AlbumTitle = NormalizeText(metadata?.Album);
        }

        var probe = request.File;
        ArgumentException.ThrowIfNullOrWhiteSpace(probe.Path);
        var fullPath = Path.GetFullPath(probe.Path.Trim());
        var file = new MediaFile
        {
            Path = fullPath,
            
            FileName = Path.GetFileName(fullPath),
            Extension = NormalizeText(probe.Extension) ?? Path.GetExtension(fullPath),
            Container = NormalizeText(probe.Container),
            MimeType = NormalizeText(probe.MimeType),
            FileSize = probe.FileSize is >= 0 ? probe.FileSize : null,
            FileCreatedAt = probe.FileCreatedAt,
            FileModifiedAt = probe.FileModifiedAt,
            Hash = NormalizeText(probe.Hash),
            SourceType = SourceType.FileSystem,
            Availability = probe.Availability
        };
        
        MediaProbeSnapshot.Capture(file, metadata);
        item.SetDefaultFileId(file.Id);
        item.Versions.Single().Parts.Single().File = file;
        item.Versions.Single().MediaClass = probe.Streams.Any(s => s.Type == MediaStreamType.Video) || probe.Width > 0 ? MediaType.Video : probe.Streams.Any(s => s.Type == MediaStreamType.Audio) ? MediaType.Audio : item.MediaType;

        var artworkPositions = new HashSet<(LinkedImageType Type, int Index)>();
        foreach (var artwork in request.ArtworkFiles)
        {
            ArgumentNullException.ThrowIfNull(artwork);
            ArgumentException.ThrowIfNullOrWhiteSpace(artwork.Path);
            if (artwork.ImageIndex < 0 ||
                !artworkPositions.Add((artwork.ImageType, artwork.ImageIndex)))
            {
                throw new ArgumentException(
                    "Artwork files require distinct image positions with non-negative indexes.",
                    nameof(request));
            }

            if (!artwork.IsDerived)
            {
                var asset = artwork.PreparedAsset ?? throw new InvalidOperationException("Formal probe artwork must be prepared before persistence.");
                item.Artwork.Add(new MediaArtwork
                {
                    ImageType = artwork.ImageType, ImageIndex = artwork.ImageIndex,
                    SourceKind = MetadataImageSourceKind.LocalFile,
                    Asset = new ArtworkAsset
                    {
                        ContentHash = asset.ContentHash, RelativePath = asset.RelativePath, Path = asset.AbsolutePath,
                        ContentType = asset.ContentType, FileSize = asset.FileSize, Width = asset.Width, Height = asset.Height
                    }
                });
                continue;
            }
            if (artwork.ImageType != LinkedImageType.Thumb)
                throw new ArgumentException("Derived probe images must be thumbnails.");
            var observation = artwork.PreparedDerivedObservation ?? (allowUnpreparedDerived
                ? ArtworkFileObservation.WithoutFacts(artwork.Path)
                : throw new InvalidOperationException("Derived probe artwork must be prepared before persistence."));
            if (!StringComparer.Ordinal.Equals(PathNormalizer.Normalize(artwork.Path), PathNormalizer.Normalize(observation.Path)))
                throw new ArgumentException("The derived artwork observation belongs to another path.");
            var artworkFile = observation.CreateFile();
            item.Images.Add(new LinkedImage
            {
                ImageType = artwork.ImageType,
                ImageIndex = artwork.ImageIndex,
                MediaFile = artworkFile,
                MediaFileId = artworkFile.Id,
                SourceKind = MetadataImageSourceKind.LocalFile,
                DateModified = DateTimeOffset.UtcNow
            });
        }

        foreach (var streamProbe in probe.Streams)
        {
            if (CreateStream(streamProbe) is not { } stream) continue;
            stream.MediaFile = file;
            stream.MediaFileId = file.Id;
            file.MediaStreams.Add(stream);
        }
        if (file.MediaStreams.Count == 0 && item is Video &&
            (probe.Duration is not null || probe.Width is not null || probe.Height is not null))
        {
            file.MediaStreams.Add(new VideoStreamInfo
            {
                MediaFile = file,
                MediaFileId = file.Id,
                StreamIndex = 0,
                Duration = probe.Duration?.TotalSeconds,
                Width = probe.Width,
                Height = probe.Height
            });
        }
        else if (file.MediaStreams.Count == 0 && item is Audio && probe.Duration is { } audioDuration)
        {
            file.MediaStreams.Add(new AudioStreamInfo
            {
                MediaFile = file,
                MediaFileId = file.Id,
                StreamIndex = 0,
                Duration = audioDuration.TotalSeconds
            });
        }
        if (item is Image && (probe.Width is not null || probe.Height is not null))
        {
            file.ImageInfo.Add(new ImageInfo
            {
                MediaFile = file,
                MediaFileId = file.Id,
                Width = probe.Width,
                Height = probe.Height,
                Format = NormalizeText(probe.Extension)?.TrimStart('.')
            });
        }

        var attachmentPaths = new HashSet<string>(StringComparer.Ordinal)
        {
            file.NormalizedPath
        };
        foreach (var attachmentProbe in probe.Attachments)
        {
            ArgumentNullException.ThrowIfNull(attachmentProbe);
            ArgumentException.ThrowIfNullOrWhiteSpace(attachmentProbe.Path);
            if (attachmentProbe.Role is MediaFileRole.Playable or MediaFileRole.Artwork)
            {
                throw new ArgumentException(
                    "Playable and artwork files cannot be probing attachments.",
                    nameof(request));
            }

            var linkedFullPath = Path.GetFullPath(attachmentProbe.Path.Trim());
            var normalizedLinkedPath = PathNormalizer.Normalize(linkedFullPath);
            if (!attachmentPaths.Add(normalizedLinkedPath))
            {
                throw new ArgumentException(
                    "File probe attachments require distinct paths.",
                    nameof(request));
            }

            var attachment = new MediaFile
            {
                Path = linkedFullPath,
                
                FileName = Path.GetFileName(linkedFullPath),
                Extension = Path.GetExtension(linkedFullPath),
                FileSize = attachmentProbe.FileSize is >= 0 ? attachmentProbe.FileSize : null,
                FileCreatedAt = attachmentProbe.FileCreatedAt,
                FileModifiedAt = attachmentProbe.FileModifiedAt,
                Hash = NormalizeText(attachmentProbe.Hash),
                SourceType = SourceType.FileSystem,
                Availability = probe.Availability
            };
            file.AttachmentLinks.Add(new FileAttachment { OwnerFile = file, OwnerFileId = file.Id, AttachmentFile = attachment, AttachmentFileId = attachment.Id, Role = attachmentProbe.Role, SortOrder = file.AttachmentLinks.Count });
        }

        return item;
    }

    internal static MediaStreamInfo? CreateStream(MediaStreamProbeResult probe)
    {
        MediaStreamInfo? stream = probe.Type switch
        {
            MediaStreamType.Video => new VideoStreamInfo
            {
                Width = probe.Width is > 0 ? probe.Width : null,
                Height = probe.Height is > 0 ? probe.Height : null,
                FrameRate = probe.FrameRate is > 0 ? probe.FrameRate : null,
                CodecProfile = NormalizeText(probe.CodecProfile),
                PixelFormat = NormalizeText(probe.PixelFormat),
                Rotation = probe.Rotation
            },
            MediaStreamType.Audio => new AudioStreamInfo
            {
                Channels = probe.Channels is > 0 ? probe.Channels : null,
                ChannelLayout = NormalizeText(probe.ChannelLayout),
                SampleRate = probe.SampleRate is > 0 ? probe.SampleRate : null,
                BitDepth = probe.BitDepth is > 0 ? probe.BitDepth : null
            },
            MediaStreamType.Subtitle => new SubtitleStreamInfo(),
            _ => null
        };
        if (stream is null) return null;
        stream.StreamIndex = Math.Max(0, probe.StreamIndex);
        stream.Duration = probe.Duration is { } duration && duration > TimeSpan.Zero
            ? duration.TotalSeconds
            : null;
        stream.Codec = NormalizeText(probe.Codec);
        stream.Language = NormalizeText(probe.Language);
        stream.BitRate = probe.BitRate is > 0 ? probe.BitRate : null;
        stream.IsDefault = probe.IsDefault;
        stream.IsForced = probe.IsForced;
        stream.Title = NormalizeText(probe.Title);
        return stream;
    }

    private static string? NormalizeText(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
