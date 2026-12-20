using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Koukei.Mpv.Interop;
using LibMpv.Managed.Interop;

namespace Koukei.Mpv;

/// <summary>
/// Reads source metadata through an isolated, silent libmpv session. Only one probe runs at a time;
/// completed snapshots are cached independently from the playback session and the thumbnail worker.
/// </summary>
public sealed class MpvMediaProbe(MpvThumbnailGenerator thumbnails) : IMpvMediaProbe, IDisposable, IAsyncDisposable
{
    private const int MaximumStreamCount = 1024;
    private const int MaximumCacheEntryCount = 64;
    private const long MaximumCachePayloadBytes = 32 * 1024 * 1024;
    private static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(10);
    private readonly MpvThumbnailGenerator _thumbnails = thumbnails ?? throw new ArgumentNullException(nameof(thumbnails));
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly CancellationTokenSource _lifetime = new();
    private readonly ConcurrentDictionary<string, CacheEntry> _cache = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _disposeLock = new();
    private Task? _disposeTask;
    private long _cachePayloadBytes;
    private long _cacheSequence;
    private volatile bool _disposed;

    public async Task<MpvMediaInfo> ProbeAsync(
        string filePath,
        CancellationToken cancellationToken = default,
        bool includeAttachedPictures = true)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        ObjectDisposedException.ThrowIf(_disposed, this);
        cancellationToken.ThrowIfCancellationRequested();
        using var request = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);
        var token = request.Token;
        var fullPath = Path.GetFullPath(filePath);
        var file = new FileInfo(fullPath);
        if (!file.Exists) throw new FileNotFoundException("The media file does not exist.", fullPath);
        var cachePath = $"{(includeAttachedPictures ? '1' : '0')}|{fullPath}";
        var identity = new FileIdentity(file.Length, file.LastWriteTimeUtc);
        if (_cache.TryGetValue(cachePath, out var cached) && cached.Identity == identity)
        {
            token.ThrowIfCancellationRequested();
            return cached.MediaInfo;
        }

        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            token.ThrowIfCancellationRequested();
            file.Refresh();
            if (!file.Exists) throw new FileNotFoundException("The media file does not exist.", fullPath);
            identity = new FileIdentity(file.Length, file.LastWriteTimeUtc);
            if (_cache.TryGetValue(cachePath, out cached) && cached.Identity == identity)
            {
                token.ThrowIfCancellationRequested();
                return cached.MediaInfo;
            }

            // Await native cleanup before releasing the gate, including on cancellation.
            var mediaInfo = await Task.Run(() => ProbeCore(fullPath, identity.Length, token), CancellationToken.None)
                .ConfigureAwait(false);
            token.ThrowIfCancellationRequested();

            if (includeAttachedPictures && mediaInfo.Streams.Any(static stream => stream.IsAttachedPicture))
            {
                var picture = await _thumbnails.ReadAttachedPictureAsync(fullPath, cancellationToken: token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                if (picture is { LongLength: > 0 and <= MaximumCachePayloadBytes })
                {
                    // The audio presentation selects the first embedded cover. Avoid decoding and
                    // retaining every attachment when a file contains multiple alternate covers.
                    var streams = mediaInfo.Streams.ToArray();
                    var index = Array.FindIndex(streams, static stream => stream.IsAttachedPicture);
                    streams[index] = streams[index] with { AttachedPicture = picture };
                    mediaInfo = mediaInfo with { Streams = streams };
                }
            }

            token.ThrowIfCancellationRequested();
            file.Refresh();
            if (file.Exists && identity == new FileIdentity(file.Length, file.LastWriteTimeUtc))
                StoreCacheEntry(cachePath, identity, mediaInfo);
            token.ThrowIfCancellationRequested();
            return mediaInfo;
        }
        finally { _gate.Release(); }
    }

    internal static Task<bool> IsAudioStreamAsync(NetworkMedia source, CancellationToken token) => Task.Run(() =>
    {
        var tracks = ProbeCore(source.Key, 0, token, source).Streams;
        return tracks.Any(t => t.Kind == MpvMediaStreamKind.Audio)
            && !tracks.Any(t => t.Kind == MpvMediaStreamKind.Video && !t.IsAttachedPicture);
    }, token);

    private static MpvMediaInfo ProbeCore(string filePath, long fileSize, CancellationToken token, NetworkMedia? source = null)
    {
        token.ThrowIfCancellationRequested();
        MpvNativeLibraryResolver.EnsureRegistered();
        MpvNativeLibraryResolver.ValidateRuntime();
        var handle = MpvNative.MpvCreate();
        if (handle.Handle == IntPtr.Zero) throw new MpvException("mpv_create returned a null metadata probe handle.");
        try
        {
            foreach (var (key, value) in new (string, string)[]
            {
                ("config", "no"), ("load-scripts", "no"), ("media-controls", "no"),
                ("vo", "null"), ("ao", "null"), ("pause", "yes"), ("idle", "yes"), ("keep-open", "yes"),
                ("terminal", "no"), ("msg-level", "all=no"), ("input-default-bindings", "no"),
                ("input-vo-keyboard", "no"), ("osc", "no"), ("osd-level", "0"), ("hwdec", "no"),
                // Persisted track selections use FFmpeg source stream indices. The lavf demuxer
                // keeps ff-index aligned with those indices, including files with attachments.
                ("demuxer", "lavf"), ("audio-display", "no"), ("cover-art-auto", "no"),
                ("audio-file-auto", "no"), ("sub-auto", "no"), ("cache", "no"),
                ("demuxer-max-bytes", "16MiB"), ("demuxer-max-back-bytes", "0")
            }) Check(MpvNative.MpvSetOptionString(handle, key, value), $"Could not configure metadata probe option '{key}'");
            Check(MpvNative.MpvInitialize(handle), "Could not initialize metadata probe");
            var deadline = Stopwatch.GetTimestamp() + (long)(ProbeTimeout.TotalSeconds * Stopwatch.Frequency);
            Check(MpvCommandInvoker.InvokeAsynchronous(handle, 1, source?.LoadCommand() ?? ["loadfile", filePath, "replace"]), "Could not load metadata source");
            var snapshot = WaitForFile(handle, deadline, token, source != null);
            token.ThrowIfCancellationRequested();

            var tracks = snapshot.Tracks as object?[] ?? [];
            var video = Map(snapshot.Video);
            var audio = Map(snapshot.Audio);
            var streams = new List<MpvMediaStreamInfo>(Math.Min(tracks.Length, MaximumStreamCount));
            foreach (var value in tracks.Take(MaximumStreamCount))
            {
                token.ThrowIfCancellationRequested();
                var track = Map(value);
                if (Flag(track, "external")) continue;
                var stream = ReadStream(track, video, audio, filePath, token);
                if (stream is not null) streams.Add(stream);
            }
            if (streams.Count == 0) throw new InvalidDataException("libmpv found no audio, video, or subtitle streams.");
            var duration = Duration(snapshot.Duration) ?? streams
                .Where(static stream => !stream.IsAttachedPicture).Select(static stream => stream.Duration).Max();
            return new MpvMediaInfo(filePath, fileSize, duration, AverageBitRate(fileSize, duration),
                Text(snapshot.FileFormat), null, Tags(snapshot.Tags), streams);
        }
        finally
        {
            // Each cache miss owns its handle. Destroying it here also cancels an in-flight load
            // after timeout/cancellation and avoids holding recently inspected files open.
            MpvNative.MpvTerminateDestroy(handle);
        }
    }

    private static NativeSnapshot WaitForFile(MpvHandle handle, long deadline, CancellationToken token, bool tracksOnly)
    {
        NativeSnapshot? loaded = null;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            if (Stopwatch.GetTimestamp() >= deadline) throw new TimeoutException("Timed out while reading media information.");
            var pointer = MpvNative.MpvWaitEvent(handle, 0.025);
            if (pointer == IntPtr.Zero) continue;
            var current = Marshal.PtrToStructure<MpvEvent>(pointer);
            switch (current.EventId)
            {
                case MpvEventId.FileLoaded:
                    // Snapshot demuxed values now: EndFile may clear all track/metadata properties.
                    // A decoder failure must not erase information already read from the container.
                    loaded = ReadSnapshot(handle);
                    if (tracksOnly) return loaded;
                    break;
                // FileLoaded alone can precede video-params. Waiting for the first decoded frame
                // supplies unrotated source dimensions when a container has no demux-w/demux-h.
                case MpvEventId.PlaybackRestart when loaded is not null: return ReadSnapshot(handle);
                case MpvEventId.CommandReply when current.ReplyUserdata == 1:
                    Check(current.Error, "Could not load metadata source");
                    break;
                case MpvEventId.EndFile when current.Data != IntPtr.Zero:
                    var ended = Marshal.PtrToStructure<MpvEventEndFile>(current.Data);
                    token.ThrowIfCancellationRequested();
                    if (loaded is not null) return loaded;
                    if (ended.Error < 0) throw new MpvException("Could not inspect media source", ended.Error);
                    throw new InvalidDataException("The media source ended before its metadata was available.");
                case MpvEventId.Shutdown:
                    throw new MpvException("Metadata probe shut down before the file was loaded.");
            }
        }
    }

    private static NativeSnapshot ReadSnapshot(MpvHandle handle) => new(
        ReadProperty(handle, "track-list"), ReadProperty(handle, "video-params"),
        ReadProperty(handle, "audio-params"), ReadProperty(handle, "duration"),
        ReadProperty(handle, "file-format"), ReadProperty(handle, "metadata"));

    private static MpvMediaStreamInfo? ReadStream(
        IReadOnlyDictionary<string, object?> track,
        IReadOnlyDictionary<string, object?> video,
        IReadOnlyDictionary<string, object?> audio,
        string filePath,
        CancellationToken token)
    {
        var kind = Text(Value(track, "type")) switch
        {
            "video" => MpvMediaStreamKind.Video,
            "audio" => MpvMediaStreamKind.Audio,
            "sub" => MpvMediaStreamKind.Subtitle,
            _ => MpvMediaStreamKind.Unknown
        };
        if (kind == MpvMediaStreamKind.Unknown) return null;
        // Never substitute track-list/N/id: mpv allocates it separately for audio/video/subtitles.
        var index = Integer(Value(track, "ff-index"));
        if (index is null or < 0) throw new InvalidDataException("libmpv did not expose the source file's stream index.");
        var sourceId = Integer(Value(track, "src-id"));
        var selected = Flag(track, "selected");
        var tags = Tags(Value(track, "metadata"));
        AddTag(tags, "title", Text(Value(track, "title")));
        AddTag(tags, "language", Text(Value(track, "lang")));
        var codec = Text(Value(track, "codec"));
        var format = Text(Value(track, "format-name"));
        var width = Positive(Integer(Value(track, "demux-w")));
        var height = Positive(Integer(Value(track, "demux-h")));
        var pixelFormat = kind == MpvMediaStreamKind.Video ? format : null;
        var sampleFormat = kind == MpvMediaStreamKind.Audio ? format : null;
        var rotation = Integer(Value(track, "demux-rotation"));
        var channels = Positive(Integer(Value(track, "demux-channel-count")));
        var channelLayout = Text(Value(track, "demux-channels"));
        var sampleRate = Positive(Integer(Value(track, "demux-samplerate")));
        if (selected && kind == MpvMediaStreamKind.Video)
        {
            width ??= Positive(Integer(Value(video, "w")));
            height ??= Positive(Integer(Value(video, "h")));
            pixelFormat ??= Text(Value(video, "pixelformat"));
            rotation ??= Integer(Value(video, "rotate"));
        }
        if (selected && kind == MpvMediaStreamKind.Audio)
        {
            channels ??= Positive(Integer(Value(audio, "channel-count")));
            channelLayout ??= Text(Value(audio, "channels"));
            sampleRate ??= Positive(Integer(Value(audio, "samplerate")));
            sampleFormat ??= Text(Value(audio, "format"));
        }
        if (rotation is { } degrees) rotation = ((degrees % 360) + 360) % 360;
        return new MpvMediaStreamInfo(index.Value, sourceId ?? 0, kind, codec,
            Text(Value(track, "codec-desc")), Text(Value(track, "codec-profile")),
            Duration(Value(track, "demux-duration")), Positive(Long(Value(track, "demux-bitrate"))),
            width, height, Positive(Number(Value(track, "demux-fps"))), pixelFormat, rotation,
            channels, channelLayout, sampleRate,
            kind == MpvMediaStreamKind.Audio ? MpvSourceBitDepth.Read(filePath, codec, index.Value, sourceId, token) : null,
            sampleFormat, Flag(track, "default"), Flag(track, "albumart"), tags, null, Flag(track, "forced"));
    }

    private static object? ReadProperty(MpvHandle handle, string name)
    {
        var error = MpvNative.MpvGetProperty(handle, name, MpvFormat.Node, out var node);
        if (error < 0) return null;
        try { return CopyNode(node, 0); }
        finally { MpvNative.MpvFreeNodeContents(ref node); }
    }

    private static object? CopyNode(MpvNode node, int depth)
    {
        if (depth > 8) throw new InvalidDataException("Media metadata nesting exceeds the supported limit.");
        switch (node.Format)
        {
            case MpvFormat.String: return Marshal.PtrToStringUTF8(node.String);
            case MpvFormat.Flag: return node.Flag != 0;
            case MpvFormat.Int64: return node.Int64;
            case MpvFormat.Double: return node.Double;
            case MpvFormat.NodeArray:
            case MpvFormat.NodeMap:
                if (node.List == IntPtr.Zero) return null;
                var list = Marshal.PtrToStructure<MpvNodeList>(node.List);
                if (list.Num is < 0 or > 8192) throw new InvalidDataException("Media metadata item count exceeds the supported limit.");
                var size = Marshal.SizeOf<MpvNode>();
                if (node.Format == MpvFormat.NodeArray)
                {
                    var values = new object?[list.Num];
                    for (var i = 0; i < values.Length; i++)
                        values[i] = CopyNode(Marshal.PtrToStructure<MpvNode>(list.Value + i * size), depth + 1);
                    return values;
                }
                var map = new Dictionary<string, object?>(StringComparer.Ordinal);
                for (var i = 0; i < list.Num; i++)
                {
                    var key = Marshal.PtrToStringUTF8(Marshal.ReadIntPtr(list.Keys, i * IntPtr.Size));
                    if (key is not null) map[key] = CopyNode(Marshal.PtrToStructure<MpvNode>(list.Value + i * size), depth + 1);
                }
                return map;
            default: return null;
        }
    }

    private static IReadOnlyDictionary<string, object?> Map(object? value) =>
        value as IReadOnlyDictionary<string, object?> ?? new Dictionary<string, object?>();
    private static object? Value(IReadOnlyDictionary<string, object?> map, string key) => map.GetValueOrDefault(key);
    private static bool Flag(IReadOnlyDictionary<string, object?> map, string key) => Value(map, key) is true;
    private static string? Text(object? value) => value is string text && !string.IsNullOrWhiteSpace(text) ? text.Trim() : null;
    private static double? Number(object? value) => value switch { double d when double.IsFinite(d) => d, long l => l, _ => null };
    private static long? Long(object? value) => value is long number ? number : null;
    private static int? Integer(object? value) => value is long number && number is >= int.MinValue and <= int.MaxValue ? (int)number : null;
    private static int? Positive(int? value) => value > 0 ? value : null;
    private static long? Positive(long? value) => value > 0 ? value : null;
    private static double? Positive(double? value) => value > 0 ? value : null;
    private static TimeSpan? Duration(object? value)
    {
        var seconds = Number(value);
        return seconds is > 0 && seconds.Value < TimeSpan.MaxValue.TotalSeconds
            ? TimeSpan.FromSeconds(seconds.Value) : null;
    }
    private static long? AverageBitRate(long fileSize, TimeSpan? duration)
    {
        if (duration is not { TotalSeconds: > 0 } time) return null;
        var rate = fileSize * 8d / time.TotalSeconds;
        return rate > 0 && rate < long.MaxValue ? (long)Math.Round(rate) : null;
    }
    private static Dictionary<string, string> Tags(object? value)
    {
        var tags = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in Map(value))
            if (Text(pair.Value) is { } text) tags[pair.Key] = text;
        return tags;
    }
    private static void AddTag(Dictionary<string, string> tags, string name, string? value)
    {
        if (value is not null && !tags.ContainsKey(name)) tags[name] = value;
    }
    private static void Check(MpvError error, string message)
    {
        if (error < 0) throw new MpvException(message, error);
    }

    // The probe and disposal both hold _gate for writes. Cache hits can read concurrently.
    private void StoreCacheEntry(string path, FileIdentity identity, MpvMediaInfo mediaInfo)
    {
        if (_cache.TryGetValue(path, out var previous)) _cachePayloadBytes -= previous.PayloadBytes;
        var bytes = mediaInfo.Streams.Sum(static stream => stream.AttachedPicture?.LongLength ?? 0);
        _cache[path] = new(identity, mediaInfo, ++_cacheSequence, bytes);
        _cachePayloadBytes += bytes;
        while (_cache.Count > MaximumCacheEntryCount || _cachePayloadBytes > MaximumCachePayloadBytes)
        {
            var oldest = _cache.MinBy(static pair => pair.Value.Sequence);
            if (!_cache.TryRemove(oldest.Key, out var removed)) break;
            _cachePayloadBytes -= removed.PayloadBytes;
        }
    }

    public void Dispose() => DisposeAsync().AsTask().GetAwaiter().GetResult();

    public ValueTask DisposeAsync()
    {
        lock (_disposeLock) return new(_disposeTask ??= DisposeCoreAsync());
    }

    private async Task DisposeCoreAsync()
    {
        _disposed = true;
        _lifetime.Cancel();
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            // Cancellation wakes queued requests; acquiring the gate confirms that the native
            // worker and any cover request released their source handles before service shutdown.
            _cache.Clear();
            _cachePayloadBytes = 0;
        }
        finally
        {
            _gate.Release();
            _lifetime.Dispose();
        }
    }

    private readonly record struct FileIdentity(long Length, DateTime LastWriteTimeUtc);
    private readonly record struct CacheEntry(FileIdentity Identity, MpvMediaInfo MediaInfo, long Sequence, long PayloadBytes);
    private sealed record NativeSnapshot(object? Tracks, object? Video, object? Audio, object? Duration, object? FileFormat, object? Tags);
}
