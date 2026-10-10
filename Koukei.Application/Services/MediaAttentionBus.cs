using Koukei.Application.Models;
using Koukei.Data;
using Koukei.Data.Enums;
using Koukei.Data.Services;
using Microsoft.EntityFrameworkCore;
using BusConfidence = Koukei.Application.Models.MediaOrganizationConfidence;
using DataConfidence = Koukei.Data.Enums.MediaOrganizationConfidence;

namespace Koukei.Application.Services;

internal sealed class MediaAttentionBus(
    MediaFileService mediaFiles,
    MediaOrganizationService organization,
    MediaContentChangeNotifier changes, KoukeiDbContext context) : IMediaAttentionBus
{


    public async Task<MediaAttentionSummary> GetSummaryAsync(
        MediaAttentionQuery? query = null,
        CancellationToken cancellationToken = default)
    {
        query ??= new MediaAttentionQuery();
        var files = query.Group is MediaAttentionGroup.All or MediaAttentionGroup.Files
            ? await mediaFiles.CountAttentionAsync(query.SearchText, cancellationToken) : 0;
        var organized = query.Group is MediaAttentionGroup.All or MediaAttentionGroup.Organization
            ? await organization.CountAttentionAsync(query.SearchText, cancellationToken) : 0;
        return new()
        {
            TotalCount = files + organized,
            GroupCounts = new Dictionary<MediaAttentionGroup, int>
            {
                [MediaAttentionGroup.All] = files + organized,
                [MediaAttentionGroup.Files] = files,
                [MediaAttentionGroup.Organization] = organized
            }
        };
    }
    public async Task<Koukei.Application.Models.PagedResult<MediaAttentionItem>> SearchAsync(
        MediaAttentionQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (!Enum.IsDefined(query.Group) || query.Take is <= 0 or > 500) throw new ArgumentOutOfRangeException(nameof(query));
        var cursor = MediaAttentionCursor.Read(query);
        var rows = new List<MediaAttentionItem>();
        var fileCount = 0; var organizationCount = 0;
        if (query.Group is MediaAttentionGroup.All or MediaAttentionGroup.Files)
        {
            var page = await mediaFiles.SearchAttentionAsync(query.SearchText, query.Take + 1, cancellationToken,
                cursor?.Anchor, cursor?.Files);
            fileCount = page.TotalCount;
            await AppendFilesAsync(page.Items, rows, cancellationToken);
        }
        if (query.Group is MediaAttentionGroup.All or MediaAttentionGroup.Organization)
        {
            var page = await organization.SearchAttentionAsync(query.SearchText, query.Take + 1, cancellationToken,
                cursor?.Anchor, cursor?.Organization);
            organizationCount = page.TotalCount;
            AppendOrganizationItems(page.Items, rows);
        }
        var ordered = rows.OrderByDescending(item => item.DateCreated)
            .ThenBy(item => SqliteSearchIndex.Normalize(item.Title), MediaAttentionCursor.NameComparer)
            .ThenBy(item => item.Group).ThenBy(item => item.MediaFileId ?? item.MediaItemId).ToArray();
        var items = ordered.Take(query.Take).ToArray();
        return new()
        {
            Items = items, TotalCount = checked(fileCount + organizationCount), Skip = cursor?.Offset ?? 0, Take = query.Take,
            NextCursor = ordered.Length > query.Take
                ? MediaAttentionCursor.Create(query, items[^1], fileCount, organizationCount, checked((cursor?.Offset ?? 0) + items.Length)) : null
        };
    }
    public async Task RetryProbeAsync(
        IReadOnlyCollection<Guid> mediaFileIds,
        CancellationToken cancellationToken = default)
    {
        var ownsCommit = context.Database.CurrentTransaction is null;
        var changed = await mediaFiles.RetryProbesAsync(ValidateIds(mediaFileIds), cancellationToken);
        if (ownsCommit && changed) changes.Publish();
    }

    public async Task ExcludeFilesAsync(
        IReadOnlyCollection<Guid> mediaFileIds,
        CancellationToken cancellationToken = default)
    {
        var ownsCommit = context.Database.CurrentTransaction is null;
        var changed = await mediaFiles.SetAvailabilityAsync(ValidateIds(mediaFileIds), MediaFileAvailability.Excluded, cancellationToken);
        if (ownsCommit && changed) changes.Publish();
    }

    public async Task RestoreFilesAsync(
        IReadOnlyCollection<Guid> mediaFileIds,
        CancellationToken cancellationToken = default)
    {
        var ids = ValidateIds(mediaFileIds);
        var ownsCommit = context.Database.CurrentTransaction is null;
        var files = await context.MediaFiles.AsNoTracking().Include(file => file.StorageRoot)
            .Where(file => ids.Contains(file.Id)).ToListAsync(cancellationToken);
        var present = files.Where(file => File.Exists(file.Path)).Select(file => file.Id).ToArray();
        var absent = files.Select(file => file.Id).Except(present).ToArray();
        var changed = present.Length > 0 && await mediaFiles.SetAvailabilityAsync(present, MediaFileAvailability.Available, cancellationToken);
        changed |= absent.Length > 0 && await mediaFiles.SetAvailabilityAsync(absent, MediaFileAvailability.Missing, cancellationToken);
        if (ownsCommit && changed) changes.Publish();
    }

    private async Task AppendFilesAsync(IReadOnlyList<Koukei.Data.Dtos.MediaFileAttentionItem> files,
        ICollection<MediaAttentionItem> target, CancellationToken cancellationToken)
    {
        var ownership = await mediaFiles.GetOwnershipAsync(files.Select(file => file.Id).ToArray(), cancellationToken);
        foreach (var file in files)
        {
            target.Add(new MediaAttentionItem
            {
                Kind = file.ProbeStatus switch
                {
                    Koukei.Data.Enums.MediaFileProbeStatus.Failed => MediaAttentionKind.ProbeFailed,
                    Koukei.Data.Enums.MediaFileProbeStatus.Unsupported => MediaAttentionKind.UnsupportedFile,
                    _ => MediaAttentionKind.UnidentifiedFile
                },
                Group = MediaAttentionGroup.Files,
                MediaFileId = file.Id,
                MediaItemId = ownership[file.Id].UniqueMediaItemId,
                Title = file.FileName,
                Path = file.Path,
                Message = file.ProbeError,
                ReasonCode = file.ProbeErrorCode ?? (file.ProbeStatus switch
                {
                    Koukei.Data.Enums.MediaFileProbeStatus.Failed => "probe.failed",
                    Koukei.Data.Enums.MediaFileProbeStatus.Unsupported => "probe.unsupported",
                    _ => "file.unidentified"
                }),
                EvidenceJson = file.ProbeEvidenceJson ?? "{}",
                DateCreated = file.LastProbeAt ?? file.DateDiscovered
            });
        }
    }

    private static void AppendOrganizationItems(
        IReadOnlyList<Koukei.Data.Dtos.MediaOrganizationAttentionItem> items, ICollection<MediaAttentionItem> target)
    {
            foreach (var item in items)
            {
                var confidence = item.Confidence;
                var kind = confidence == DataConfidence.Conflict
                    ? MediaAttentionKind.ConflictingSuggestion
                    : confidence == DataConfidence.Low
                        ? MediaAttentionKind.LowConfidenceSuggestion
                        : item.ItemKind is MediaItemKind.Audio or MediaItemKind.Video
                            ? MediaAttentionKind.UnconfirmedCategory
                            : MediaAttentionKind.IncompleteStructure;
                target.Add(new MediaAttentionItem
                {
                    Kind = kind,
                    Group = MediaAttentionGroup.Organization,
                    MediaItemId = item.ItemId,
                    Title = item.Name,
                    Path = item.Path,
                    Message = item.Reason,
                    ReasonCode = item.ReasonCode ?? "organization.incomplete_structure",
                    EvidenceJson = item.EvidenceJson ?? "{}",
                    Confidence = (BusConfidence)(int)confidence,
                    DateCreated = item.DateLastSaved ?? DateTimeOffset.MinValue
                });
            }
    }

    private static IReadOnlyCollection<Guid> ValidateIds(IReadOnlyCollection<Guid> ids)
    {
        ArgumentNullException.ThrowIfNull(ids);
        if (ids.Count == 0 || ids.Any(id => id == Guid.Empty) || ids.Distinct().Count() != ids.Count)
        {
            throw new ArgumentException("Distinct, non-empty file ids are required.", nameof(ids));
        }
        return ids;
    }
}
