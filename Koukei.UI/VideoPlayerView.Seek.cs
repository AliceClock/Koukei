using Koukei.Video;
using Koukei.UI.Controls;
using Koukei.UI.Helpers;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Windows.Storage;

namespace Koukei.UI;

public sealed partial class VideoPlayerView
{
    private static readonly TimeSpan SeekPreviewDebounceDelay = TimeSpan.FromMilliseconds(150);
    private const int MaximumSeekPreviewCacheEntries = 48;

    private readonly Dictionary<int, string> _seekPreviewCache = [];
    private readonly Queue<int> _seekPreviewCacheOrder = new();
    private bool _isSeeking;
    private CancellationTokenSource? _seekPreviewCancellation;
    private string? _seekPreviewDisplayedPath;
    private string? _seekPreviewImageLoadingPath;
    private long _seekPreviewRequestId;
    private long _seekPreviewImageLoadRequestId;
    private bool _isSeekPreviewPointerActive;
    private int _seekPreviewDisplayedBucket = -1;
    private int _seekPreviewImageLoadingBucket = -1;
    private int _seekPreviewRequestedBucket = -1;

    private void PlaybackSeekBar_SeekStarted(object? sender, EventArgs args)
    {
        if (!CanSeekCurrentMedia())
        {
            PlaybackSeekBar.CancelSeek();
            return;
        }

        NotifyPlayerInteraction();
        _isSeeking = true;
    }

