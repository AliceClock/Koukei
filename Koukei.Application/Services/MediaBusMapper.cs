using Koukei.Application.Models;
using Koukei.Data.Entities;
using Koukei.Data.Entities.Audio;
using Koukei.Data.Entities.Audio.Music;
using Koukei.Data.Enums;
using Koukei.Data.Services;

using DataImage = Koukei.Data.Entities.Image.Image;
using DataAudioBook = Koukei.Data.Entities.Audio.AudioBook.AudioBook;
using DataMovie = Koukei.Data.Entities.Video.Movie.Movie;
using DataRadioEpisode = Koukei.Data.Entities.Audio.Radio.RadioEpisode;
using DataMediaItemKind = Koukei.Data.Enums.MediaItemKind;
using DataTvEpisode = Koukei.Data.Entities.Video.TV.TvEpisode;
using DataTvSeason = Koukei.Data.Entities.Video.TV.TvSeason;

namespace Koukei.Application.Services;

internal static class MediaBusMapper
{
    internal static MediaLibraryPlaybackItem ToPlaybackItem(
        Koukei.Data.Dtos.MediaLibraryPlaybackItem item,
        UserMediaState? state,
        UserMediaVersionState? versionState = null)
    {
        return new MediaLibraryPlaybackItem
        {
            Id = item.MediaItemId,
            MediaItemId = item.MediaItemId,
            MediaFileId = item.MediaFileId,
            VersionId = item.VersionId,
            VersionPartId = item.VersionPartId,
            Title = item.Name,
            Path = item.Path,
            Attachments = item.Attachments.Select(ToBusAttachment).ToList(),
            DateCreated = item.DateCreated,
            Duration = item.DurationSeconds is > 0 and var duration
                ? TimeSpan.FromSeconds(duration)
                : null,
            Kind = item.MediaClass != MediaType.Unknown ? (MediaLibraryItemKind)(int)item.MediaClass : GetMediaKind(item.Kind),
            LibraryId = item.LibraryId,
            RootId = item.RootId,
            Availability = ToAvailability(item.Availability),
            Artist = item.Artist,
            Album = item.Album,
            ThumbnailPath = item.ThumbnailPath,
            PlaybackPosition = (versionState?.VersionId == item.VersionId && versionState?.PartId == item.VersionPartId ? versionState?.PlaybackPositionTicks : null) is >= 0 and var ticks
                ? TimeSpan.FromTicks(ticks)
                : null
        };
    }

