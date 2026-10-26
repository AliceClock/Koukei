namespace Koukei.Video;

public sealed class VideoPlaybackClosedEventArgs(VideoPlaybackState state) : EventArgs
{
    public Guid SessionId => State.SessionId;
    public VideoPlaybackState State { get; } = state;
}
