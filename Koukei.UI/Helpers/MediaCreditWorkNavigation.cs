using System;
using Koukei.Application.Models;

namespace Koukei.UI.Helpers;

public enum CreditWorkPageKind { Media, Video, Collection }

public sealed record MediaCreditWorkTarget(Guid Id, CreditWorkPageKind Page, MediaLibraryItemKind Family, MediaLibraryCategory Category, MediaCollectionKind CollectionKind);

/// <summary>Platform-independent destination policy shared by browsing and navigation tests.</summary>
public static class MediaCreditWorkNavigation
{
    public static MediaCreditWorkTarget? Resolve(MediaCreditWork work)
    {
        if (!work.CanOpenDetails || work.Id == Guid.Empty || work.Family is not (MediaCreditWorkFamily.Audio or MediaCreditWorkFamily.Video)) return null;
        var page = work.CollectionKind switch
        {
            MediaCollectionKind.MovieSeries or MediaCollectionKind.TvSeries or MediaCollectionKind.TvSeason => CreditWorkPageKind.Media,
            not MediaCollectionKind.Unknown => CreditWorkPageKind.Collection,
            _ => work.Category is MediaLibraryCategory.TvEpisode or MediaLibraryCategory.OtherVideo or MediaLibraryCategory.VideoRecording
                ? CreditWorkPageKind.Video : CreditWorkPageKind.Media
        };
        return new(work.Id, page, work.Family == MediaCreditWorkFamily.Audio ? MediaLibraryItemKind.Audio : MediaLibraryItemKind.Video, work.Category, work.CollectionKind);
    }
}
