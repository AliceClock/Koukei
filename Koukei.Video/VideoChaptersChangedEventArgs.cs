namespace Koukei.Video;

public sealed class VideoChaptersChangedEventArgs(IReadOnlyList<VideoChapterInfo> chapters) : EventArgs
{
    public Guid SessionId { get; init; }
    public IReadOnlyList<VideoChapterInfo> Chapters { get; } = chapters;
}
