using Koukei.Video;
using Koukei.UI.Controls;
using Koukei.UI.Helpers;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading;
using System.Threading.Tasks;

namespace Koukei.UI;

public sealed partial class VideoPlayerView
{
    private const int PreviewIntervalMs = 40;
    private const int PreviewSettleMs = 80;
    private const double NearbyKeyframeSeconds = .75;
    private VideoPreviewSession? _previewSession;
    private Task? _previewWarmup;
    private CancellationTokenSource? _previewGesture;
    private VideoPreviewFrame? _displayedPreview;
    private WriteableBitmap? _previewBitmap;
    private bool _previewRunning;
    private bool _previewValidated;
    private double _previewTarget;
    private long _previewMovedAt;
    private long _previewMissingAt;
    private int _previewDirection;
    private int _previewTurn;
    private bool _isSeeking;

    private void PlaybackSeekBar_SeekStarted(object? sender, EventArgs args)
    {
        if (!CanSeekCurrentMedia())
        {
            PlaybackSeekBar.CancelSeek();
            return;
        }

        _isSeeking = true;
        BeginDragPause();
        NotifyPlayerInteraction();
    }

    private void PlaybackSeekBar_SeekCanceled(object? sender, EventArgs args)
    {
        _isSeeking = false;
        _ = EndDragPauseAsync(_dragSession, _dragGeneration);
        SchedulePlayerChromeAutoHide();
    }

    private async void PlaybackSeekBar_SeekCompleted(
        object? sender,
        PlayerSeekBarSeekCompletedEventArgs args)
    {
        await CommitSeekBarValueAsync(args.Value);
    }

    private async Task CommitSeekBarValueAsync(double value)
    {
        if (!_isSeeking)
        {
            return;
        }

        _isSeeking = false;
        NotifyPlayerInteraction();
        var session = _dragSession;
        var generation = _dragGeneration;
        try
        {
            if (CanSeekCurrentMedia() && double.IsFinite(value) && session == _player.SessionId)
                await ExecutePlaybackCommandAsync(() => JumpAsync(value, expected: session));
        }
        finally { await EndDragPauseAsync(session, generation); }
    }

    private void PlaybackSeekBar_ValueChanged(
        object? sender,
        PlayerSeekBarValueChangedEventArgs args)
    {
        if (_isUpdatingPlaybackControls || !_isSeeking)
        {
            return;
        }

        CurrentTimeText.Text = FormatTime(args.NewValue);
    }

    private VideoPreviewSession? GetPreviewSession()
    {
        if (_playbackState.Network != null || !Interaction.Preview || _isMiniMode || !CanSeekCurrentMedia() ||
            string.IsNullOrWhiteSpace(_currentMediaPath) || _currentVideoPixelWidth <= 0 || _currentVideoPixelHeight <= 0)
            return null;

        var size = Math.Clamp((int)Math.Ceiling(192 * (RootPanel.XamlRoot?.RasterizationScale ?? 1)), 192, 384);
        var color = (_player as IVideoColorOutput)?.ColorStatus;
        var mapping = color?.Mapping ?? Koukei.Mpv.SdrMapping.Auto;
        if (_previewSession != null && (_previewSession.MaximumDimension != size || _previewSession.Mapping != mapping))
            ResetSeekPreviewSession();
        return _previewSession ??= new VideoPreviewSession(_currentMediaPath, size,
            color?.Source is VideoTransfer.Pq or VideoTransfer.Hlg, _previewStreamId, mapping);
    }

    // Only the narrow strip just above the timeline primes a nearby keyframe.
    // Entering the commands row (volume, subtitles, etc.) costs nothing.
    private void WarmSeekPreview(Windows.Foundation.Point point)
    {
        if (point.Y is < -24 or >= 0 || point.X < 0 || point.X > PlaybackSeekBar.ActualWidth ||
            !PlaybackSeekBar.IsEnabled || GetPreviewSession() is not { } session) return;

        _previewWarmup = session.CaptureAsync(PlaybackSeekBar.ValueAt(point.X), exact: false);
    }

