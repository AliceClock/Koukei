using Koukei.Application.Models;
using Koukei.Metadata.Local;
using Core = Koukei.Metadata.Models;
using Koukei.Data.Services;
using DataDtos = Koukei.Data.Dtos;
using DataEnums = Koukei.Data.Enums;

namespace Koukei.Application.Services;

internal sealed class MediaImportBus(MediaImportService imports, MediaContentChangeNotifier changes) : IMediaImportBus
{
    public async Task<MediaImportPreflight> PreflightAsync(
        MediaImportPreflightRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var matches = await imports.PreflightPathsAsync(request.Paths, cancellationToken, request.LibraryId);
        return new MediaImportPreflight
        {
            Matches = matches.Select(match => new MediaImportPathMatch
            {
                Path = match.Path,
                MediaFileId = match.MediaFileId,
                MediaItemId = match.MediaItemId,
                Role = (MediaFileRole)(int)match.Role
            }).ToArray()
        };
    }

    private static DataDtos.MediaProbeRequest CreateProbe(MediaImportCommitRequest request) =>
        MediaBusMapper.ToDataProbe(new MediaImportRequest
        {
            Media = new MediaItemDraft { Name = request.Title, Kind = request.DetectedKind,
                Category = request.Category, Artist = request.Artist, Album = request.Album },
            File = request.File
        }, genericEntry: request.RelatedOwnerItemId is null);

    public async Task<MediaImportTargetSnapshot> ReadTargetSnapshotAsync(
        MediaImportCommitRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var snapshot = await imports.ReadTargetSnapshotAsync(new()
        {
            Probe = CreateProbe(request), LibraryId = request.LibraryId, PlaylistId = request.PlaylistId,
            ExistingAlbumId = request.ExistingAlbumId, NewAlbumDraftId = request.NewAlbumDraftId,
            ExistingCollectionId = request.ExistingCollectionId, NewCollectionDraftId = request.NewCollectionDraftId,
            ExistingMediaItemId = request.ExistingMediaItemId, RelatedOwnerItemId = request.RelatedOwnerItemId,
            ParentIndexNumber = request.ParentIndexNumber,
            EpisodeNumberText = request.EpisodeNumberText,
            EpisodeType = request.EpisodeType,
            AirsBeforeSeasonNumber = request.AirsBeforeSeasonNumber,
            AirsBeforeEpisodeNumber = request.AirsBeforeEpisodeNumber,
            AirsAfterSeasonNumber = request.AirsAfterSeasonNumber,
            AirsAfterEpisodeNumber = request.AirsAfterEpisodeNumber, ExistingSeasonId = request.ExistingSeasonId
        }, cancellationToken);
        return new()
        {
            Media = snapshot.Media.Select(x => new MediaImportTargetRevision(x.Id, x.Revision, x.Kind,
                MediaBusMapper.ToCategory((DataEnums.MediaItemKind)x.Kind), x.ParentId,
                x.Kind != 0 && Enum.IsDefined(typeof(MediaCollectionKind), x.Kind) ? (MediaCollectionKind)x.Kind : null)).ToArray(),
            Libraries = snapshot.Libraries.Select(x => new MediaImportLibraryRevision(x.Id, x.Revision)).ToArray(),
            MissingExplicitMediaIds = snapshot.MissingExplicitMediaIds,
            InventoryFingerprint = snapshot.InventoryFingerprint,
            LibraryRevision = snapshot.LibraryRevision, PlaylistRevision = snapshot.PlaylistRevision
        };
    }

