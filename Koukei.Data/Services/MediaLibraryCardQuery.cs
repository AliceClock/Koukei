using Koukei.Data.Dtos;
using Koukei.Data.Entities;
using Koukei.Data.Entities.Audio;
using Koukei.Data.Entities.Audio.Music;
using Koukei.Data.Entities.Audio.Radio;
using Koukei.Data.Entities.Video.TV;
using Koukei.Data.Enums;
using Microsoft.EntityFrameworkCore;

namespace Koukei.Data.Services;

internal sealed class MediaLibraryCardQuery(KoukeiDbContext context)
{
    public Task<IReadOnlyList<MediaLibraryCard>> ReadAsync(IReadOnlyList<Guid> identities, CancellationToken token, MediaType? mediaClass = null) =>
        DataReadSnapshot.RunAsync(context, () => ReadCoreAsync(identities, token, mediaClass), token);

    private async Task<IReadOnlyList<MediaLibraryCard>> ReadCoreAsync(IReadOnlyList<Guid> identities, CancellationToken token, MediaType? mediaClass)
    {
        if (identities.Count == 0) return [];
        var result = new Dictionary<Guid, MediaLibraryCard>();
        foreach (var ids in identities.Distinct().Chunk(400))
        {
            var cards = await context.MediaItems.IgnoreAutoIncludes().AsNoTracking().Where(item => ids.Contains(item.Id))
                .Select(item => new MediaLibraryCard
                {
                    Id = item.Id, Revision = item.Revision, Name = item.Name,
                    PrimaryCategory = item.PrimaryCategory, ContentForm = item.ContentForm,
                    Kind = EF.Property<MediaItemKind>(item, "ItemKind"), Overview = item.Overview,
                    ProductionYear = item.ProductionYear, DateCreated = item.DateCreated, DateLastRefreshed = item.DateLastRefreshed,
                    IdentificationStatus = item.IdentificationStatus, MetadataStatus = item.MetadataStatus,
                    OrganizationStatus = item.OrganizationStatus,
                    ParentId = item.Membership == null ? null : (Guid?)item.Membership.ParentId,
                    DiscNumber = item.ParentIndexNumber,
                    IndexNumber = item.IndexNumber, ParentIndexNumber = item.ParentIndexNumber,
                    EpisodeNumberText = item is TvEpisode ? ((TvEpisode)item).EpisodeNumberText : null,
                    EpisodeType = item is TvEpisode ? ((TvEpisode)item).EpisodeType : null,
                    AirsBeforeSeasonNumber = item is TvEpisode ? ((TvEpisode)item).AirsBeforeSeasonNumber : null,
                    AirsBeforeEpisodeNumber = item is TvEpisode ? ((TvEpisode)item).AirsBeforeEpisodeNumber : null,
                    AirsAfterSeasonNumber = item is TvEpisode ? ((TvEpisode)item).AirsAfterSeasonNumber : null,
                    AirsAfterEpisodeNumber = item is TvEpisode ? ((TvEpisode)item).AirsAfterEpisodeNumber : null,
                    TrackNumber = item is Music ? ((Music)item).TrackNumber : null,
                    Album = item is Audio ? ((Audio)item).AlbumTitle : null,
                    AirDate = item is RadioEpisode ? ((RadioEpisode)item).AirDate : null
                }).ToDictionaryAsync(item => item.Id, token);
            await LoadFilesAsync(cards, ids, token, mediaClass);
            await LoadIdentityAsync(cards, ids, token);
            await LoadImagesAsync(cards, ids, token);
            foreach (var pair in cards) result.Add(pair.Key, pair.Value);
        }
        return identities.Where(result.ContainsKey).Select(id => result[id]).ToArray();
    }

