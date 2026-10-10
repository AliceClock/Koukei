namespace Koukei.Data.Enums;

public enum MediaFileRole
{
    Playable = 0,
    Subtitle = 1,
    Lyrics = 2,
    Metadata = 3,
    Artwork = 4,
    Other = 5
}

public enum MediaFileAvailability
{
    Unmanaged = 0,
    Available = 1,
    Missing = 2,
    Excluded = 3
}

public enum MediaItemAvailability
{
    Unmanaged = 0,
    Available = 1,
    Missing = 2,
    Excluded = 3
}

public enum MediaFileProbeStatus
{
    Unknown = 0,
    Pending = 1,
    Succeeded = 2,
    Failed = 3,
    Unsupported = 4
}

public enum MediaFileAssociationSource
{
    SystemDefault = 0,
    Scan = 1,
    ExternalId = 2,
    User = 3
}

public enum MediaIdentificationStatus
{
    Provisional = 0,
    Identified = 1,
    Independent = 2,
    NeedsAttention = 3
}

public enum MediaMetadataStatus
{
    NotStarted = 0,
    Refreshing = 1,
    Ready = 2,
    Failed = 3
}

public enum MediaOrganizationStatus
{
    Unresolved = 0,
    Resolved = 1,
    NeedsAttention = 2,
    UserResolved = 3
}