    private void PlaybackSeekBar_SeekCanceled(object? sender, EventArgs args)
    {
        _isSeeking = false;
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
        if (!CanSeekCurrentMedia() || !double.IsFinite(value))
        {
            return;
        }

        NotifyPlayerInteraction();
        await ExecutePlaybackCommandAsync(() => _player.SeekAbsoluteAsync(value));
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

    private void PlaybackSeekBar_PreviewRequested(
        object? sender,
        PlayerSeekBarPreviewRequestedEventArgs args)
    {
        if (_isClosed ||
            _isClosing ||
            string.IsNullOrWhiteSpace(_currentMediaPath) ||
            _currentVideoPixelWidth <= 0 ||
            _currentVideoPixelHeight <= 0 ||
            _playbackState.Duration <= 0)
        {
            HideSeekPreview();
            return;
        }

        _isSeekPreviewPointerActive = true;
        SeekPreviewTimeText.Text = FormatTime(args.Value);
        PositionSeekPreview(args.HorizontalPosition);
        SeekPreviewPopup.Visibility = Visibility.Visible;

        var bucket = GetSeekPreviewBucket(args.Value, _playbackState.Duration);
        if (_seekPreviewRequestedBucket != bucket)
        {
            CancelSeekPreviewImageLoad();
        }

        if (_seekPreviewCache.TryGetValue(bucket, out var cachedPath) && File.Exists(cachedPath))
        {
            CancelSeekPreviewRequest();
            _seekPreviewRequestedBucket = bucket;
            ShowSeekPreviewImage(cachedPath, bucket);
            return;
        }

        if (_seekPreviewRequestedBucket == bucket &&
            _seekPreviewCancellation is { IsCancellationRequested: false })
        {
            return;
        }

        _seekPreviewRequestedBucket = bucket;
        UpdateSeekPreviewLoadingVisuals();
        ScheduleSeekPreviewGeneration(_currentMediaPath, bucket);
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

    private static int GetSeekPreviewBucket(double position, double duration)
    {
        var interval = duration switch
        {
            <= 10 * 60 => 2,
            <= 60 * 60 => 5,
            _ => 10
        };
        var clampedPosition = Math.Clamp(position, 0, duration);
        var snappedPosition = Math.Round(clampedPosition / interval) * interval;
        return (int)Math.Clamp(snappedPosition, 0, Math.Ceiling(duration));
    }

    private void ScheduleSeekPreviewGeneration(string mediaPath, int bucket)
    {
        CancelSeekPreviewRequest();

        var cancellation = new CancellationTokenSource();
        _seekPreviewCancellation = cancellation;
        var requestId = ++_seekPreviewRequestId;
        _ = GenerateSeekPreviewAsync(
            mediaPath,
            bucket,
            requestId,
            cancellation.Token);
    }

    private async Task GenerateSeekPreviewAsync(
        string mediaPath,
        int bucket,
        long requestId,
        CancellationToken cancellationToken)
    {
        string? thumbnailPath = null;
        try
        {
            await Task.Delay(SeekPreviewDebounceDelay, cancellationToken).ConfigureAwait(false);
            var outputPath = PlayerArtworkCache.GetPath(mediaPath, $"seek-{bucket}");
            if (File.Exists(outputPath)) thumbnailPath = outputPath;
            else thumbnailPath = await _thumbnailService.CreateVideoThumbnailAtAsync(
                mediaPath, outputPath, TimeSpan.FromSeconds(bucket), cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return;
        }
        catch
        {
            thumbnailPath = null;
        }

        _ = DispatcherQueue.TryEnqueue(() => CompleteSeekPreviewRequest(
            mediaPath,
            bucket,
            requestId,
            thumbnailPath));
    }

    private void CompleteSeekPreviewRequest(
        string mediaPath,
        int bucket,
        long requestId,
        string? thumbnailPath)
    {
        if (requestId != _seekPreviewRequestId)
        {
            return;
        }

        _seekPreviewCancellation?.Dispose();
        _seekPreviewCancellation = null;

        if (_isClosed ||
            !_isSeekPreviewPointerActive ||
            bucket != _seekPreviewRequestedBucket ||
            !string.Equals(mediaPath, _currentMediaPath, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(thumbnailPath) || !File.Exists(thumbnailPath))
        {
            UpdateSeekPreviewLoadingVisuals(isRequestComplete: true);
            return;
        }

        CacheSeekPreview(bucket, thumbnailPath);
        ShowSeekPreviewImage(thumbnailPath, bucket);
    }

    private void CacheSeekPreview(int bucket, string thumbnailPath)
    {
        if (_seekPreviewCache.ContainsKey(bucket))
        {
            _seekPreviewCache[bucket] = thumbnailPath;
            return;
        }

        _seekPreviewCache[bucket] = thumbnailPath;
        _seekPreviewCacheOrder.Enqueue(bucket);
        while (_seekPreviewCache.Count > MaximumSeekPreviewCacheEntries &&
               _seekPreviewCacheOrder.TryDequeue(out var expiredBucket))
        {
            _seekPreviewCache.Remove(expiredBucket);
        }
    }

    private void ShowSeekPreviewImage(string thumbnailPath, int bucket)
    {
        var fullPath = Path.GetFullPath(thumbnailPath);
        if (_seekPreviewDisplayedBucket == bucket &&
            string.Equals(_seekPreviewDisplayedPath, fullPath, StringComparison.OrdinalIgnoreCase) &&
            SeekPreviewImage.Source is not null)
        {
            if (_seekPreviewImageLoadingBucket >= 0)
            {
                CancelSeekPreviewImageLoad();
            }

            SeekPreviewPlaceholderIcon.Visibility = Visibility.Collapsed;
            SetSeekPreviewLoading(false);
            return;
        }

        if (_seekPreviewImageLoadingBucket == bucket &&
            string.Equals(_seekPreviewImageLoadingPath, fullPath, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        var requestId = ++_seekPreviewImageLoadRequestId;
        _seekPreviewImageLoadingBucket = bucket;
        _seekPreviewImageLoadingPath = fullPath;
        UpdateSeekPreviewLoadingVisuals();
        _ = LoadSeekPreviewImageAsync(fullPath, bucket, requestId);
    }

    private async Task LoadSeekPreviewImageAsync(
        string thumbnailPath,
        int bucket,
        long requestId)
    {
        BitmapImage? bitmap = null;
        try
        {
            var file = await StorageFile.GetFileFromPathAsync(thumbnailPath);
            using var stream = await file.OpenReadAsync();
            bitmap = new BitmapImage
            {
                DecodePixelWidth = 320
            };
            await bitmap.SetSourceAsync(stream);
        }
        catch
        {
            // A failed preview must not replace the last successfully displayed frame.
        }

        if (requestId != _seekPreviewImageLoadRequestId ||
            bucket != _seekPreviewRequestedBucket ||
            !_isSeekPreviewPointerActive ||
            _isClosed ||
            _isClosing)
        {
            return;
        }

        _seekPreviewImageLoadingBucket = -1;
        _seekPreviewImageLoadingPath = null;
        if (bitmap is null)
        {
            UpdateSeekPreviewLoadingVisuals(isRequestComplete: true);
            return;
        }

        // The bitmap is fully prepared before replacing Source, so the previous
        // thumbnail remains visible until the next one can be shown atomically.
        SeekPreviewImage.Source = bitmap;
        _seekPreviewDisplayedBucket = bucket;
        _seekPreviewDisplayedPath = thumbnailPath;
        SeekPreviewPlaceholderIcon.Visibility = Visibility.Collapsed;
        SetSeekPreviewLoading(false);
    }

    private void UpdateSeekPreviewLoadingVisuals(bool isRequestComplete = false)
    {
        var hasDisplayedImage = SeekPreviewImage.Source is not null;
        SeekPreviewPlaceholderIcon.Visibility = hasDisplayedImage
            ? Visibility.Collapsed
            : Visibility.Visible;
        SetSeekPreviewLoading(!isRequestComplete && !hasDisplayedImage);
    }

    private void SetSeekPreviewLoading(bool isLoading)
    {
        SeekPreviewLoadingIndicator.IsActive = isLoading;
        SeekPreviewLoadingIndicator.Visibility = isLoading
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private void HideSeekPreview()
    {
        _isSeekPreviewPointerActive = false;
        CancelSeekPreviewRequest();
        CancelSeekPreviewImageLoad();
        _seekPreviewRequestedBucket = -1;
        _seekPreviewDisplayedBucket = -1;
        _seekPreviewDisplayedPath = null;
        SeekPreviewPopup.Visibility = Visibility.Collapsed;
        SeekPreviewImage.Source = null;
        SeekPreviewPlaceholderIcon.Visibility = Visibility.Visible;
        SetSeekPreviewLoading(false);
    }

    private void CancelSeekPreviewImageLoad()
    {
        ++_seekPreviewImageLoadRequestId;
        _seekPreviewImageLoadingBucket = -1;
        _seekPreviewImageLoadingPath = null;
    }

    private void CancelSeekPreviewRequest()
    {
        _seekPreviewRequestId++;
        _seekPreviewCancellation?.Cancel();
        _seekPreviewCancellation?.Dispose();
        _seekPreviewCancellation = null;
    }

    private void ResetSeekPreviewSession()
    {
        HideSeekPreview();
        _seekPreviewCache.Clear();
        _seekPreviewCacheOrder.Clear();
        _ = ReleaseSeekPreviewResourcesSafelyAsync();

    }

    private async Task ReleaseSeekPreviewResourcesSafelyAsync()
    {
        try
        {
            await _thumbnailService.ReleaseSeekPreviewResourcesAsync().ConfigureAwait(false);
        }
        catch
        {
            // Preview cleanup is best-effort during media transitions and window close.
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
        await ExecutePlaybackCommandAsync(() => _player.SeekAbsoluteAsync(args.Chapter.StartTime));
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