    private async Task LoadFilesAsync(Dictionary<Guid, MediaLibraryCard> cards, Guid[] ids, CancellationToken token, MediaType? mediaClass)
    {
        var parts = await context.Set<VersionPart>().IgnoreAutoIncludes().AsNoTracking()
            .Where(part => ids.Contains(part.Version.ItemId) && (mediaClass == null || part.Version.MediaClass == mediaClass))
            .Select(part => new
            {
                ItemId = part.Version.ItemId, part.Version.MediaClass, part.VersionId, part.Version.IsDefault, PartId = part.Id, part.FileId, part.SortOrder,
                ResumePartId = part.Version.UserState == null ? null : (Guid?)part.Version.UserState.PartId,
                Position = part.Version.UserState == null ? null : part.Version.UserState.PlaybackPositionTicks
            }).ToListAsync(token);
        var selected = parts.GroupBy(part => part.ItemId).ToDictionary(group => group.Key, group =>
        {
            var ordered = group.OrderByDescending(part => part.IsDefault).ThenBy(part => part.VersionId)
                .ThenBy(part => part.SortOrder).ThenBy(part => part.PartId).ToArray();
            return ordered.FirstOrDefault(part => part.IsDefault && part.Position > 0 && part.ResumePartId == part.PartId)
                ?? ordered[0];
        });
        var files = new Dictionary<Guid, MediaCardFile>();
        foreach (var fileIds in selected.Values.Select(part => part.FileId).Distinct().Chunk(400))
        {
            var batch = await context.MediaFiles.IgnoreAutoIncludes().AsNoTracking().Where(file => fileIds.Contains(file.Id))
                .Select(file => new MediaCardFile
                {
                    Id = file.Id, StorageRootPath = file.StorageRoot.Path, RelativePath = file.RelativePath,
                    Container = file.Container, FileSize = file.FileSize, LastProbeAt = file.LastProbeAt,
                    FileModifiedAt = file.FileModifiedAt, Availability = file.Availability,
                    RootId = file.Discovery == null ? null : file.Discovery.RootId
                }).ToDictionaryAsync(file => file.Id, token);
            var streams = await context.Set<MediaStreamInfo>().IgnoreAutoIncludes().AsNoTracking()
                .Where(stream => fileIds.Contains(stream.MediaFileId)).OrderBy(stream => stream.StreamIndex)
                .Select(stream => new MediaCardStream
                {
                    FileId = stream.MediaFileId, Type = EF.Property<MediaStreamType>(stream, "StreamType"), StreamIndex = stream.StreamIndex,
                    DurationSeconds = stream.Duration, Codec = stream.Codec, Language = stream.Language,
                    BitRate = stream.BitRate, IsDefault = stream.IsDefault, IsForced = stream.IsForced, Title = stream.Title,
                    Width = stream is VideoStreamInfo ? ((VideoStreamInfo)stream).Width : null,
                    Height = stream is VideoStreamInfo ? ((VideoStreamInfo)stream).Height : null,
                    FrameRate = stream is VideoStreamInfo ? ((VideoStreamInfo)stream).FrameRate : null,
                    CodecProfile = stream is VideoStreamInfo ? ((VideoStreamInfo)stream).CodecProfile : null,
                    PixelFormat = stream is VideoStreamInfo ? ((VideoStreamInfo)stream).PixelFormat : null,
                    Rotation = stream is VideoStreamInfo ? ((VideoStreamInfo)stream).Rotation : null,
                    Channels = stream is AudioStreamInfo ? ((AudioStreamInfo)stream).Channels : null,
                    ChannelLayout = stream is AudioStreamInfo ? ((AudioStreamInfo)stream).ChannelLayout : null,
                    SampleRate = stream is AudioStreamInfo ? ((AudioStreamInfo)stream).SampleRate : null,
                    BitDepth = stream is AudioStreamInfo ? ((AudioStreamInfo)stream).BitDepth : null
                }).ToListAsync(token);
            var attachments = await context.FileAttachments.IgnoreAutoIncludes().AsNoTracking()
                .Where(link => fileIds.Contains(link.OwnerFileId) && (link.AttachmentFile.Availability == MediaFileAvailability.Available ||
                    link.AttachmentFile.Availability == MediaFileAvailability.Unmanaged))
                .OrderBy(link => link.SortOrder).ThenBy(link => link.Id)
                .Select(link => new
                {
                    Id = link.AttachmentFileId, LinkId = link.Id, link.OwnerFileId, link.Role,
                    Root = link.AttachmentFile.StorageRoot.Path, link.AttachmentFile.RelativePath,
                    link.AttachmentFile.FileSize, link.AttachmentFile.FileModifiedAt, link.AttachmentFile.Availability
                }).ToListAsync(token);
            var streamsByFile = streams.ToLookup(stream => stream.FileId);
            var attachmentsByFile = attachments.ToLookup(link => link.OwnerFileId);
            foreach (var file in batch.Values)
            {
                file.Streams = streamsByFile[file.Id].ToArray();
                file.Attachments = attachmentsByFile[file.Id].Select(link => new MediaFileAttachment
                {
                    Id = link.Id, AttachmentLinkId = link.LinkId, OwnerFileId = link.OwnerFileId, Role = link.Role,
                    Path = Path.Combine(link.Root, link.RelativePath), FileSize = link.FileSize,
                    FileModifiedAt = link.FileModifiedAt, Availability = link.Availability
                }).ToArray();
                files.Add(file.Id, file);
            }
        }
        foreach (var card in cards.Values)
            if (selected.TryGetValue(card.Id, out var part))
            {
                card.VersionId = part.VersionId; card.VersionPartId = part.PartId; card.MediaClass = part.MediaClass;
                card.PrimaryFile = files.GetValueOrDefault(part.FileId);
                card.PlaybackPositionTicks = part.ResumePartId == part.PartId ? part.Position : null;
            }
        var imageIds = cards.Values.Where(card => card.Kind is >= MediaItemKind.Image and < MediaItemKind.Document)
            .Select(card => card.PrimaryFile?.Id).OfType<Guid>().Distinct().ToArray();
        if (imageIds.Length > 0)
        {
            var dimensions = await context.ImageInfos.AsNoTracking().Where(info => imageIds.Contains(info.MediaFileId))
                .OrderBy(info => info.Id).Select(info => new { info.MediaFileId, info.Width, info.Height }).ToListAsync(token);
            foreach (var info in dimensions.DistinctBy(info => info.MediaFileId))
                if (files.TryGetValue(info.MediaFileId, out var file)) { file.ImageWidth = info.Width; file.ImageHeight = info.Height; }
        }
    }

