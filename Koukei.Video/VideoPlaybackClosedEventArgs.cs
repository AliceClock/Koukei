namespace Koukei.Video;

public sealed class VideoPlaybackClosedEventArgs(VideoPlaybackState state) : EventArgs
{
    public Guid SessionId => state.SessionId;
    public VideoPlaybackState State { get; } = state;
}
