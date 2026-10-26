namespace Koukei.Data.Entities;

public sealed class MediaVersion
{
    public Enums.MediaType MediaClass { get; set; }
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid ItemId { get; set; }
    public MediaItem Item { get; set; } = null!;
    public string? Name { get; set; }
    public string? Edition { get; set; }
    public bool IsDefault { get; set; }
    public ICollection<VersionPart> Parts { get; set; } = [];
    public UserMediaVersionState? UserState { get; set; }

    public static MediaVersion ForFile(Guid fileId, bool isDefault = true) =>
        new() { IsDefault = isDefault, Parts = [new() { FileId = fileId }] };
}
