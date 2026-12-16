namespace Koukei.Audio;

public sealed record PreparedAudio(Guid EntryId, string Path);

public interface IAudioContinuity
{
    Task PrepareNextAsync(Guid sessionId, PreparedAudio? next, CancellationToken token = default);
    Task<bool> TryContinueAsync(Guid entryId, AudioPlaybackRequest request, CancellationToken token);
}

public sealed partial class MpvAudioPlaybackService
{
    private static bool NeedsDrain(AudioOutputMode mode, AudioPlaybackRequest request, AudioTimeline? timeline) =>
        timeline is null || request.Following.Count <= timeline.Remaining ||
        (mode == AudioOutputMode.Exclusive && !request.FixedExclusiveRate);

    // The application queue owns ordering, including changes made after opening.
    public async Task PrepareNextAsync(Guid sessionId, PreparedAudio? next, CancellationToken token = default)
    {
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (_session is not { Started: true } session ||
                session.Request.SessionId != sessionId || session.Ended != 0) return;

            var following = session.Request.Following;
            bool canAppend = session.Mode == AudioOutputMode.Shared || session.Request.FixedExclusiveRate;
            if (session.Next == next)
            {
                // A short final track may be fully buffered before its logical
                // activation. Queue the next physical input while there is time.
                if (!canAppend || next is null || session.Timeline is not { Remaining: > 0 and <= 2 } current) return;
                var successor = following.ElementAtOrDefault(current.Remaining);
                if (session.Queued == successor) return;
                // A queue edit may have kept the next song but removed the
                // batch after it. Do not leave a stale file in mpv's playlist.
                if (successor is null)
                    await ClearQueuedAsync(session, token).ConfigureAwait(false);
                else
                    await AppendAsync(session, successor, current.Remaining, token).ConfigureAwait(false);
                return;
            }
            lock (session.Events)
            {
                if (session.Ended != 0) return;
                session.Next = null;
            }
            if (session.Timeline is { Next: not null } timeline)
            {
                // Invalidate the unplayed suffix on shuffle, stop-after or a queue edit.
                if (session.Queued is not null)
                    await ClearQueuedAsync(session, token).ConfigureAwait(false);
                var restore = next == timeline.Next;
                double? stopAt = restore ? null : timeline.End;
                if (session.StopAt == stopAt) return;
                // Trim before padding. mpv's "end" option clips the final output
                // after the filter and discards the drain samples too.
                bool drain = !restore || NeedsDrain(session.Mode, session.Request, timeline);
                await session.Native.CommandAsync(token, "set", "af", _effects.Filter(drain, stopAt, timeline.PackedFormat)).ConfigureAwait(false);
                session.Drain = drain;
                session.StopAt = stopAt;
                lock (session.Events) session.Next = restore ? next : null;
                _request = restore ? session.Request : session.Request with { Following = [] };
                return;
            }

            // Keep native-rate exclusive output strict unless the user opts in
            // to converting subsequent queue entries to the first output rate.
            if (!canAppend) return;
            if (next != following.FirstOrDefault()) _request = session.Request with { Following = [] };
            if (next is null)
            {
                await ClearQueuedAsync(session, token).ConfigureAwait(false);
                await SetDrainAsync(session, true, token).ConfigureAwait(false);
                return;
            }
            await AppendAsync(session, next, 0, token).ConfigureAwait(false);
        }
        finally { _gate.Release(); }
    }

    private static async Task ClearQueuedAsync(Session session, CancellationToken token)
    {
        await session.Native.CommandAsync(token, "playlist-clear").ConfigureAwait(false);
        session.Queued = null;
        session.NextTimeline = null;
    }

    private async Task AppendAsync(Session session, PreparedAudio next, int offset, CancellationToken token)
    {
        await ClearQueuedAsync(session, token).ConfigureAwait(false);
        if (!File.Exists(next.Path))
        {
            await SetDrainAsync(session, true, token).ConfigureAwait(false);
            return;
        }
        var following = session.Request.Following;
        AudioTimeline? upcoming = null;
        if (_effects.ReplayGain == 0 && offset < following.Count && next == following[offset])
        {
            var request = new AudioPlaybackRequest(next.Path) { Following = following.Skip(offset + 1).ToArray() };
            upcoming = await Task.Run(() => AudioTimeline.Create(request, token), token).ConfigureAwait(false);
        }
        await SetDrainAsync(session, false, token).ConfigureAwait(false);
        lock (session.Events)
        {
            if (session.Ended != 0) return;
            if (offset == 0) session.Next = next;
            session.Queued = next;
            session.NextTimeline = upcoming;
        }
        try
        {
            await session.Native.CommandAsync(token, AudioTimeline.LoadCommand(next.Path, upcoming, "append")).ConfigureAwait(false);
        }
        catch
        {
            lock (session.Events)
            {
                if (offset == 0) session.Next = null;
                session.Queued = null;
                session.NextTimeline = null;
            }
            await SetDrainAsync(session, true, CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    private async Task SetDrainAsync(Session session, bool drain, CancellationToken token, bool packingChanged = false)
    {
        if (session.Drain == drain && !packingChanged) return;
        await session.Native.CommandAsync(token, "set", "af", _effects.Filter(drain, packedFormat: session.Timeline?.PackedFormat)).ConfigureAwait(false);
        session.Drain = drain;
    }

    public async Task<bool> TryContinueAsync(Guid entryId, AudioPlaybackRequest request, CancellationToken token)
    {
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (_session is not { } session || request.StartPaused) return false;
            var previousPacking = session.Timeline?.PackedFormat;
            lock (session.Events)
            {
                if (session.Ended == 0 || !session.PendingEof || session.NextEnded ||
                    session.Next is not { } next || next.EntryId != entryId ||
                    !StringComparer.OrdinalIgnoreCase.Equals(next.Path, request.FilePath)) return false;
                // Keep the output device and buffered samples. The logical
                // session changes even when two entries use the same path.
                if (session.Mode == AudioOutputMode.Exclusive)
                {
                    if (session.Request.FixedExclusiveRate != request.FixedExclusiveRate) return false;
                    if (request.FixedExclusiveRate) session.FixedRate ??= Output.ApiOutput?.SampleRate;
                }
                var id = Guid.NewGuid();
                _request = session.Request = request with { SessionId = id };
                if (session.Timeline is { Next: not null } timeline)
                {
                    timeline.Advance();
                }
                else
                {
                    session.TimelineEnded = false;
                    session.Queued = null;
                    session.Timeline = session.NextTimeline;
                    session.NextTimeline = null;
                    session.Loaded = session.NextLoaded;
                }
                session.Next = session.Timeline?.Next ?? session.Queued;
                session.Ended = 0;
                if (!session.TimelineEnded) session.NextLoaded = false;
                session.PendingEof = false;
                session.FormatVersion++;
                session.FormatDeadline = Environment.TickCount64 + 3000;
                var state = Snapshot() with { SessionId = id, Position = 0, Duration = 0,
                    IsSeekable = false, Status = AudioPlaybackStatus.Loading };
                PublishState(state);
                PublishMedia(new(request.FilePath, request.Title ?? Path.GetFileNameWithoutExtension(request.FilePath),
                    null, null, null), id);
                PublishOutput(Output with { SessionId = id, SourceBitsPerSample = null });
                PublishState(state with
                {
                    Status = AudioPlaybackStatus.Playing,
                    Duration = session.Timeline?.Duration ?? (session.Loaded ? Number(session.Native, "duration", 0) : 0),
                    IsSeekable = session.Loaded && session.Native.Read("seekable") == "yes"
                });
                // mpv can finish buffering a short suffix before time-pos
                // reaches its last cuts. Finish those identities exactly once.
                if (session.TimelineEnded)
                {
                    session.PendingEof = true;
                    CompleteEof(session);
                    return true;
                }
                var prior = session.MetadataTask;
                var metadata = ReadMetadataAsync(session);
                session.MetadataTask = prior.IsCompleted ? metadata : Task.WhenAll(prior, metadata);
                if (session.Loaded && !session.CheckingFormat)
                {
                    session.CheckingFormat = true;
                    TrackBackground(() => ValidateFormatAsync(session));
                }
            }
            bool drain = session.Timeline?.Next is not null || request.Following.Count == 0
                ? NeedsDrain(session.Mode, request, session.Timeline) : session.Drain;
            await SetDrainAsync(session, drain, token, previousPacking != session.Timeline?.PackedFormat).ConfigureAwait(false);
            return true;
        }
        finally { _gate.Release(); }
    }
}
