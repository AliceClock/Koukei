using System.Collections.Immutable;
using Koukei.Audio;

namespace Koukei.Application.Playback;

public sealed record PlaybackSnapshot(Guid? QueueEntryId, Guid SessionId,
    ImmutableArray<PlaybackQueueItem> Queue, bool CanPlayPrevious, bool CanPlayNext,
    AudioPlaybackState? Audio, AudioOutputSnapshot? Output, Koukei.Video.VideoPlaybackState? Video = null);
