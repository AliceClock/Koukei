namespace Koukei.Application.Playback;

public interface IPlaybackHistory
{
    Task StartedAsync(PlaybackQueueEntry entry, TimeSpan? position);
    Task PositionChangedAsync(PlaybackQueueEntry entry, TimeSpan? position, bool completed);
}
