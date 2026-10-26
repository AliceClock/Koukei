namespace Koukei.Data.Dtos;

public sealed record PrimaryCategoryAssignment(Guid ItemId, string? PrimaryCategory, string? ContentForm = null, bool ChangeContentForm = false,
    bool IncludeDescendants = false);