    private async Task LoadIdentityAsync(Dictionary<Guid, MediaLibraryCard> cards, Guid[] ids, CancellationToken token)
    {
        var parents = cards.Values.Where(card => card.Kind == MediaItemKind.TvEpisode && card.ParentId != null)
            .Select(card => card.ParentId!.Value).Distinct().ToArray();
        if (parents.Length > 0)
        {
            var kinds = await context.MediaItems.IgnoreAutoIncludes().AsNoTracking().Where(item => parents.Contains(item.Id))
                .Select(item => new { item.Id, Kind = EF.Property<MediaItemKind>(item, "ItemKind") }).ToDictionaryAsync(item => item.Id, token);
            foreach (var card in cards.Values)
                if (card.ParentId is { } parent && kinds.TryGetValue(parent, out var value)) card.ParentKind = value.Kind;
        }
        var json = System.Text.Json.JsonSerializer.Serialize(ids.Select(id => id.ToString().ToUpperInvariant()));
        var ancestry = await context.Set<MediaRoot>().FromSqlInterpolated($"""
            WITH RECURSIVE ancestors(ItemId, AncestorId) AS (
                SELECT ChildId, ParentId FROM MediaMembership WHERE ChildId IN (SELECT value FROM json_each({json}))
                UNION SELECT a.ItemId, p.ParentId FROM ancestors a JOIN MediaMembership p ON p.ChildId = a.AncestorId
            )
            SELECT a.ItemId, r.Id AS RootId, r.ItemKind AS Kind, r.Name
            FROM ancestors a JOIN MediaItems r ON r.Id = a.AncestorId
            WHERE NOT EXISTS (SELECT 1 FROM MediaMembership m WHERE m.ChildId = r.Id)
            """).Select(root => new { root.ItemId, root.RootId, root.Kind, root.Name }).ToDictionaryAsync(root => root.ItemId, token);
        var libraries = await context.LibraryMemberships.AsNoTracking().Where(link => ids.Contains(link.ItemId))
            .Select(link => new { link.ItemId, link.LibraryId }).ToListAsync(token);
        var credits = await context.Set<ItemPerson>().IgnoreAutoIncludes().AsNoTracking().Where(link => ids.Contains(link.ItemId) &&
            link.Role == (EF.Property<MediaItemKind>(link.Item, "ItemKind") == MediaItemKind.MusicAlbum ? RoleKind.AlbumArtist :
                EF.Property<MediaItemKind>(link.Item, "ItemKind") == MediaItemKind.Book ||
                EF.Property<MediaItemKind>(link.Item, "ItemKind") == MediaItemKind.BookSeries ||
                EF.Property<MediaItemKind>(link.Item, "ItemKind") == MediaItemKind.AudioBook ||
                EF.Property<MediaItemKind>(link.Item, "ItemKind") == MediaItemKind.AudioBookSeries ? RoleKind.Author : RoleKind.Artist))
            .Select(link => new { link.ItemId, link.PersonId, link.Person.Name, link.Role, link.CreditedAs, link.RoleName,
                link.GroupOrder, link.SortOrder }).ToListAsync(token);
        var librariesByItem = libraries.ToLookup(link => link.ItemId);
        var creditsByItem = credits.ToLookup(link => link.ItemId);
        foreach (var card in cards.Values)
        {
            if (ancestry.TryGetValue(card.Id, out var root))
            { card.RootAncestorId = root.RootId; card.RootAncestorKind = root.Kind; card.RootAncestorName = root.Name; }
            card.LibraryIds = librariesByItem[card.Id].Select(link => link.LibraryId).Order().ToArray();
            card.Credits = creditsByItem[card.Id].Select(link => new MediaCardCredit(link.PersonId, link.Name, link.Role,
                link.CreditedAs, link.RoleName, link.GroupOrder, link.SortOrder)).ToArray();
        }
    }

