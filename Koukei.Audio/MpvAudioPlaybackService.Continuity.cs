using Koukei.Mpv;

namespace Koukei.Audio;

public sealed record PreparedAudio(Guid EntryId, string Path)
{
    internal CueTrack? Cue { get; init; }
}

public interface IAudioContinuity
{
    Task PrepareNextAsync(Guid sessionId, PreparedAudio? next, CancellationToken token = default);
    Task<bool> TryContinueAsync(Guid entryId, AudioPlaybackRequest request, CancellationToken token);
}

public sealed partial class MpvAudioPlaybackService
{
    internal enum ContinuityStatus { Idle, Timeline, Queued, NativeRate, ReplayGain, Edited }

    internal ContinuityStatus Continuity(Guid sessionId)
    {
        if (_session is not { } session) return ContinuityStatus.Idle;
        lock (session.Events)
        {
            if (session.Request.SessionId != sessionId || session.Ended != 0) return ContinuityStatus.Idle;
            if (session.Next != null && session.Timeline?.Next == session.Next) return ContinuityStatus.Timeline;
            if (session.Next != null && session.Queued == session.Next)
                return session.IsDoP || _effects.ReplayGain == 0 ? ContinuityStatus.Queued : ContinuityStatus.ReplayGain;
            if (session.StopAt != null && session.Request.Following.Count != 0) return ContinuityStatus.Edited;
            return session.Mode == AudioOutputMode.Exclusive && !session.Request.FixedExclusiveRate &&
                session.Request.Following.Count != 0 ? ContinuityStatus.NativeRate : ContinuityStatus.Idle;
        }
    }

    private static bool NeedsDrain(AudioOutputMode mode, AudioPlaybackRequest request, AudioTimeline? timeline) =>
        timeline is null || request.Following.Count <= timeline.Remaining ||
        (mode == AudioOutputMode.Exclusive && !request.FixedExclusiveRate);

    // The application queue owns ordering, including changes made after opening.
    public Task PrepareNextAsync(Guid sessionId, PreparedAudio? next, CancellationToken token = default) =>
        PrepareAsync(sessionId, next, null, token);

    internal Task PrepareQueueAsync(Guid sessionId, PreparedAudio[] following, CancellationToken token = default) =>
        PrepareAsync(sessionId, following.FirstOrDefault(), following, token);

    private async Task PrepareAsync(Guid sessionId, PreparedAudio? next, PreparedAudio[]? updated, CancellationToken token)
    {
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (_session is not { Started: true } session ||
                session.Request.SessionId != sessionId || session.Ended != 0) return;

            // A dynamic append may add an entire album. Keep the active input intact
            // but build the next physical batch from the current queue, not the open request.
            var changed = updated != null && !session.Request.Following.SequenceEqual(updated);
            if (changed)
            {
                lock (session.Events)
                {
                    if (session.Ended != 0) return;
                    _request = session.Request = session.Request with { Following = updated! };
                }
            }
            var following = session.Request.Following;
            // The identity at the head may be unchanged while the rest of the
            // queued EDL was extended, reordered or removed.
            bool rebuildQueued = changed && next != null && session.Queued == next;
            if (session.Next == next && !rebuildQueued)
            {
                // A short final track may be fully buffered before its logical
                // activation. Queue the next physical input while there is time.
                if (next is null || session.Timeline is not { Remaining: > 0 and <= 2 } current) return;
                var successor = following.ElementAtOrDefault(current.Remaining);
                if (session.Queued == successor && (!changed || successor == null)) return;
                // A queue edit may have kept the next song but removed the
                // batch after it. Do not leave a stale file in mpv's playlist.
                if (successor is null)
                {
                    await ClearQueuedAsync(session, token).ConfigureAwait(false);
                    if (changed) await SetDrainAsync(session, true, token).ConfigureAwait(false);
                }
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
                bool drain = !session.IsDoP && (!restore || NeedsDrain(session.Mode, session.Request, timeline));
                if (session.IsDoP)
                    await session.Native.CommandAsync(token, "set", "file-local-options/end", restore ? "none" : Format(timeline.End)).ConfigureAwait(false);
                else
                    await session.Native.CommandAsync(token, "set", "af", _effects.Filter(drain, stopAt, timeline.PackedFormat, timeline.Preroll)).ConfigureAwait(false);
                session.Drain = drain;
                session.StopAt = stopAt;
                lock (session.Events) session.Next = restore ? next : null;
                _request = restore ? session.Request : session.Request with { Following = [] };
                return;
            }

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
        if (session.Queued != null && session.Mode == AudioOutputMode.Exclusive && (session.IsDoP || !session.Request.FixedExclusiveRate))
            await session.Native.CommandAsync(token, "set", "gapless-audio", "no").ConfigureAwait(false);
        if (session.NextTimeline?.Preroll != null || session.NextTimeline?.CarrierCut != null)
            await session.Native.CommandAsync(token, "set", "file-local-options/end", "none").ConfigureAwait(false);
        await session.Native.CommandAsync(token, "playlist-clear").ConfigureAwait(false);
        session.Queued = null;
        session.NextTimeline = null;
    }

