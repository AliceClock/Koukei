namespace Koukei.Data.Enums;

/// <summary>User choice for a non-path duplicate hint.</summary>
public enum MediaImportDuplicateResolution
{
    None = 0,
    UseExisting = 1,
    CreateNew = 2,
    AttachAsVersion = 3,
    Skip = 4
}
