namespace Koukei.Video;

public sealed class VideoPlaybackEndedEventArgs(string filePath, Guid sessionId = default) : EventArgs
{
    public Guid SessionId { get; } = sessionId;
    public string FilePath { get; } = filePath;
}