    public async Task<MediaImportCommitResult> CommitAsync(
        MediaImportCommitRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var probe = CreateProbe(request);
        var localWarnings = new List<MediaImportIssue>();
        async Task<DataDtos.MetadataValue<IReadOnlyList<DataDtos.MetadataPersonValue>>> ReadPeople(Core.MetadataMediaKind kind)
        {
            try
            {
                var local = await new NfoMetadataProvider().ReadAsync(new(Guid.Empty, kind, request.Title, Path: request.File.Path), cancellationToken);
                if (local.Warning is { } warning) localWarnings.Add(new() { Code = warning, Path = request.File.Path, Message = warning });
                if (local.Value?[Core.MetadataField.People] is { IsProvided: true } people)
                    return DataDtos.MetadataValue<IReadOnlyList<DataDtos.MetadataPersonValue>>.From(
                        (people.Get<IReadOnlyList<Core.MetadataPerson>>() ?? []).Select(MetadataBusMapper.ToDataPerson).ToArray());
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Xml.XmlException)
            {
                localWarnings.Add(new() { Code = "CreditAssociation_NfoInvalid", Path = request.File.Path, Message = "CreditAssociation_NfoInvalid" });
            }
            return default;
        }
        var people = await ReadPeople(MetadataBusMapper.ToCoreKind(probe.Media!.Kind));
        var albumPeople = request.NewAlbumDraftId is not null && probe.Media.Kind == DataEnums.MediaItemKind.Music
            ? await ReadPeople(Core.MetadataMediaKind.MusicAlbum) : default;
        var ownsCommit = !imports.HasTransaction;
        var result = await imports.CommitDirectAsync(new DataDtos.DirectMediaImportRequest
        {
            IsPrimaryCategoryFromMetadata = request.IsPrimaryCategoryFromMetadata, PrimaryCategory = request.PrimaryCategory, ContentForm = request.ContentForm, RequiredPrimaryCategory = request.RequiredPrimaryCategory,
            ExpectedTargets = request.ExpectedTargets is { } targets ? new DataDtos.DirectMediaImportTargetSnapshot
            {
                Media = targets.Media.Select(x => new DataDtos.DirectMediaImportTargetRevision(x.Id, x.Revision,
                    x.TypeCode, x.ParentId)).ToArray(),
                Libraries = targets.Libraries.Select(x => new DataDtos.DirectMediaImportLibraryRevision(x.Id, x.Revision)).ToArray(),
                MissingExplicitMediaIds = targets.MissingExplicitMediaIds,
                InventoryFingerprint = targets.InventoryFingerprint,
                LibraryRevision = targets.LibraryRevision, PlaylistRevision = targets.PlaylistRevision
            } : null,
            LibraryId = request.LibraryId,
            ExpectedLibraryRevision = request.ExpectedLibraryRevision,
            ExpectedItemRevision = request.ExpectedItemRevision,
            Probe = probe,
            People = people, AlbumPeople = albumPeople,
            ExistingAlbumId = request.ExistingAlbumId,
            NewAlbumDraftId = request.NewAlbumDraftId,
            NewAlbumName = request.NewAlbumName,
            NewAlbumArtist = request.NewAlbumArtist, NewAlbumYear = request.NewAlbumYear,
            CollectionName = request.CollectionName,
            ExistingCollectionId = request.ExistingCollectionId,
            NewCollectionDraftId = request.NewCollectionDraftId,
            SeasonName = request.SeasonName,
            ExistingSeasonId = request.ExistingSeasonId,
            ProductionYear = request.ProductionYear,
            IndexNumber = request.IndexNumber,
            ParentIndexNumber = request.ParentIndexNumber,
            EpisodeNumberText = request.EpisodeNumberText,
            EpisodeType = request.EpisodeType,
            AirsBeforeSeasonNumber = request.AirsBeforeSeasonNumber,
            AirsBeforeEpisodeNumber = request.AirsBeforeEpisodeNumber,
            AirsAfterSeasonNumber = request.AirsAfterSeasonNumber,
            AirsAfterEpisodeNumber = request.AirsAfterEpisodeNumber,
            PlaylistId = request.PlaylistId,
            ExpectedPlaylistRevision = request.ExpectedPlaylistRevision,
            DuplicateResolution = (DataEnums.MediaImportDuplicateResolution)(int)request.DuplicateResolution,
            ExistingMediaItemId = request.ExistingMediaItemId,
            VersionLabel = request.VersionLabel,
            VersionDraftId = request.VersionDraftId,
            EditionName = request.EditionName,
            PartIndex = request.PartIndex,
            RelatedOwnerItemId = request.RelatedOwnerItemId,
            ExpectedRelatedOwnerRevision = request.ExpectedRelatedOwnerRevision,
            RelatedVideoKind = request.RelatedVideoKind is { } relatedKind
                ? (DataEnums.MediaRelatedVideoKind)(int)relatedKind
                : null
        }, cancellationToken);
        if (ownsCommit && result.HasChanges) changes.Publish();
        return new MediaImportCommitResult
        {
            HasChanges = result.HasChanges,
            Status = (MediaImportCommitStatus)(int)result.Status,
            MediaItemId = result.MediaItemId,
            Warnings = result.Warnings.Select(warning => new MediaImportIssue
            {
                Code = warning.Code,
                Path = warning.Path,
                Message = warning.Message
            }).Concat(localWarnings).ToArray(),
            ErrorCode = result.ErrorCode,
            ErrorMessage = result.ErrorMessage
        };
    }
}
