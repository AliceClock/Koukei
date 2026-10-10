namespace Koukei.Data.Entities;

/// <summary>File-specific lyrics preferences; playback progress is stored on the version.</summary>
public sealed class UserMediaFileState
{
    public Guid MediaFileId { get; set; }

    public MediaFile MediaFile { get; set; } = null!;

    public string? PreferredLyricsPath { get; set; }

    public int LyricsOffsetMilliseconds { get; set; }

    public DateTimeOffset DateModified { get; set; } = DateTimeOffset.UtcNow;
}