    // Native-rate exclusive mode may reuse the device only if both headers
    // agree with the negotiated output. Unknown sources require a fresh open.
    private (bool Allowed, AudioTimeline? Timeline) PlanAppend(Session session, PreparedAudio next, int offset,
        CancellationToken token)
    {
        if (!File.Exists(next.Path)) return (false, null);
        var following = session.Request.Following;
        if (session.IsDoP)
        {
            if (DsdAudio.Read(next.Path, token) is not { StereoDsd: true } dsd || dsd.Rate != 2 * session.CarrierRate)
                return (false, null);
            var continuation = new AudioPlaybackRequest(next.Path) { Cue = next.Cue,
                Following = next == following.ElementAtOrDefault(offset) ? following.Skip(offset + 1).ToArray() : [] };
            var nextTimeline = AudioTimeline.Create(continuation, token, transport: session.Transport);
            if (nextTimeline?.DsdRate != dsd.Rate || session.Timeline is null) return (false, null);
            if (session.Transport == DsdTransport.PackedDoP)
            {
                nextTimeline.ContinueMarkers(session.Timeline);
                if (nextTimeline.CarrierCut is { } cut && cut - session.Timeline.Start - Snapshot().Position < .35)
                    return (false, null);
            }
            return (true, nextTimeline);
        }
        // Fixed-rate PCM preloading must not absorb a DSD track and bypass
        // its own output policy, or carry a DSD fallback into the next album.
        if (OutputPreferences.DsdMode != DsdOutputMode.Pcm && (DsdAudio.IsContainer(next.Path) || Output.DsdRate.HasValue))
        {
            // An automatically converted album can still share its decoder.
            // Only reuse that decision for the very same source format.
            if (!session.DsdFallback || DsdAudio.Read(next.Path, token) is not { StereoDsd: true } source ||
                source.Rate * 8 != Output.DsdRate) return (false, null);
        }
        bool batch = _effects.ReplayGain == 0 && next == following.ElementAtOrDefault(offset);
        bool strict = session.Mode == AudioOutputMode.Exclusive && !session.Request.FixedExclusiveRate;
        var output = Output;
        AudioTimeline.Overlap? overlap = null;
        if (strict || (batch && (output.DsdRate != null || output.Source?.SampleRate != output.ApiOutput?.SampleRate)))
        {
            var lastPath = offset == 0 ? session.Request.FilePath : following[offset - 1].Path;
            var lastCue = offset == 0 ? session.Request.Cue : following[offset - 1].Cue;
            var from = MpvSourceBitDepth.ReadFrames(lastPath, token);
            var to = MpvSourceBitDepth.ReadFrames(next.Path, token);
            if (from is { } a && to is { } b && a.SameFormat(b) && output.Source?.Channels == b.Channels && output.Source.SampleRate == a.Rate &&
                output.ApiOutput is { } device)
            {
                if (strict && device.SampleRate != (DsdAudio.TargetRate(b) ?? b.Rate)) return (false, null);
                var state = Snapshot();
                if (batch && state.Speed == 1 && !_effects.Enabled && session.StopAt == null &&
                    (a.StereoDsd || (!a.IsDsd && a.Format == b.Format)))
                    overlap = AudioTimeline.Overlap.Plan(lastPath, lastCue, a, session.Timeline, device.SampleRate,
                        (session.Timeline?.Start ?? 0) + state.Position);
            }
            else if (strict) return (false, null);
        }
        if (!batch && next.Cue == null) return (true, null);
        var request = new AudioPlaybackRequest(next.Path) { Cue = next.Cue,
            Following = batch ? following.Skip(offset + 1).ToArray() : [] };
        return (true, AudioTimeline.Create(request, token, overlap));
    }

