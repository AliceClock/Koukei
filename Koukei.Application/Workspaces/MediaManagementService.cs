using Koukei.Application.Models;
using Koukei.Application.Services;
using Koukei.Data;
using Microsoft.EntityFrameworkCore;

namespace Koukei.Application.Workspaces;

public sealed record MediaManagementSaveResult(MetadataItemEditor Metadata, MediaOrganizationCommitResult? Organization);

public interface IMediaManagementService
{
    Task<MediaManagementSaveResult> SaveAsync(MetadataEditRequest metadata,
        MediaOrganizationPreviewRequest? grouping, CancellationToken cancellationToken = default);
}

internal sealed class MediaManagementService(KoukeiDbContext context, IMetadataScraperBus metadataBus,
    IMediaOrganizationBus organization, MediaContentChangeNotifier changes) : IMediaManagementService
{
    public async Task<MediaManagementSaveResult> SaveAsync(MetadataEditRequest metadata,
        MediaOrganizationPreviewRequest? grouping, CancellationToken cancellationToken = default)
    {
        if (grouping is not null && grouping.Assignments.Any(a => a.ItemId != metadata.Item.ItemId))
            throw new ArgumentException("A management save must belong to one media item.", nameof(grouping));
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        if (grouping is not null) {
            var initial = await organization.PreviewAsync(grouping, cancellationToken);
            if (initial.Items.Any(item => !item.IsValid)) throw new InvalidOperationException(initial.Items.First(item => !item.IsValid).ConflictMessage ?? "Invalid grouping.");
        }
        var saved = await metadataBus.SaveItemEditorAsync(metadata, cancellationToken);
        MediaOrganizationCommitResult? receipt = null;
        if (grouping is not null && grouping.Assignments.Count > 0)
        {
            var current = await organization.GetItemAsync(saved.ItemId, cancellationToken) ?? throw new InvalidOperationException("The media item no longer exists.");
            grouping = new MediaOrganizationPreviewRequest { DraftTargets = grouping.DraftTargets, Description = grouping.Description,
                Assignments = grouping.Assignments.Select(a => new MediaOrganizationAssignment {
                    ItemId = a.ItemId, ExpectedRevision = current.Revision, ExpectedEvidenceFingerprint = current.EvidenceFingerprint,
                    TargetCategory = a.TargetCategory, CollectionTarget = a.CollectionTarget, SeasonTarget = a.SeasonTarget,
                    IndexNumber = a.IndexNumber, ParentIndexNumber = a.ParentIndexNumber, Resolution = a.Resolution, ResolutionOrigin = a.ResolutionOrigin
                }).ToArray() };
            var preview = await organization.PreviewAsync(grouping, cancellationToken);
            if (preview.Items.Any(item => !item.IsValid))
                throw new InvalidOperationException(preview.Items.First(item => !item.IsValid).ConflictMessage ?? "Invalid grouping.");
            receipt = await organization.CommitAsync(new() { PreviewToken = preview.PreviewToken, PreviewRequest = grouping }, cancellationToken);
            if (receipt.Conflicts.Count > 0) throw new InvalidOperationException(receipt.Conflicts[0].ConflictMessage ?? "Grouping changed during save.");
            saved = await metadataBus.GetItemEditorAsync(saved.ItemId, cancellationToken) ?? saved;
        }
        await transaction.CommitAsync(cancellationToken);
        changes.Publish();
        return new(saved, receipt);
    }
}