    private async Task LoadImagesAsync(Dictionary<Guid, MediaLibraryCard> cards, Guid[] ids, CancellationToken token)
    {
        var artwork = await context.Set<MediaArtwork>().IgnoreAutoIncludes().AsNoTracking()
            .Where(image => ids.Contains(image.ItemId) && image.ImageType != LinkedImageType.Logo &&
                !image.Item.Artwork.Any(candidate => candidate.ImageType == image.ImageType &&
                    (candidate.IsUserSelected && !image.IsUserSelected || candidate.IsUserSelected == image.IsUserSelected &&
                        (candidate.ImageIndex < image.ImageIndex || candidate.ImageIndex == image.ImageIndex && candidate.Id.CompareTo(image.Id) < 0))))
            .Select(image => new { image.ItemId, image.Id, image.ImageType, image.ImageIndex, image.Asset.RelativePath }).ToListAsync(token);
        var thumbnails = await context.LinkedImages.IgnoreAutoIncludes().AsNoTracking()
            .Where(image => image.ItemId != null && ids.Contains(image.ItemId.Value) && image.ImageType == LinkedImageType.Thumb &&
                image.MediaFileId != null && !image.Item!.Images.Any(candidate => candidate.ImageType == LinkedImageType.Thumb &&
                    candidate.MediaFileId != null && (candidate.ImageIndex < image.ImageIndex ||
                        candidate.ImageIndex == image.ImageIndex && candidate.Id.CompareTo(image.Id) < 0)))
            .Select(image => new { image.ItemId, Root = image.MediaFile!.StorageRoot.Path, image.MediaFile.RelativePath }).ToListAsync(token);
        var byItem = artwork.ToLookup(image => image.ItemId);
        var thumbnailByItem = thumbnails.ToDictionary(image => image.ItemId!.Value);
        var assets = new ArtworkAssetStore(context);
        foreach (var card in cards.Values)
        {
            card.Artwork = byItem[card.Id].Select(image => new MediaCardImage(image.Id, image.ImageType, image.ImageIndex,
                assets.ResolvePath(image.RelativePath))).ToArray();
            if (thumbnailByItem.TryGetValue(card.Id, out var image)) card.DerivedThumbnailPath = Path.Combine(image.Root, image.RelativePath);
        }
    }
}