    private async Task AppendAsync(Session session, PreparedAudio next, int offset, CancellationToken token)
    {
        var (allowed, upcoming) = await Task.Run(() => PlanAppend(session, next, offset, token), token).ConfigureAwait(false);
        if (session.Ended != 0) return;
        await ClearQueuedAsync(session, token).ConfigureAwait(false);
        if (!allowed)
        {
            if (session.Mode == AudioOutputMode.Exclusive && (session.IsDoP || !session.Request.FixedExclusiveRate))
                await session.Native.CommandAsync(token, "set", "gapless-audio", "no").ConfigureAwait(false);
            await SetDrainAsync(session, true, token).ConfigureAwait(false);
            return;
        }
        var filter = upcoming?.Preroll is { } overlap
            ? _effects.Filter(true, packedFormat: upcoming.PackedFormat, overlap: overlap) : null;
        var command = AudioTimeline.LoadCommand(next.Path, upcoming, "append", filter, session.Native);
        if (filter == null) await SetDrainAsync(session, false, token).ConfigureAwait(false);
        lock (session.Events)
        {
            if (session.Ended != 0) return;
            if (offset == 0) session.Next = next;
            session.Queued = next;
            session.NextTimeline = upcoming;
        }
        try
        {
            await session.Native.CommandAsync(token, command).ConfigureAwait(false);
            // This setting must span both files. A file-local option resets too
            // early and mpv reopens the device on the same native handle.
            if (session.Mode == AudioOutputMode.Exclusive && (session.IsDoP || !session.Request.FixedExclusiveRate))
                await session.Native.CommandAsync(token, "set", "gapless-audio", "yes").ConfigureAwait(false);
            // Clip after conversion. Bias by a fraction of a frame so a floating
            // point timestamp cannot truncate the last sample at the common cut.
            if (upcoming?.CarrierCut is { } cut)
                await session.Native.CommandAsync(token, "set", "file-local-options/end", Format(cut)).ConfigureAwait(false);
            else if (upcoming?.Preroll is { } lead)
                await session.Native.CommandAsync(token, "set", "file-local-options/end",
                    Format(lead.Cut + .125 / lead.OutputRate)).ConfigureAwait(false);
        }
        catch
        {
            lock (session.Events)
            {
                if (offset == 0) session.Next = null;
                session.Queued = null;
                session.NextTimeline = null;
            }
            await session.Native.CommandAsync(CancellationToken.None, "playlist-clear").ConfigureAwait(false);
            await SetDrainAsync(session, true, CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    private async Task SetDrainAsync(Session session, bool drain, CancellationToken token, bool packingChanged = false)
    {
        if (session.IsDoP) return;
        if (session.Drain == drain && !packingChanged) return;
        await session.Native.CommandAsync(token, "set", "af", _effects.Filter(drain, packedFormat: session.Timeline?.PackedFormat, overlap: session.Timeline?.Preroll)).ConfigureAwait(false);
        session.Drain = drain;
    }

    public async Task<bool> TryContinueAsync(Guid entryId, AudioPlaybackRequest request, CancellationToken token)
    {
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (_session is not { } session || session.LyricLoop || request.StartPaused) return false;
            var previousPacking = session.Timeline?.PackedFormat;
            bool switched = session.Timeline?.Next == null;
            bool hadPreroll = session.Timeline?.Preroll != null;
            lock (session.Events)
            {
                if (session.Ended == 0 || !session.PendingEof || session.NextEnded ||
                    session.Next is not { } next || next.EntryId != entryId || next.Cue != request.Cue ||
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
            if (session.NextTimeline?.Preroll != null) return true;
            if (switched && session.Timeline?.Preroll != null)
            {
                session.Drain = true;
                return true;
            }
            bool drain = session.Queued == null && (session.Timeline?.Next is not null || request.Following.Count == 0
                ? NeedsDrain(session.Mode, request, session.Timeline) : session.Drain);
            await SetDrainAsync(session, drain, token, previousPacking != session.Timeline?.PackedFormat || switched && hadPreroll).ConfigureAwait(false);
            return true;
        }
        finally { _gate.Release(); }
    }
}
