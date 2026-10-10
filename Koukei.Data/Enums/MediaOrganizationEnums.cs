namespace Koukei.Data.Enums;

public enum MediaCollectionScopeKind
{
    Unspecified = 0,
    Unmanaged = 1,
    Library = 2,
    Conflict = 3
}

public enum MediaOrganizationConfidence
{
    None = 0,
    Low = 1,
    High = 2,
    Exact = 3,
    Conflict = 4
}

public enum MediaOrganizationIssueKind
{
    Ungrouped = 0,
    UnconfirmedCategory = 1,
    CollectionScopeConflict = 2,
    StructureConflict = 3
}

public enum MediaOrganizationEvidenceSource
{
    ExistingStructure = 0,
    ExternalId = 1,
    EmbeddedTag = 2,
    Directory = 3,
    FileName = 4,
    OnlineProvider = 5
}

public enum MediaOrganizationResolutionKind
{
    None = 0,
    KeepIndependent = 1,
    KeepCurrent = 2,
    Applied = 3
}

public enum MediaOrganizationResolutionOrigin
{
    User = 0,
    Automatic = 1,
    SystemDefault = 2
}

public enum MediaOrganizationSuggestionTaskStatus
{
    Pending = 0,
    Running = 1,
    Completed = 2,
    CompletedWithErrors = 3,
    Failed = 4,
    Canceled = 5,
    Interrupted = 6
}

public enum MediaOrganizationSuggestionItemStatus
{
    Pending = 0,
    Running = 1,
    Completed = 2,
    Skipped = 3,
    Failed = 4,
    Canceled = 5
}

public enum MediaOrganizationSuggestionTrigger
{
    Manual = 0,
    Import = 1,
    EvidenceChanged = 3
}

public enum MediaOrganizationOperationKind
{
    Organize = 0,
    Undo = 1,
    Import = 2,
    AutoOrganize = 3
}

public enum MediaOrganizationOperationStatus
{
    Completed = 0,
    PartiallyCompleted = 1,
    Reverted = 2
}

public enum MediaOrganizationConflictKind
{
    None = 0,
    MissingItem = 1,
    StaleEvidence = 2,
    StaleItem = 3,
    CrossFamilyCategory = 5,
    InvalidTarget = 6,
    TargetScopeMismatch = 7,
    DraftConflict = 8,
    StructureChanged = 9
}
