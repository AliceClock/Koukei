using Koukei.Mpv;

namespace Koukei.Video;

/// <summary>Rows of tightly packed BGRA pixels, independent of mpv's native buffer.</summary>
public sealed record VideoPreviewFrame(double Target, double Position, bool IsExact,
    int Width, int Height, ReadOnlyMemory<byte> Pixels)
{
    public bool Matches(double target) => IsExact &&
        (Math.Abs(Target - target) < .000001 || Math.Abs(Position - target) < .000001);
}

/// <summary>One source, one pixel size and a bounded in-memory frame cache.</summary>
public sealed class VideoPreviewSession : IAsyncDisposable
{
    private const int ByteLimit = 24 * 1024 * 1024;
    private const int FrameLimit = 128;
    private const int DecoderIdleMs = 30_000;
    private readonly LinkedList<VideoPreviewFrame> _frames = new();
    private readonly MpvSeekPreviewThumbnailGenerator _generator;
    private readonly string _path;
    private readonly Timer _idle;
    private (long Length, long Modified)? _stamp;
    private int _bytes;
    private bool _disposed;

    public int MaximumDimension { get; }
    internal SdrMapping Mapping { get; }

    public VideoPreviewSession(string path, int maximumDimension) : this(path, maximumDimension, false) { }

    public VideoPreviewSession(string path, int maximumDimension, bool hdrSource) : this(path, maximumDimension, hdrSource, null) { }

    internal VideoPreviewSession(string path, int maximumDimension, bool hdrSource, long? streamId, SdrMapping? mapping = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maximumDimension);
        _path = Path.GetFullPath(path);
        MaximumDimension = Math.Min(maximumDimension, 384);
        Mapping = mapping ?? SdrMapping.Auto;
        _generator = new(MaximumDimension, hdrSource, streamId: streamId, mapping: Mapping);
        _idle = new Timer(state => _ = _generator.ReleaseResourcesAsync());
    }

    public VideoPreviewFrame? Find(double target, double proximity = 0)
    {
        lock (_frames)
        {
            LinkedListNode<VideoPreviewFrame>? best = null;
            for (var node = _frames.First; node != null; node = node.Next)
            {
                if (node.Value.Matches(target)) { best = node; break; }
                var distance = Math.Abs(node.Value.Position - target);
                if (proximity > 0 && distance <= proximity)
                {
                    best = node;
                    proximity = distance;
                }
            }
            if (best == null) return null;
            _frames.Remove(best);
            _frames.AddFirst(best);
            return best.Value;
        }
    }

    // Revalidate on pointer entry even for a pure cache hit. File-system work
    // stays on a worker, including for slow or disconnected network shares.
    public Task<bool> ValidateAsync() => Task.Run(() =>
    {
        var stamp = FileStamp();
        lock (_frames)
        {
            if (_disposed) return false;
            if (stamp != _stamp)
            {
                _stamp = stamp;
                _frames.Clear();
                _bytes = 0;
            }
            return stamp.HasValue;
        }
    });

    private (long, long)? FileStamp()
    {
        try
        {
            var info = new FileInfo(_path);
            return info.Exists ? (info.Length, info.LastWriteTimeUtc.Ticks) : null;
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    public async Task<VideoPreviewFrame?> CaptureAsync(double target, bool exact, CancellationToken token = default)
    {
        if (!double.IsFinite(target) || token.IsCancellationRequested) return null;
        if (!await ValidateAsync().ConfigureAwait(false)) return null;
        var cached = Find(target);
        if (cached != null) return cached;
        (long, long)? source;
        lock (_frames) source = _stamp;
        var frame = await _generator.CaptureAsync(_path, target, exact, token).ConfigureAwait(false);
        var stamp = frame == null || token.IsCancellationRequested ? null : FileStamp();
        lock (_frames)
        {
            if (_disposed) return null;
            _idle.Change(DecoderIdleMs, Timeout.Infinite);
            if (frame == null || !stamp.HasValue || stamp != source || stamp != _stamp) return null;
            // Many fast seeks can resolve to the same keyframe.
            var duplicate = _frames.First;
            while (duplicate != null && duplicate.Value.Position != frame.Position) duplicate = duplicate.Next;
            if (duplicate != null)
            {
                if (!frame.IsExact)
                {
                    _frames.Remove(duplicate);
                    _frames.AddFirst(duplicate);
                    return duplicate.Value;
                }
                _bytes -= duplicate.Value.Pixels.Length;
                _frames.Remove(duplicate);
            }
            _frames.AddFirst(frame);
            _bytes += frame.Pixels.Length;
            while (_frames.Count > FrameLimit || _bytes > ByteLimit)
            {
                _bytes -= _frames.Last!.Value.Pixels.Length;
                _frames.RemoveLast();
            }
        }
        return frame;
    }

    public async ValueTask DisposeAsync()
    {
        lock (_frames)
        {
            if (_disposed) return;
            _disposed = true;
            _frames.Clear();
            _bytes = 0;
            _idle.Dispose();
        }
        await Task.Run(_generator.Dispose).ConfigureAwait(false);
    }
}
