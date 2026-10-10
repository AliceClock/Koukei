namespace Koukei.Application.Models;

public sealed class MediaCreditDirectoryQuery
{
    public bool IncludeUnlinked { get; init; }
    public string? SearchText { get; init; }
    public bool SortByWorkCount { get; init; }
    public SortDirection SortDirection { get; init; } = SortDirection.Ascending;
    public string? Cursor { get; init; }
    public int Take { get; init; } = 60;
}

public enum MediaCreditWorkFamily { Audio, Video, Images, Other }

public enum MediaCreditSection { Albums, Songs, MusicVideos, MovieCollections, Movies, Series, Seasons, Episodes,
    VideoRecordings, OtherVideo, AudioBookSeries, AudioBooks, RadioShows, RadioEpisodes, AudioRecordings, OtherAudio, Images, Other }

public sealed record MediaCreditSectionCount(MediaCreditSection Section, int Count);
public sealed record CreditExternalLink(string Label, string Url);

public sealed class MediaCreditWorksQuery
{
    public string? Cursor { get; init; }
    public string? SearchText { get; init; }
    public MediaCreditWorkFamily? Family { get; init; }
    public MediaCreditSection? Section { get; init; }
    public int Take { get; init; } = 60;
}

public sealed class MediaCreditIdentity
{
    public string? Disambiguation { get; init; }
    public Guid Id { get; init; }
    public string Name { get; init; } = string.Empty;
    public string? ImagePath { get; init; }
    public string? BackgroundPath { get; init; }
    public string? Overview { get; init; }
    public IReadOnlyList<CreditExternalLink> Links { get; init; } = [];
    public int WorkCount { get; init; }
    public IReadOnlyList<MediaCreditRole> Roles { get; init; } = [];
}

public sealed class MediaStudioCredit
{
    public Guid StudioId { get; init; }
    public string Name { get; init; } = string.Empty;
}

public sealed class MediaCreditWork
{
    public Guid Id { get; init; }
    public string Name { get; init; } = string.Empty;
    public int? ProductionYear { get; init; }
    public string? ImagePath { get; init; }
    public MediaCreditWorkFamily Family { get; init; }
    public MediaLibraryCategory Category { get; init; }
    public MediaCollectionKind CollectionKind { get; init; }
    public bool CanOpenDetails { get; init; }
    public IReadOnlyList<MediaCredit> Credits { get; init; } = [];
}
