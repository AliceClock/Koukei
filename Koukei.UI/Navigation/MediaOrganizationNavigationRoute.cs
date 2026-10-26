using Koukei.Application.Models;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Koukei.UI.Navigation;

/// <summary>
/// Carries preselected media and a preferred structural target into the shared
/// organization workbench.
/// </summary>
public sealed record MediaOrganizationNavigationRoute
{
    public MediaOrganizationNavigationRoute(
        MediaLibraryItemKind? family = null,
        MediaLibraryCategory? category = null,
        IReadOnlyCollection<Guid>? itemIds = null,
        Guid? preferredCollectionId = null,
        Guid? preferredSeasonId = null)
    {
        if (family is not null and not MediaLibraryItemKind.Audio and not MediaLibraryItemKind.Video)
        {
            throw new ArgumentOutOfRangeException(nameof(family));
        }

        if (category is { } concreteCategory && concreteCategory != MediaLibraryCategory.Unknown)
        {
            var categoryFamily = concreteCategory < MediaLibraryCategory.OtherVideo
                ? MediaLibraryItemKind.Audio
                : MediaLibraryItemKind.Video;
            if (family is { } requestedFamily && requestedFamily != categoryFamily)
            {
                throw new ArgumentException(
                    "The organization category must belong to the selected media family.",
                    nameof(category));
            }

            family ??= categoryFamily;
        }

        if (preferredCollectionId == Guid.Empty || preferredSeasonId == Guid.Empty)
        {
            throw new ArgumentException(
                "Preferred structure IDs must be non-empty when supplied.");
        }

        if (preferredSeasonId is not null && preferredCollectionId is null)
        {
            throw new ArgumentException(
                "A preferred season requires its parent series.",
                nameof(preferredSeasonId));
        }

        var normalizedItemIds = (itemIds ?? [])
            .Where(static id => id != Guid.Empty)
            .Distinct()
            .ToArray();
        if (itemIds is not null && normalizedItemIds.Length != itemIds.Count)
        {
            throw new ArgumentException(
                "Preselected media IDs must be distinct and non-empty.",
                nameof(itemIds));
        }

        Family = family;
        Category = category;
        ItemIds = normalizedItemIds;
        PreferredCollectionId = preferredCollectionId;
        PreferredSeasonId = preferredSeasonId;
    }

    public MediaLibraryItemKind? Family { get; }

    public MediaLibraryCategory? Category { get; }

    public IReadOnlyList<Guid> ItemIds { get; }

    public Guid? PreferredCollectionId { get; }

    public Guid? PreferredSeasonId { get; }

    /// <summary>Set when the page manages the add window's preview library instead of the media library.</summary>
    internal Koukei.UI.Services.MediaPreviewSession? Preview { get; init; }

    /// <summary>Opens on the 需处理 view: the items that still need attention.</summary>
    public bool OnlyAttention { get; init; }
    public string? PrimaryCategory { get; init; }
    public string? ContentForm { get; init; }

    public bool IsGlobalInbox => PrimaryCategory is null && ContentForm is null && Family is null &&
        Category is null &&
        ItemIds.Count == 0 &&
        PreferredCollectionId is null &&
        !OnlyAttention;

    public static MediaOrganizationNavigationRoute Inbox { get; } = new();
}
