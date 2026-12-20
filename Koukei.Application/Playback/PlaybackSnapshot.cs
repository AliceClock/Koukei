using System.Collections.Immutable;
using Koukei.Audio;
using Koukei.Application.Models;

namespace Koukei.Application.Playback;

public sealed record PlaybackSnapshot(Guid? QueueEntryId, Guid SessionId,
    ImmutableArray<PlaybackQueueItem> Queue, bool CanPlayPrevious, bool CanPlayNext,
    AudioPlaybackState? Audio, AudioOutputSnapshot? Output, Koukei.Video.VideoPlaybackState? Video = null)
{
    internal int CurrentIndex { get; init; } = -1;
    public PlaybackQueueItem? CurrentItem
    {
        get
        {
            if (QueueEntryId is not { } id || Queue.IsDefaultOrEmpty) return null;
            if (CurrentIndex >= 0 && CurrentIndex < Queue.Length && Queue[CurrentIndex].QueueEntryId == id)
                return Queue[CurrentIndex];
            // Callers constructing a snapshot directly need not supply the coordinator's index.
            return Queue.FirstOrDefault(item => item.QueueEntryId == id);
        }
    }
}

public sealed class PlaybackQueueItem(
    Guid? mediaId,
    string title,
    string filePath,
    MediaLibraryItemKind kind,
    bool isCurrent,
    string? artist,
    string? album,
    string? thumbnailPath,
    TimeSpan? playbackPosition,
    string? preferredAttachmentPath)
{
    public Guid QueueEntryId { get; init; }
    internal bool IsOffline { get; init; }
    internal bool IsLocalFile { get; init; }
    internal bool ReadFileTags { get; init; }
    internal CueTrack? Cue { get; init; }
    internal bool IsResumeTarget { get; init; }
    public Guid? MediaId { get; } = mediaId;

    public string Title { get; } = string.IsNullOrWhiteSpace(title)
        ? Path.GetFileNameWithoutExtension(filePath)
        : title;

    public string FilePath { get; } = filePath;

    public MediaLibraryItemKind Kind { get; } = kind;

    public bool IsCurrent { get; } = isCurrent;

    public string? Artist { get; } = artist;

    public string? Album { get; } = album;

    public string? ThumbnailPath { get; } = thumbnailPath;

    public TimeSpan? PlaybackPosition { get; } = playbackPosition;

    public string? PreferredAttachmentPath { get; } = preferredAttachmentPath;
}

// Retained for the player view's internal mpv playlist bookkeeping. The public
// application queue is PlaybackQueueItem and may contain both media kinds.
public sealed class VideoQueueItem(string title, string filePath, bool isCurrent)
{
    public string Title { get; } = title;

    public string FilePath { get; } = filePath;

    public bool IsCurrent { get; } = isCurrent;
}
