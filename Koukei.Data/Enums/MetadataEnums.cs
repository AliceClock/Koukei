namespace Koukei.Data.Enums;

/// <summary>
/// Stable semantic fields that can be sourced and locked independently.
/// </summary>
public enum MetadataField
{
    Name = 0,
    SortName = 1,
    OriginalTitle = 2,
    Overview = 3,
    ProductionYear = 4,
    PremiereDate = 5,
    ReleaseDate = 6,
    IndexNumber = 7,
    ParentIndexNumber = 8,
    Genres = 9,
    Tags = 10,
    People = 11,
    Studios = 12,
    Ratings = 13,
    Images = 14,
    Artist = 15,
    Album = 16,
    ExternalIds = 17,
    Tagline = 18,
    OfficialRating = 19,
    EpisodeNumberText,
    EpisodeType,
    AirsBeforeSeasonNumber,
    AirsBeforeEpisodeNumber,
    AirsAfterSeasonNumber,
    AirsAfterEpisodeNumber
}

public enum MetadataSourceKind
{
    User = 0,
    LocalNfo = 1,
    EmbeddedTag = 2,
    LocalFile = 3,
    RemoteProvider = 4,
    FileName = 5
}

public enum MetadataImageSourceKind
{
    Unknown = 0,
    User = 1,
    LocalFile = 2,
    LocalNfo = 3,
    EmbeddedTag = 4,
    RemoteProvider = 5
}

public enum MetadataRefreshTrigger
{
    Manual = 0,
    Import = 1,
    Startup = 2,
    Scheduled = 3
}

public enum MetadataRefreshMode
{
    FillMissing = 0,
    UpdateIdentified = 1,
    ReidentifyAndReplace = 2
}

public enum MetadataRefreshJobStatus
{
    Pending = 0,
    Running = 1,
    Completed = 2,
    CompletedWithErrors = 3,
    Failed = 4,
    Canceled = 5,
    Interrupted = 6
}

public enum MetadataRefreshItemStatus
{
    Pending = 0,
    Searching = 1,
    AwaitingConfirmation = 2,
    Applying = 3,
    Completed = 4,
    Skipped = 5,
    Failed = 6,
    Canceled = 7
}

public enum MetadataAutoMatchMode
{
    ManualOnly = 0,
    ExactIdentifierOnly = 1,
    HighConfidence = 2
}

public enum MetadataImageRefreshPolicy
{
    KeepExisting = 0,
    FillMissing = 1,
    ReplaceSelectedTypes = 2
}