    private void PlaybackSeekBar_PreviewRequested(
        object? sender,
        PlayerSeekBarPreviewRequestedEventArgs args)
    {
        if (!double.IsFinite(args.Value) || GetPreviewSession() is not { } session)
        {
            HideSeekPreview();
            return;
        }

        var target = Math.Clamp(args.Value, 0, _playbackState.Duration);
        PositionSeekPreview(args.HorizontalPosition);
        SeekPreviewPopup.Visibility = Visibility.Visible;

        var first = _previewGesture == null;
        if (first)
        {
            _previewGesture = new CancellationTokenSource();
        }
        else
        {
            if (target == _previewTarget) return;
            var direction = Math.Sign(target - _previewTarget);
            if (_previewDirection != 0 && direction != _previewDirection) _previewTurn++;
            _previewDirection = direction;
        }
        _previewTarget = target;
        _previewMovedAt = Stopwatch.GetTimestamp();
        var cached = _previewValidated ? session.Find(target, PreviewProximity()) : null;
        DisplayPreview(cached);
        if (!_previewRunning && cached?.Matches(target) != true)
            _ = PumpPreviewAsync(session, first, _previewGesture!.Token);
    }

    private void PlaybackSeekBar_PreviewDismissed(object? sender, EventArgs args)
    {
        HideSeekPreview();
    }

    private void PositionSeekPreview(double horizontalPosition)
    {
        if (SeekPreviewLayer.ActualWidth <= 0)
        {
            return;
        }

        var seekBarOrigin = PlaybackSeekBar.TransformToVisual(SeekPreviewLayer).TransformPoint(
            new Windows.Foundation.Point(horizontalPosition, 0));
        const double edgeMargin = 8;
        const double verticalGap = 8;
        var popupWidth = SeekPreviewPopup.Width;
        var popupHeight = SeekPreviewPopup.Height;
        var maximumLeft = Math.Max(edgeMargin, SeekPreviewLayer.ActualWidth - popupWidth - edgeMargin);
        var left = Math.Clamp(seekBarOrigin.X - popupWidth / 2, edgeMargin, maximumLeft);
        var top = Math.Max(edgeMargin, seekBarOrigin.Y - popupHeight - verticalGap);

        Canvas.SetLeft(SeekPreviewPopup, left);
        Canvas.SetTop(SeekPreviewPopup, top);
    }

    // Allow a few seconds for GOP spacing and a small fraction of a long timeline.
    private double PreviewProximity() => Math.Min(_playbackState.Duration * .15,
        Math.Clamp(_playbackState.Duration * .015, 3, 60));

