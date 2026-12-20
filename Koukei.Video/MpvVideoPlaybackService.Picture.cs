namespace Koukei.Video;

public sealed partial class MpvVideoPlaybackService
{
    private volatile VideoRenderOptions _renderOptions = new();
    private Dictionary<string, string> _appliedRendering = new();
    private volatile VideoTransform _transform = new();
    internal VideoTransform Transform => _transform;

    internal Task SetRenderingAsync(VideoRenderOptions options, CancellationToken token = default) =>
        ExecuteAsync(() =>
        {
            lock (_colorGate)
            {
                if (_renderOptions == options) return;
                var next = options.Normalize();
                if (_isInitialized && !_isShutdown) ApplyRendering(next, _colorStatus.Hdr10);
                _renderOptions = next;
            }
        }, token);

    private void ApplyRendering(VideoRenderOptions options, bool hdr)
    {
        var next = options.Properties(_monitor, hdr);
        ChangeProperties(_appliedRendering, next);
        _appliedRendering = next;
    }

    private void ChangeProperties(Dictionary<string, string> previous, Dictionary<string, string> next)
    {
        var applied = new Stack<string>();
        try
        {
            foreach (var (key, value) in next)
            {
                if (previous.GetValueOrDefault(key) == value) continue;
                Property(key, value);
                applied.Push(key);
            }
        }
        catch
        {
            foreach (var key in applied) Property(key, previous.GetValueOrDefault(key, ""));
            throw;
        }
    }

    private void ApplyTransform(VideoTransform next)
    {
        if (next == _transform) return;
        ChangeProperties(_transform.Properties(), next.Properties());
        _transform = next;
        _renderer?.RequestRedraw();
    }

    internal Task SetTransformAsync(Guid session, VideoTransform transform) => ExecuteAsync(() =>
    {
        if (session == SessionId && _isInitialized && !_isShutdown) ApplyTransform(transform);
    }, CancellationToken.None);

    internal async Task<CapturedPicture> CaptureCropSourceAsync(Guid session, CancellationToken token = default)
    {
        var (file, position) = await ExecuteAsync(() =>
        {
            RequireVideoSession(session);
            return (_currentFilePath!, TryGetPropertyDouble(_handle, "time-pos", out var time) ? time : 0);
        }, token).ConfigureAwait(false);
        var result = await MpvSeekPreviewThumbnailGenerator.ReadCropSourceAsync(file, position, token).ConfigureAwait(false);
        if (session != SessionId || token.IsCancellationRequested) throw new OperationCanceledException(token);
        return result ?? throw new InvalidDataException("Cannot decode video frame for cropping.");
    }

    // Use one clean source frame on request. Ignore dark scenes, subtitles and asymmetric masks.
    internal static string DetectBars(CapturedPicture frame)
    {
        var (width, height, pixels) = frame;
        if (width < 32 || height < 32) return "";
        bool DarkLine(int index, bool row)
        {
            int lit = 0, samples = 0;
            var length = row ? width : height;
            for (int p = 0; p < length; p += Math.Max(1, length / 256))
            {
                var i = 4 * (row ? index * width + p : p * width + index);
                if (pixels[i] > 24 || pixels[i + 1] > 24 || pixels[i + 2] > 24) lit++;
                samples++;
            }
            return lit * 100 < samples * 2;
        }
        int Border(int length, bool row)
        {
            int first = 0, last = 0, max = length / 3;
            while (first < max && DarkLine(first, row)) first++;
            while (last < max && DarkLine(length - 1 - last, row)) last++;
            if (first == max || last == max || Math.Abs(first - last) > Math.Max(4, length / 100)) return 0;
            return Math.Min(first, last) & ~1;
        }
        var x = Border(width, false);
        var y = Border(height, true);
        return x + y == 0 ? "" : $"{width - 2 * x}x{height - 2 * y}+{x}+{y}";
    }
}