    internal static Koukei.Data.Dtos.MediaProbeRequest ToDataProbe(
        MediaImportRequest request,
        Guid? mediaItemId = null,
        bool requireCategory = true, bool genericEntry = false)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.Media);
        ArgumentNullException.ThrowIfNull(request.File);

        var media = request.Media;
        DataMediaItemKind kind;
        if (media.Kind is MediaLibraryItemKind.Audio or MediaLibraryItemKind.Video)
        {
            if (media.Category == MediaLibraryCategory.Unknown && !requireCategory)
            {
                kind = media.Kind == MediaLibraryItemKind.Audio
                    ? DataMediaItemKind.Music
                    : DataMediaItemKind.Video;
            }
            else
            {
                if (!genericEntry && GetFamily(media.Category) != media.Kind)
                    throw new ArgumentException("The semantic import type does not match this legacy import entry.", nameof(request));
                kind = genericEntry && media.Category is MediaLibraryCategory.OtherAudio or MediaLibraryCategory.OtherVideo or MediaLibraryCategory.Unknown
                    ? DataMediaItemKind.Generic : ToDataKind(media.Category);
            }
        }
        else if (media.Kind == MediaLibraryItemKind.Image &&
                 media.Category == MediaLibraryCategory.Unknown)
        {
            kind = DataMediaItemKind.Image;
        }
        else
        {
            throw new ArgumentOutOfRangeException(
                nameof(request),
                media.Kind,
                "Only audio, video, and image items can be imported.");
        }

        return new Koukei.Data.Dtos.MediaProbeRequest
        {
            MediaItemId = mediaItemId,
            ExistingAlbumId = request.ExistingAlbumId,
            NewAlbumDraftId = request.NewAlbumDraftId,
            NewAlbumName = request.NewAlbumName,
            Media = new Koukei.Data.Dtos.MediaItemProbeMetadata
            {
                Kind = kind,
                Name = media.Name,
                DateCreated = media.DateCreated,
                Artist = media.Artist,
                Album = media.Album
            },
            File = ToDataProbeFile(request.File),
            ArtworkFiles = request.ArtworkFiles.Select(artwork =>
            {
                ArgumentNullException.ThrowIfNull(artwork);
                return new Koukei.Data.Dtos.MediaArtworkFileProbeResult
                {
                    IsDerived = artwork.IsDerived,
                    Path = artwork.Path,
                    ImageType = (LinkedImageType)(int)artwork.Kind,
                    ImageIndex = artwork.Index
                };
            }).ToArray()
        };
    }

    internal static Koukei.Data.Dtos.MediaProbeRequest ToDataProbe(
        MediaFileProbeResult file,
        Guid? mediaItemId = null, FileAttachment? attachment = null)
    {
        ArgumentNullException.ThrowIfNull(file);
        return new Koukei.Data.Dtos.MediaProbeRequest
        {
            MediaItemId = mediaItemId,
            File = ToDataProbeFile(file)
        };
    }

    private static Koukei.Data.Dtos.MediaFileProbeResult ToDataProbeFile(
        MediaFileProbeResult file)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(file.Path);
        return new Koukei.Data.Dtos.MediaFileProbeResult
        {
            Path = file.Path,
            Attachments = file.Attachments.Select(attachment =>
            {
                ArgumentNullException.ThrowIfNull(attachment);
                return new Koukei.Data.Dtos.MediaAttachmentFileProbeResult
                {
                    Path = attachment.Path,
                    Role = (Koukei.Data.Enums.MediaFileRole)(int)attachment.Role,
                    FileSize = attachment.FileSize,
                    FileCreatedAt = attachment.FileCreatedAt,
                    FileModifiedAt = attachment.LastModified,
                    Hash = attachment.Hash
                };
            }).ToArray(),
            Extension = file.Extension,
            Container = FirstNonEmptyOrNull(file.ContainerFormat, file.Extension?.TrimStart('.')),
            FileSize = file.FileSize is >= 0 ? file.FileSize : null,
            FileCreatedAt = file.FileCreatedAt,
            FileModifiedAt = file.LastModified,
            Duration = file.Duration,
            Width = file.Width,
            Height = file.Height,
            Availability = Koukei.Data.Enums.MediaFileAvailability.Unmanaged,
            Streams = file.Streams.Select(ToDataProbeStream).ToArray()
        };
    }

    private static Koukei.Data.Dtos.MediaStreamProbeResult ToDataProbeStream(
        MediaStreamProbeResult stream) => new()
    {
        Type = (Koukei.Data.Enums.MediaStreamType)(int)stream.Kind,
        StreamIndex = Math.Max(0, stream.StreamIndex),
        Duration = stream.Duration is { } duration && duration > TimeSpan.Zero ? duration : null,
        Codec = NormalizeOptionalText(stream.Codec),
        CodecProfile = NormalizeOptionalText(stream.CodecProfile),
        Language = NormalizeOptionalText(stream.Language),
        BitRate = stream.BitRate is > 0 ? stream.BitRate : null,
        IsDefault = stream.IsDefault,
        IsForced = stream.IsForced,
        Title = NormalizeOptionalText(stream.Title),
        Width = stream.Width is > 0 ? stream.Width : null,
        Height = stream.Height is > 0 ? stream.Height : null,
        FrameRate = stream.FrameRate is > 0 ? stream.FrameRate : null,
        PixelFormat = NormalizeOptionalText(stream.PixelFormat),
        Rotation = stream.Rotation,
        Channels = stream.Channels is > 0 ? stream.Channels : null,
        ChannelLayout = NormalizeOptionalText(stream.ChannelLayout),
        SampleRate = stream.SampleRate is > 0 ? stream.SampleRate : null,
        BitDepth = stream.BitDepth is > 0 ? stream.BitDepth : null
    };
    internal static MediaLibraryItem ToBusItem(Koukei.Data.Dtos.MediaLibraryCard item, UserMediaState? state)
    {
        var file = item.PrimaryFile;
        var path = file?.Path ?? string.Empty;
        var streams = file?.Streams ?? [];
        var video = streams.FirstOrDefault(stream => stream.Type == MediaStreamType.Video);
        var duration = streams.Select(stream => stream.DurationSeconds).FirstOrDefault(value => value > 0);
        string? Image(LinkedImageType type) => item.Artwork.FirstOrDefault(image => image.ImageType == type)?.Path;
        var poster = Image(LinkedImageType.Primary);
        return new MediaLibraryItem
        {
            IndexNumber = item.IndexNumber, ParentIndexNumber = item.ParentIndexNumber,
            EpisodeNumberText = item.EpisodeNumberText,
            EpisodeType = item.EpisodeType,
            AirsBeforeSeasonNumber = item.AirsBeforeSeasonNumber,
            AirsBeforeEpisodeNumber = item.AirsBeforeEpisodeNumber,
            AirsAfterSeasonNumber = item.AirsAfterSeasonNumber,
            AirsAfterEpisodeNumber = item.AirsAfterEpisodeNumber,
            Id = item.Id, Revision = item.Revision,
            PrimaryCategory = item.PrimaryCategory, ContentForm = item.ContentForm, VersionId = item.VersionId, VersionPartId = item.VersionPartId, Name = item.Name, MediaFileId = file?.Id, Path = path,
            Attachments = file?.Attachments.Select(ToBusAttachment).ToList() ?? [],
            Extension = string.IsNullOrWhiteSpace(file?.Container) ? Path.GetExtension(path) :
                Path.GetExtension(path) is { Length: > 0 } extension ? extension : $".{file.Container.TrimStart('.')}",
            ContainerFormat = file?.Container, FileSize = file?.FileSize, DateCreated = item.DateCreated,
            MetadataRefreshedAt = item.DateLastRefreshed, FileProbedAt = file?.LastProbeAt, LastModified = file?.FileModifiedAt,
            Duration = duration > 0 ? TimeSpan.FromSeconds(duration.Value) : null,
            Width = video?.Width ?? file?.ImageWidth, Height = video?.Height ?? file?.ImageHeight,
            Kind = item.MediaClass != MediaType.Unknown ? (MediaLibraryItemKind)(int)item.MediaClass : GetMediaKind(item.Kind), Category = item.Kind == DataMediaItemKind.Generic ? (item.MediaClass == MediaType.Video ? MediaLibraryCategory.OtherVideo : MediaLibraryCategory.OtherAudio) : ToCategory(item.Kind), DetailKind = ToDetailKind(item.Kind),
            CollectionKind = item.Kind is DataMediaItemKind.MusicAlbum or DataMediaItemKind.AudioBookSeries or DataMediaItemKind.Radio or
                DataMediaItemKind.MovieSeries or DataMediaItemKind.TvSeason or DataMediaItemKind.TvSeries ? (MediaCollectionKind)(int)item.Kind : null,
            CollectionId = item.Kind switch
            {
                DataMediaItemKind.Music or DataMediaItemKind.AudioBook or DataMediaItemKind.RadioEpisode or
                    DataMediaItemKind.Movie or DataMediaItemKind.TvSeason => item.ParentId,
                DataMediaItemKind.TvEpisode when item.RootAncestorKind == DataMediaItemKind.TvSeries => item.RootAncestorId,
                _ => null
            },
            SeasonId = item.Kind == DataMediaItemKind.TvEpisode && item.ParentKind == DataMediaItemKind.TvSeason ? item.ParentId : null,
            LibraryIds = item.LibraryIds, LibraryId = item.LibraryIds.Count == 1 ? item.LibraryIds[0] : null,
            RootId = file?.RootId, Availability = file is null ? MediaAvailability.Unmanaged : ToAvailability((MediaItemAvailability)file.Availability),
            ThumbnailPath = Image(LinkedImageType.Thumb) ?? poster ?? item.DerivedThumbnailPath,
            PosterPath = poster, BackdropPath = Image(LinkedImageType.Backdrop), BannerPath = Image(LinkedImageType.Banner),
            Overview = NormalizeOptionalText(item.Overview), ProductionYear = item.ProductionYear, Artist = item.Artist,
            CreditPresentationKind = MediaCreditAssociationBus.Presentation(item.Kind), Album = item.Album,
            TrackNumber = item.TrackNumber, DiscNumber = item.DiscNumber,
            Streams = streams.Where(stream => stream.Type is MediaStreamType.Video or MediaStreamType.Audio or MediaStreamType.Subtitle)
                .OrderBy(stream => stream.StreamIndex).Select(ToBusStream).ToList(),
            IsFavorite = state?.IsFavorite ?? false, UserRating = state?.UserRating ?? 0,
            LastOpenedAt = state?.LastOpenedAt, LastPlayedAt = state?.LastPlayedAt, PlayCount = state?.PlayCount ?? 0,
            PlaybackPosition = item.PlaybackPositionTicks is >= 0 and var ticks ? TimeSpan.FromTicks(ticks) : null,
            IdentificationStatus = (Koukei.Application.Models.MediaIdentificationStatus)(int)item.IdentificationStatus,
            MetadataStatus = (Koukei.Application.Models.MediaMetadataStatus)(int)item.MetadataStatus,
            OrganizationStatus = (Koukei.Application.Models.MediaOrganizationStatus)(int)item.OrganizationStatus
        };
    }

    private static MediaStreamProbeResult ToBusStream(Koukei.Data.Dtos.MediaCardStream stream) => new()
    {
        Kind = (MediaLibraryStreamKind)(int)stream.Type, StreamIndex = stream.StreamIndex,
        Duration = stream.DurationSeconds > 0 ? TimeSpan.FromSeconds(stream.DurationSeconds.Value) : null,
        Codec = stream.Codec, CodecProfile = stream.CodecProfile, Language = stream.Language, BitRate = stream.BitRate,
        IsDefault = stream.IsDefault, IsForced = stream.IsForced, Title = stream.Title, Width = stream.Width, Height = stream.Height,
        FrameRate = stream.FrameRate, PixelFormat = stream.PixelFormat, Rotation = stream.Rotation,
        Channels = stream.Channels, ChannelLayout = stream.ChannelLayout, SampleRate = stream.SampleRate, BitDepth = stream.BitDepth
    };

    internal static MediaLibraryItem ToBusItem(
        MediaItem item,
        UserMediaState? state)
    {
        var mediaFile = GetPrimaryMediaFile(item);
        var streams = mediaFile?.MediaStreams ?? [];
        var path = mediaFile?.Path ?? string.Empty;
        var extension = string.IsNullOrWhiteSpace(mediaFile?.Container)
            ? Path.GetExtension(path)
            : Path.GetExtension(path) is { Length: > 0 } pathExtension
                ? pathExtension
                : $".{mediaFile.Container.TrimStart('.')}";
        var videoStream = streams.OfType<VideoStreamInfo>().FirstOrDefault();
        var streamDuration = streams
            .Select(stream => stream.Duration)
            .FirstOrDefault(duration => duration is > 0);
        var imageInfo = item is DataImage
            ? mediaFile?.ImageInfo.FirstOrDefault()
            : null;
        var thumbnailPath = item.Images
            .Where(image => image.ImageType == LinkedImageType.Thumb && image.MediaFile != null)
            .OrderBy(image => image.ImageIndex).ThenBy(image => image.Id)
            .Select(image => image.MediaFile!.Path)
            .FirstOrDefault(path => !string.IsNullOrWhiteSpace(path));
        var posterPath = FindImagePath(item.Artwork, LinkedImageType.Primary);
        var backdropPath = FindImagePath(item.Artwork, LinkedImageType.Backdrop);
        var bannerPath = FindImagePath(item.Artwork, LinkedImageType.Banner);
        thumbnailPath = FindImagePath(item.Artwork, LinkedImageType.Thumb) ?? posterPath ?? thumbnailPath;

        return new MediaLibraryItem
        {
            PrimaryCategory = item.PrimaryCategory, ContentForm = item.ContentForm,
            VersionId = item.GetPlaybackPart()?.VersionId, VersionPartId = item.GetPlaybackPart()?.Id,
            MediaFileId = mediaFile?.Id,
            Revision = item.Revision,
            IndexNumber = item.IndexNumber, ParentIndexNumber = item.ParentIndexNumber,
            EpisodeNumberText = (item as Koukei.Data.Entities.Video.TV.TvEpisode)?.EpisodeNumberText,
            EpisodeType = (item as Koukei.Data.Entities.Video.TV.TvEpisode)?.EpisodeType,
            AirsBeforeSeasonNumber = (item as Koukei.Data.Entities.Video.TV.TvEpisode)?.AirsBeforeSeasonNumber,
            AirsBeforeEpisodeNumber = (item as Koukei.Data.Entities.Video.TV.TvEpisode)?.AirsBeforeEpisodeNumber,
            AirsAfterSeasonNumber = (item as Koukei.Data.Entities.Video.TV.TvEpisode)?.AirsAfterSeasonNumber,
            AirsAfterEpisodeNumber = (item as Koukei.Data.Entities.Video.TV.TvEpisode)?.AirsAfterEpisodeNumber,
            Id = item.Id,
            Name = item.Name,
            Path = path,
            Attachments = mediaFile?.AttachmentLinks
                .Where(attachment => attachment.AttachmentFile.Availability is
                    Koukei.Data.Enums.MediaFileAvailability.Available or
                    Koukei.Data.Enums.MediaFileAvailability.Unmanaged)
                .OrderBy(attachment => attachment.SortOrder)
                .ThenBy(attachment => attachment.Id)
                .Select(ToBusAttachment)
                .ToList() ?? [],
            Extension = extension,
            ContainerFormat = mediaFile?.Container,
            FileSize = mediaFile?.FileSize,
            DateCreated = item.DateCreated,
            MetadataRefreshedAt = item.DateLastRefreshed,
            FileProbedAt = mediaFile?.LastProbeAt,
            LastModified = mediaFile?.FileModifiedAt,
            Duration = streamDuration is > 0 ? TimeSpan.FromSeconds(streamDuration.Value) : null,
            Width = videoStream?.Width ?? imageInfo?.Width,
            Height = videoStream?.Height ?? imageInfo?.Height,
            Kind = MediaVersionSelection.Select(item) is { } version ? (MediaLibraryItemKind)(int)version.MediaClass : GetMediaKind(item.Kind),
            Category = item.Kind == DataMediaItemKind.Generic ? (MediaVersionSelection.Select(item)?.MediaClass == MediaType.Video ? MediaLibraryCategory.OtherVideo : MediaLibraryCategory.OtherAudio) : ToCategory(item.Kind),
            DetailKind = ToDetailKind(item.Kind),
            CollectionId = item switch
            {
                Music music => (music.Membership == null ? (Guid?)null : music.Membership.ParentId),
                DataAudioBook audioBook => (audioBook.Membership == null ? (Guid?)null : audioBook.Membership.ParentId),
                DataRadioEpisode radioEpisode => (radioEpisode.Membership == null ? (Guid?)null : radioEpisode.Membership.ParentId),
                DataMovie movie => (movie.Membership == null ? (Guid?)null : movie.Membership.ParentId),
                DataTvEpisode episode when episode.Ancestry?.Kind == DataMediaItemKind.TvSeries => episode.Ancestry.RootId,
                DataTvSeason season => (season.Membership == null ? (Guid?)null : season.Membership.ParentId),
                _ => null
            },
            SeasonId = item is DataTvEpisode { Membership: { Parent: DataTvSeason } } ? (item.Membership == null ? (Guid?)null : item.Membership.ParentId) : null,
            LibraryIds = item.LibraryMemberships.Select(link => link.LibraryId).Order().ToArray(),
            LibraryId = item.LibraryMemberships.Count == 1 ? item.LibraryMemberships.Single().LibraryId : null,
            RootId = mediaFile?.Discovery?.RootId,
            Availability = mediaFile is null
                ? MediaAvailability.Unmanaged
                : ToAvailability((MediaItemAvailability)mediaFile.Availability),
            ThumbnailPath = thumbnailPath,
            PosterPath = posterPath,
            BackdropPath = backdropPath,
            BannerPath = bannerPath,
            Overview = NormalizeOptionalText(item.Overview),
            ProductionYear = item.ProductionYear,
            Artist = MediaCreditProjection.Artist(item),
            CreditPresentationKind = MediaCreditAssociationBus.Presentation(item.Kind),
            Album = (item as Koukei.Data.Entities.Audio.Audio)?.AlbumTitle,
            TrackNumber = (item as Koukei.Data.Entities.Audio.Music.Music)?.TrackNumber,
            DiscNumber = item.ParentIndexNumber,
            Streams = streams
                .OrderBy(stream => stream.StreamIndex)
                .Select(ToBusStream)
                .Where(stream => stream is not null)
                .Cast<MediaStreamProbeResult>()
                .ToList(),
            IsFavorite = state?.IsFavorite ?? false,
            UserRating = state?.UserRating ?? 0,
            LastOpenedAt = state?.LastOpenedAt,
            LastPlayedAt = state?.LastPlayedAt,
            PlaybackPosition = item.GetPlaybackPositionTicks() is >= 0 and var ticks
                ? TimeSpan.FromTicks(ticks)
                : null,
            PlayCount = state?.PlayCount ?? 0,
            IdentificationStatus = (Koukei.Application.Models.MediaIdentificationStatus)(int)item.IdentificationStatus,
            MetadataStatus = (Koukei.Application.Models.MediaMetadataStatus)(int)item.MetadataStatus,
            OrganizationStatus = (Koukei.Application.Models.MediaOrganizationStatus)(int)item.OrganizationStatus
        };
    }

    internal static MediaFile? GetPrimaryMediaFile(MediaItem item)
    {
        return item.GetPrimaryFile();
    }

    internal static List<MediaFileSummary> ToBusFiles(MediaItem item)
    {
        var parts = item.Versions.OrderByDescending(version => version.IsDefault).ThenBy(version => version.Id)
            .SelectMany(version => version.Parts.OrderBy(part => part.SortOrder).ThenBy(part => part.Id)).ToArray();
        var links = parts.Select(part => part.File).DistinctBy(file => file.Id)
            .SelectMany(file => file.AttachmentLinks).ToArray();
        var documents = item.MetadataDocument is { } document
            ? new[] { ToBusFile(document.File, null, item.Id, roles: [Koukei.Data.Enums.MediaFileRole.Metadata]) }
            : Array.Empty<MediaFileSummary>();
        return parts.Select(part => ToBusFile(part.File, item.GetDefaultFileId(), item.Id, versionPart: part))
            .Concat(links.OrderBy(link => link.SortOrder).ThenBy(link => link.Id)
                .Select(link => ToBusFile(link.AttachmentFile, item.GetDefaultFileId(), item.Id, link))).Concat(documents).ToList();
    }


    internal static MediaFileSummary ToBusFile(
        MediaFile file,
        Guid? preferredFileId,
        Guid? mediaItemId = null,
        FileAttachment? attachment = null,
        VersionPart? versionPart = null,
        IReadOnlyList<Koukei.Data.Enums.MediaFileRole>? roles = null)
    {
        var part = versionPart;
        return new MediaFileSummary
        {
            Id = file.Id,
            MediaItemId = mediaItemId,
            OwnerFileId = attachment?.OwnerFileId,
            AttachmentLinkId = attachment?.Id,
            Roles = (roles ?? (attachment is not null ? [attachment.Role] : part is not null ? [Koukei.Data.Enums.MediaFileRole.Playable] : []))
                .Select(value => (Koukei.Application.Models.MediaFileRole)value).ToArray(),
            Role = (Koukei.Application.Models.MediaFileRole)(roles is { Count: > 0 }
                ? roles.Count == 1 ? roles[0] : Koukei.Data.Enums.MediaFileRole.Other
                : attachment?.Role ?? (part is not null ? Koukei.Data.Enums.MediaFileRole.Playable : Koukei.Data.Enums.MediaFileRole.Other)),
            Path = file.Path,
            FileName = file.FileName,
            Container = file.Container,
            FileSize = file.FileSize,
            LastModified = file.FileModifiedAt,
            Availability = ToAvailability((MediaItemAvailability)file.Availability),
            ProbeStatus = (Koukei.Application.Models.MediaFileProbeStatus)(int)file.ProbeStatus,
            LastProbeAt = file.LastProbeAt,
            ProbeError = file.ProbeError,
            ProbeErrorCode = file.ProbeErrorCode,
            ProbeEvidenceJson = file.ProbeEvidenceJson,
            MediaClass = part is null ? MediaLibraryItemKind.Unknown : (MediaLibraryItemKind)(int)part.Version.MediaClass,
            VersionId = part?.VersionId,
            VersionPartId = part?.Id,
            VersionLabel = part?.Version.Name,
            EditionName = part?.Version.Edition,
            PartIndex = part is { SortOrder: 0 } && part.Version.Parts.Count == 1 ? null : part?.SortOrder,
            AssociationSource = part is null ? null : (Koukei.Application.Models.MediaFileAssociationSource)(int)part.AssociationSource,
            AssociationConfidence = part is null ? null : (Koukei.Application.Models.MediaOrganizationConfidence)(int)part.AssociationConfidence,
            IsPreferred = file.Id == preferredFileId,
            PlaybackPosition = (part?.Version.UserState?.PartId == part?.Id ? part?.Version.UserState?.PlaybackPositionTicks : null) is >= 0 and var playbackTicks
                ? TimeSpan.FromTicks(playbackTicks)
                : null,
            PlayCount = part?.Version.UserState?.PlayCount ?? 0,
            LastPlayedAt = part?.Version.UserState?.LastPlayedAt,
            LastOpenedAt = part?.Version.UserState?.LastOpenedAt,
            Streams = file.MediaStreams
                .OrderBy(stream => stream.StreamIndex)
                .Select(ToBusStream)
                .Where(stream => stream is not null)
                .Cast<MediaStreamProbeResult>()
                .ToList()
        };
    }

    internal static MediaFileAttachment ToBusAttachment(FileAttachment link) => new()
    {
        Id = link.AttachmentFileId,
        AttachmentLinkId = link.Id,
        OwnerFileId = link.OwnerFileId,
        Role = (Koukei.Application.Models.MediaFileRole)(int)link.Role,
        Path = link.AttachmentFile.Path,
        FileSize = link.AttachmentFile.FileSize,
        LastModified = link.AttachmentFile.FileModifiedAt,
        Availability = ToAvailability((MediaItemAvailability)link.AttachmentFile.Availability)
    };

    internal static MediaFileAttachment ToBusAttachment(
        Koukei.Data.Dtos.MediaFileAttachment file) => new()
    {
        Id = file.Id,
        OwnerFileId = file.OwnerFileId,
        AttachmentLinkId = file.AttachmentLinkId,
        Role = (Koukei.Application.Models.MediaFileRole)(int)file.Role,
        Path = file.Path,
        FileSize = file.FileSize,
        LastModified = file.FileModifiedAt,
        Availability = ToAvailability((MediaItemAvailability)file.Availability)
    };

    internal static string? FindImagePath(IEnumerable<ArtworkPlacement> images, LinkedImageType imageType) =>
        images.Where(image => image.ImageType == imageType).OrderByDescending(image => image.IsUserSelected)
            .ThenBy(image => image.ImageIndex)
            .ThenBy(image => image.Id).Select(image => image.Asset?.Path).FirstOrDefault(path => !string.IsNullOrWhiteSpace(path));

    internal static string? FindImagePath(
        IEnumerable<LinkedImage> images,
        LinkedImageType imageType) => images
        .Where(image => image.ImageType == imageType)
        .OrderBy(image => image.ImageIndex)
        .Select(image => image.MediaFile?.Path)
        .FirstOrDefault(path => !string.IsNullOrWhiteSpace(path));


    internal static MediaStreamProbeResult? ToBusStream(MediaStreamInfo stream)
    {
        var kind = stream switch
        {
            VideoStreamInfo => MediaLibraryStreamKind.Video,
            AudioStreamInfo => MediaLibraryStreamKind.Audio,
            SubtitleStreamInfo => MediaLibraryStreamKind.Subtitle,
            _ => MediaLibraryStreamKind.Unknown
        };
        if (kind == MediaLibraryStreamKind.Unknown)
        {
            return null;
        }

        var video = stream as VideoStreamInfo;
        var audio = stream as AudioStreamInfo;
        return new MediaStreamProbeResult
        {
            Kind = kind,
            StreamIndex = stream.StreamIndex,
            Duration = stream.Duration is > 0 ? TimeSpan.FromSeconds(stream.Duration.Value) : null,
            Codec = stream.Codec,
            CodecProfile = video?.CodecProfile,
            Language = stream.Language,
            BitRate = stream.BitRate,
            IsDefault = stream.IsDefault,
            IsForced = stream.IsForced,
            Title = stream.Title,
            Width = video?.Width,
            Height = video?.Height,
            FrameRate = video?.FrameRate,
            PixelFormat = video?.PixelFormat,
            Rotation = video?.Rotation,
            Channels = audio?.Channels,
            ChannelLayout = audio?.ChannelLayout,
            SampleRate = audio?.SampleRate,
            BitDepth = audio?.BitDepth
        };
    }

    internal static MediaLibraryItemKind GetMediaKind(MediaType mediaType, string? extension)
    {
        return mediaType switch
        {
            MediaType.Video => MediaLibraryItemKind.Video,
            MediaType.Audio => MediaLibraryItemKind.Audio,
            MediaType.Image => MediaLibraryItemKind.Image,
            _ => GetMediaKind(extension)
        };
    }

    internal static MediaLibraryItemKind GetMediaKind(DataMediaItemKind kind)
    {
        return kind switch
        {
            DataMediaItemKind.Audio or
            DataMediaItemKind.AudioRecording or
            DataMediaItemKind.Music or
            DataMediaItemKind.AudioBook or
            DataMediaItemKind.RadioEpisode => MediaLibraryItemKind.Audio,
            DataMediaItemKind.Video or
            DataMediaItemKind.VideoRecording or
            DataMediaItemKind.Movie or
            DataMediaItemKind.MovieSeries or
            DataMediaItemKind.TvEpisode or
            DataMediaItemKind.TvSeason or
            DataMediaItemKind.TvSeries or
            DataMediaItemKind.MusicVideo => MediaLibraryItemKind.Video,
            DataMediaItemKind.Image or
            DataMediaItemKind.Photo or
            DataMediaItemKind.PhotoAlbum or
            DataMediaItemKind.Illustration or
            DataMediaItemKind.Artbook or
            DataMediaItemKind.Comic or
            DataMediaItemKind.ComicSeries => MediaLibraryItemKind.Image,
            _ => MediaLibraryItemKind.Unknown
        };
    }


    internal static MediaLibraryItemKind GetFamily(MediaLibraryCategory category)
    {
        return category switch
        {
            MediaLibraryCategory.Music or
            MediaLibraryCategory.AudioBook or
            MediaLibraryCategory.RadioEpisode or
            MediaLibraryCategory.AudioRecording or
            MediaLibraryCategory.OtherAudio => MediaLibraryItemKind.Audio,
            MediaLibraryCategory.Movie or
            MediaLibraryCategory.TvEpisode or
            MediaLibraryCategory.MusicVideo or
            MediaLibraryCategory.VideoRecording or
            MediaLibraryCategory.OtherVideo => MediaLibraryItemKind.Video,
            _ => MediaLibraryItemKind.Unknown
        };
    }

    internal static DataMediaItemKind ToDataKind(MediaLibraryCategory category)
    {
        return category switch
        {
            MediaLibraryCategory.Music => DataMediaItemKind.Music,
            MediaLibraryCategory.AudioBook => DataMediaItemKind.AudioBook,
            MediaLibraryCategory.RadioEpisode => DataMediaItemKind.RadioEpisode,
            MediaLibraryCategory.AudioRecording => DataMediaItemKind.AudioRecording,
            MediaLibraryCategory.OtherAudio => DataMediaItemKind.Audio,
            MediaLibraryCategory.Movie => DataMediaItemKind.Movie,
            MediaLibraryCategory.TvEpisode => DataMediaItemKind.TvEpisode,
            MediaLibraryCategory.MusicVideo => DataMediaItemKind.MusicVideo,
            MediaLibraryCategory.VideoRecording => DataMediaItemKind.VideoRecording,
            MediaLibraryCategory.OtherVideo => DataMediaItemKind.Video,
            _ => throw new ArgumentOutOfRangeException(
                nameof(category),
                category,
                "Unknown is not a persisted media category.")
        };
    }

    internal static MediaLibraryCategory ToCategory(DataMediaItemKind kind)
    {
        return kind switch
        {
            DataMediaItemKind.Music => MediaLibraryCategory.Music,
            DataMediaItemKind.AudioBook => MediaLibraryCategory.AudioBook,
            DataMediaItemKind.RadioEpisode => MediaLibraryCategory.RadioEpisode,
            DataMediaItemKind.AudioRecording => MediaLibraryCategory.AudioRecording,
            DataMediaItemKind.Audio => MediaLibraryCategory.OtherAudio,
            DataMediaItemKind.Movie => MediaLibraryCategory.Movie,
            DataMediaItemKind.TvEpisode => MediaLibraryCategory.TvEpisode,
            DataMediaItemKind.TvSeason => MediaLibraryCategory.TvEpisode,
            DataMediaItemKind.MusicVideo => MediaLibraryCategory.MusicVideo,
            DataMediaItemKind.VideoRecording => MediaLibraryCategory.VideoRecording,
            DataMediaItemKind.Video => MediaLibraryCategory.OtherVideo,
            DataMediaItemKind.MovieSeries => MediaLibraryCategory.Movie,
            DataMediaItemKind.TvSeries => MediaLibraryCategory.TvEpisode,
            _ => MediaLibraryCategory.Unknown
        };
    }

    internal static MediaDetailKind ToDetailKind(DataMediaItemKind kind) => kind switch
    {
        DataMediaItemKind.Movie => MediaDetailKind.Movie,
        DataMediaItemKind.MovieSeries => MediaDetailKind.MovieSeries,
        DataMediaItemKind.TvEpisode => MediaDetailKind.TvEpisode,
        DataMediaItemKind.TvSeason => MediaDetailKind.TvSeason,
        DataMediaItemKind.TvSeries => MediaDetailKind.TvSeries,
        DataMediaItemKind.MusicVideo => MediaDetailKind.MusicVideo,
        DataMediaItemKind.Video or DataMediaItemKind.VideoRecording => MediaDetailKind.Video,
        _ => MediaDetailKind.Unknown
    };

    internal static MediaAvailability ToAvailability(MediaItemAvailability availability)
    {
        return availability switch
        {
            MediaItemAvailability.Unmanaged => MediaAvailability.Unmanaged,
            MediaItemAvailability.Available => MediaAvailability.Available,
            MediaItemAvailability.Missing => MediaAvailability.Missing,
            MediaItemAvailability.Excluded => MediaAvailability.Excluded,
            _ => MediaAvailability.Unknown
        };
    }

    internal static MediaLibraryItemKind GetMediaKind(string? extension)
    {
        if (string.IsNullOrWhiteSpace(extension))
        {
            return MediaLibraryItemKind.Unknown;
        }

        return extension.ToLowerInvariant() switch
        {
            ".mp4" or ".mkv" or ".avi" or ".mov" or ".wmv" or ".flv" or ".webm" or ".m4v" => MediaLibraryItemKind.Video,
            ".mp3" or ".flac" or ".wav" or ".aac" or ".m4a" or ".ogg" or ".wma" => MediaLibraryItemKind.Audio,
            ".jpg" or ".jpeg" or ".png" or ".gif" or ".bmp" or ".webp" or ".tiff" => MediaLibraryItemKind.Image,
            _ => MediaLibraryItemKind.Unknown
        };
    }

    internal static string? FirstNonEmptyOrNull(params string?[] values)
    {
        return values.FirstOrDefault(static value => !string.IsNullOrWhiteSpace(value))?.Trim();
    }

    internal static string? NormalizeOptionalText(string? value)
    {
        return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }

    internal static IReadOnlyList<string> NormalizeOptionalTexts(IEnumerable<string>? values) =>
        values?
            .Select(NormalizeOptionalText)
            .Where(value => value is not null)
            .Select(value => value!)
            .Distinct(StringComparer.Ordinal)
            .ToArray() ?? [];
}