    // The UI dispatcher owns the target. A move only replaces it, never queues
    // a second decoder job or cancels a useful intermediate frame mid-seek.
    private async Task PumpPreviewAsync(VideoPreviewSession session, bool first, CancellationToken token)
    {
        _previewRunning = true;
        var initial = _previewTarget;
        long lastFast = 0;
        double lastFastTarget = double.NaN;
        try
        {
            if (!_previewValidated)
            {
                if (_previewWarmup != null)
                {
                    await _previewWarmup;
                    if (token.IsCancellationRequested) return;
                    _previewWarmup = null;
                }
                var valid = await session.ValidateAsync();
                if (token.IsCancellationRequested || !valid) return;
                _previewValidated = true;
                DisplayPreview(session.Find(_previewTarget, PreviewProximity()));
            }
            while (!token.IsCancellationRequested)
            {
                var target = _previewTarget;
                var turn = _previewTurn;
                if (_displayedPreview?.Matches(target) == true) break;

                var idle = Stopwatch.GetElapsedTime(_previewMovedAt).TotalMilliseconds;
                var exact = (first && initial == target) || idle >= PreviewSettleMs;
                first = false;
                if (!exact)
                {
                    var delay = PreviewIntervalMs - Stopwatch.GetElapsedTime(lastFast).TotalMilliseconds;
                    // A small move already has a better match than a typical GOP boundary.
                    if (lastFastTarget == target || _displayedPreview != null &&
                        Math.Abs(_displayedPreview.Position - target) < NearbyKeyframeSeconds)
                        delay = PreviewIntervalMs;
                    if (delay > 0)
                    {
                        await Task.Delay((int)Math.Ceiling(Math.Min(PreviewSettleMs - idle, delay)), token);
                        continue;
                    }
                    lastFast = Stopwatch.GetTimestamp();
                    lastFastTarget = target;
                }

                var frame = await session.CaptureAsync(target, exact, token);
                if (token.IsCancellationRequested) return;
                if (exact && target == _previewTarget)
                {
                    DisplayPreview(frame);
                    break;
                }
                if (frame != null && turn == _previewTurn &&
                    _displayedPreview?.Matches(_previewTarget) != true &&
                    Math.Abs(frame.Position - _previewTarget) <= PreviewProximity() &&
                    (_displayedPreview == null ||
                        Math.Abs(frame.Position - _previewTarget) <= Math.Abs(_displayedPreview.Position - _previewTarget)))
                    DisplayPreview(frame);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            Debug.WriteLine($"Preview unavailable: {ex.Message}");
            if (!token.IsCancellationRequested) DisplayPreview(null);
        }
        finally
        {
            if (!token.IsCancellationRequested)
            {
                _previewRunning = false;
                SetSeekPreviewLoading(false);
            }
        }
    }

    private async Task ShowPreviewProgressAsync(long since, CancellationToken token)
    {
        try
        {
            await Task.Delay(120, token);
            if (!token.IsCancellationRequested && _previewRunning && since == _previewMissingAt)
                SetSeekPreviewLoading(true);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    private void DisplayPreview(VideoPreviewFrame? frame)
    {
        var approximate = frame != null && !frame.Matches(_previewTarget);
        SeekPreviewTimeText.Text = (approximate ? "≈ " : "") + FormatTime(_previewTarget);
        if (frame == null && _previewMissingAt == 0)
        {
            _previewMissingAt = Stopwatch.GetTimestamp();
            _ = ShowPreviewProgressAsync(_previewMissingAt, _previewGesture!.Token);
        }
        if (ReferenceEquals(_displayedPreview, frame)) return;
        _displayedPreview = frame;
        if (frame == null)
        {
            SeekPreviewImage.Source = null;
            SeekPreviewPlaceholderIcon.Visibility = Visibility.Visible;
            return;
        }
        if (_previewBitmap == null || _previewBitmap.PixelWidth != frame.Width || _previewBitmap.PixelHeight != frame.Height)
            _previewBitmap = new WriteableBitmap(frame.Width, frame.Height);
        using (var stream = _previewBitmap.PixelBuffer.AsStream()) stream.Write(frame.Pixels.Span);
        _previewBitmap.Invalidate();
        SeekPreviewImage.Source = _previewBitmap;
        _previewMissingAt = 0;
        SetSeekPreviewLoading(false);
    }

    private void SetSeekPreviewLoading(bool isLoading)
    {
        SeekPreviewPlaceholderIcon.Visibility = !isLoading && _displayedPreview == null
            ? Visibility.Visible : Visibility.Collapsed;
        SeekPreviewLoadingIndicator.IsActive = isLoading;
        SeekPreviewLoadingIndicator.Visibility = isLoading
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private void HideSeekPreview()
    {
        _previewGesture?.Cancel();
        _previewGesture?.Dispose();
        _previewGesture = null;
        _previewRunning = false;
        _previewValidated = false;
        _previewDirection = 0;
        _previewMissingAt = 0;
        _displayedPreview = null;
        SeekPreviewPopup.Visibility = Visibility.Collapsed;
        SeekPreviewImage.Source = null;
        SetSeekPreviewLoading(false);
    }

    private void ResetSeekPreviewSession()
    {
        HideSeekPreview();
        _previewWarmup = null;
        _previewBitmap = null;
        if (_previewSession is { } old)
        {
            _previewSession = null;
            _ = old.DisposeAsync();
        }
    }

    private async void PlaybackSeekBar_ChapterInvoked(
        object? sender,
        PlayerSeekBarChapterInvokedEventArgs args)
    {
        if (!CanSeekCurrentMedia() || !double.IsFinite(args.Chapter.StartTime))
        {
            return;
        }

        NotifyPlayerInteraction();
        await ExecutePlaybackCommandAsync(() => JumpAsync(args.Chapter.StartTime));
    }

    private void PlayerWindow_ChaptersChanged(object? sender, VideoChaptersChangedEventArgs args)
    {
        if (_isClosed)
        {
            return;
        }

        _ = DispatcherQueue.TryEnqueue(() =>
        {
            if (args.SessionId != _player.SessionId) return;
            if (_isClosed)
            {
                return;
            }

            var chapters = args.Chapters
                .Select(chapter => new PlayerSeekBarChapter(
                    chapter.StartTime,
                    string.IsNullOrWhiteSpace(chapter.Title)
                        ? string.Format(
                            GetPlayerResourceString("PlayerChapter_DefaultTitle", "Chapter {0}"),
                            chapter.Index + 1)
                        : chapter.Title.Trim()))
                .ToArray();
            _chapterList = chapters;
            PlaybackSeekBar.SetChapters(chapters);
        });
    }
}
