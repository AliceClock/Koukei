using Koukei.Application.Models;
using Koukei.Video;
using Koukei.UI.Helpers;
using Koukei.UI.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Koukei.UI;

public sealed partial class VideoPlayerView
{
    private readonly Queue<PlayerQueueItem> _videoQueueThumbnailQueue = new();
    private readonly HashSet<PlayerQueueItem> _queuedVideoQueueThumbnails = new();
    private bool _isVideoQueueThumbnailWorkerRunning;
    private CancellationTokenSource? _videoQueueThumbnailCancellation;
    private long _videoQueueThumbnailBatchId;
    private Koukei.Mpv.SdrMapping _queueMapping = Koukei.Mpv.SdrMapping.Auto;

    private void VideoMappingChanged(object? sender, EventArgs args) => DispatcherQueue.TryEnqueue(() =>
    {
        if (_isClosed || _isClosing || _player is not IVideoColorOutput output) return;
        var mapping = output.ColorStatus.Mapping;
        if (_queueMapping == mapping) return;
        _queueMapping = mapping;
        CancelVideoQueueThumbnailLoading();
        if (VideoPlaylistList.ItemsPanelRoot is not { } panel) return;
        // Rebind only realized rows. Supplied artwork and audio covers keep their original pixels.
        foreach (var row in panel.Children.OfType<ListViewItem>())
        {
            if (VideoPlaylistList.ItemFromContainer(row) is not PlayerQueueItem item) continue;
            if (item.IsVideo && string.IsNullOrWhiteSpace(item.Metadata.ThumbnailPath)) item.ReleaseThumbnailSource();
            if (item.ThumbnailSource == null && (item.IsVideo || !string.IsNullOrWhiteSpace(item.ThumbnailPath)))
                QueueVideoQueueThumbnail(item);
        }
    });

    public ObservableCollection<PlayerQueueItem> PlaybackQueue { get; } = [];

    // Compatibility alias. Both names now expose the coordinator's mixed queue.
    public ObservableCollection<PlayerQueueItem> VideoQueue => PlaybackQueue;

    private void PlaylistButton_Click(object sender, RoutedEventArgs args)
    {
        ShowVideoQueueFlyout(PlaylistButton);
    }

    private void MorePlaylistItem_Click(object sender, RoutedEventArgs args)
    {
        _ = DispatcherQueue.TryEnqueue(() => ShowVideoQueueFlyout(PlayerMoreButton));
    }

    private void ShowVideoQueueFlyout(Button anchor)
    {
        NotifyPlayerInteraction();
        RefreshPlaybackQueue();
        _videoQueueAnchor = anchor;
        VideoPlaylistFlyout.ShowAt(anchor);
    }

    private void PlaybackCoordinator_PlaybackQueueChanged(object? sender, EventArgs args)
    {
        if (_isClosed)
        {
            return;
        }

        _ = DispatcherQueue.TryEnqueue(() =>
        {
            if (!_isClosed && !_isClosing)
            {
                RefreshPlaybackQueue();
                ApplyPlaybackState(_playbackState);
            }
        });
    }

    private void PlaybackCoordinator_PlaybackOptionsChanged(object? sender, EventArgs args)
    {
        if (_isClosed)
        {
            return;
        }

        _ = DispatcherQueue.TryEnqueue(() =>
        {
            if (!_isClosed && !_isClosing)
            {
                UpdateVideoPlaybackModeControls();
            }
        });
    }

    private void RefreshPlaybackQueue()
    {
        var queue = _playbackCoordinator.PlaybackQueue;
        var previousCurrent = PlaybackQueue.FirstOrDefault(item => item.IsCurrent);
        var current = queue.FirstOrDefault(item => item.IsCurrent);
        if (current is { Kind: MediaLibraryItemKind.Video } &&
            string.Equals(current.FilePath, _currentMediaPath, StringComparison.OrdinalIgnoreCase))
        {
            ApplyDisplayedMediaTitle(current.Title, current.FilePath);
        }

        var remaining = PlaybackQueue.ToDictionary(item => item.Metadata.EntryId);
        var desired = new List<PlayerQueueItem>(queue.Count);
        foreach (var item in queue)
        {
            if (remaining.TryGetValue(item.QueueEntryId, out var row) && row.TryUpdate(item))
            {
                remaining.Remove(item.QueueEntryId);
                desired.Add(row);
            }
            else
            {
                desired.Add(new PlayerQueueItem(item));
            }
        }

        // Removing only missing rows preserves focus and scroll on neighboring items.
        if (remaining.Count > 0 && remaining.Count == PlaybackQueue.Count)
        {
            ReleaseVideoQueueThumbnails();
            PlaybackQueue.Clear();
        }
        else
        {
            foreach (var removed in remaining.Values)
            {
                PlaybackQueue.Remove(removed);
                removed.ReleaseThumbnailSource();
            }
        }
        ReconcilePlaybackQueueItems(desired);
        UpdateVideoPlaylistCount();
        UpdateVideoPlaybackModeControls();
        if (_openPlayerFlyouts.Contains(VideoPlaylistFlyout) &&
            previousCurrent?.Metadata.EntryId != current?.QueueEntryId)
        {
            ScrollVideoQueueToCurrentItem(MotionIntent.PlaybackFollow);
        }
    }

    private void ReconcilePlaybackQueueItems(IReadOnlyList<PlayerQueueItem> desiredItems)
    {
        for (var targetIndex = 0; targetIndex < desiredItems.Count; targetIndex++)
        {
            var desiredItem = desiredItems[targetIndex];
            if (targetIndex == PlaybackQueue.Count)
            {
                PlaybackQueue.Add(desiredItem);
                continue;
            }
            if (ReferenceEquals(PlaybackQueue[targetIndex], desiredItem))
            {
                continue;
            }

            var currentIndex = PlaybackQueue.IndexOf(desiredItem);
            if (currentIndex >= 0)
            {
                PlaybackQueue.Move(currentIndex, targetIndex);
            }
            else
            {
                PlaybackQueue.Insert(targetIndex, desiredItem);
            }
        }
    }

    private void UpdateVideoPlaylistCount()
    {
        SetLiveRegionText(
            VideoPlaylistCountText,
            string.Format(
                GetPlayerResourceString("PlaybackQueueSidebar_CountFormat", "{0} items"),
                PlaybackQueue.Count));
    }

    private static void SetLiveRegionText(TextBlock element, string value)
    {
        if (string.Equals(element.Text, value, StringComparison.Ordinal))
        {
            return;
        }

        element.Text = value;
        var peer = FrameworkElementAutomationPeer.FromElement(element) ??
            FrameworkElementAutomationPeer.CreatePeerForElement(element);
        peer?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    private void ApplyDisplayedMediaTitle(string? title, string filePath)
    {
        var mediaChanged = !string.Equals(
            _displayedTitleMediaPath,
            filePath,
            StringComparison.OrdinalIgnoreCase);
        _displayedTitleMediaPath = filePath;
        var resolvedTitle = string.IsNullOrWhiteSpace(title)
            ? Path.GetFileNameWithoutExtension(filePath)
            : title.Trim();
        Title = string.IsNullOrWhiteSpace(resolvedTitle)
            ? GetPlayerResourceString("PlayerWindow_DefaultTitle", "Koukei Player")
            : resolvedTitle;
        AppWindow.Title = Title;
        TitleText.Text = Title;
        TitleBarTitleText.Text = Title;
        MiniTitleText.Text = Title;
        MiniMenuTitle.Text = Title;
        ToolTipService.SetToolTip(MiniTitleText, Title);
        SetLiveRegionText(AudioTitleText, Title);
        var titleToolTipText = LongTextToolTip.CreateMediaText(Title, filePath);
        LongTextToolTip.SetText(TitleBarTitleSurface, titleToolTipText);
        LongTextToolTip.SetText(AudioTitleText, titleToolTipText);
        if (mediaChanged)
        {
            CancelMiniInteraction();
            ScreenshotFeedbackBar.IsOpen = PlaybackErrorBar.IsOpen = false;
            UpdatePauseOverlay(isPaused: false);
        }
        if (mediaChanged && _isActivated)
        {
            _ = MotionHelper.ShowAsync(
                TitleBarTitleText,
                MotionPreset.Standard,
                MotionDirection.Down,
                distance: 8);
            _ = MotionHelper.ShowAsync(
                AudioTitleText,
                MotionPreset.Standard,
                MotionDirection.Down,
                distance: 8);
        }
    }

    private void VideoPlaylistList_ContainerContentChanging(
        ListViewBase sender,
        ContainerContentChangingEventArgs args)
    {
        if (args.InRecycleQueue)
        {
            if (args.Item is PlayerQueueItem recycledItem)
            {
                DispatcherQueue.TryEnqueue(() =>
                {
                    if (VideoPlaylistList.ContainerFromItem(recycledItem) is null)
                    {
                        recycledItem.ReleaseThumbnailSource();
                    }
                });
            }

            return;
        }

        if (args.Item is not PlayerQueueItem { ThumbnailSource: null } item ||
            (!item.IsVideo && string.IsNullOrWhiteSpace(item.ThumbnailPath)) ||
            _isClosed ||
            _isClosing)
        {
            return;
        }

        QueueVideoQueueThumbnail(item);
    }

    private void QueueVideoQueueThumbnail(PlayerQueueItem item)
    {
        EnsureVideoQueueThumbnailLoadingSession();
        if (!_queuedVideoQueueThumbnails.Add(item))
        {
            return;
        }

        _videoQueueThumbnailQueue.Enqueue(item);
        StartVideoQueueThumbnailWorker();
    }

    private void StartVideoQueueThumbnailWorker()
    {
        var cancellation = _videoQueueThumbnailCancellation;
        if (_isVideoQueueThumbnailWorkerRunning ||
            cancellation is null ||
            cancellation.IsCancellationRequested ||
            _videoQueueThumbnailQueue.Count == 0 ||
            _isClosed ||
            _isClosing)
        {
            return;
        }

        _isVideoQueueThumbnailWorkerRunning = true;
        _ = ProcessVideoQueueThumbnailsAsync(
            _videoQueueThumbnailBatchId,
            cancellation.Token);
    }

    private async Task ProcessVideoQueueThumbnailsAsync(
        long batchId,
        CancellationToken cancellationToken)
    {
        try
        {
            // Container realization can occur while a queue mutation still owns the
            // playback gate. Defer even cache hits so thumbnail work never extends it.
            await Task.Yield();
            while (!cancellationToken.IsCancellationRequested &&
                batchId == _videoQueueThumbnailBatchId &&
                _videoQueueThumbnailQueue.TryDequeue(out var item))
            {
                try
                {
                    if (item.ThumbnailSource is not null ||
                        !PlaybackQueue.Contains(item) ||
                        VideoPlaylistList.ContainerFromItem(item) is null)
                    {
                        continue;
                    }

                    await LoadVideoQueueThumbnailAsync(item, batchId, cancellationToken);
                }
                finally
                {
                    _queuedVideoQueueThumbnails.Remove(item);
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        finally
        {
            _isVideoQueueThumbnailWorkerRunning = false;
            StartVideoQueueThumbnailWorker();
        }
    }

    private async Task LoadVideoQueueThumbnailAsync(
        PlayerQueueItem item,
        long batchId,
        CancellationToken cancellationToken)
    {
        try
        {
            var thumbnailPath = item.Metadata.EntryId == Guid.Empty ? item.ThumbnailPath : item.Metadata.ThumbnailPath;
            if (string.IsNullOrWhiteSpace(thumbnailPath) || !File.Exists(thumbnailPath))
            {
                if (!item.IsVideo || Koukei.Mpv.NetworkMedia.IsKey(item.FilePath)) return;
                var mapping = (_player as IVideoColorOutput)?.ColorStatus.Mapping ?? Koukei.Mpv.SdrMapping.Auto;
                thumbnailPath = await PlayerArtworkCache.PosterAsync(_thumbnailService, item.FilePath, mapping, cancellationToken);
            }

            if (cancellationToken.IsCancellationRequested ||
                batchId != _videoQueueThumbnailBatchId ||
                _isClosed ||
                _isClosing ||
                !ReferenceEquals(s_current, this) ||
                !PlaybackQueue.Contains(item) ||
                VideoPlaylistList.ContainerFromItem(item) is null)
            {
                return;
            }

            item.SetThumbnailPath(thumbnailPath);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch
        {
            // Queue thumbnails are best-effort and must never interrupt playback.
        }
    }

    private void EnsureVideoQueueThumbnailLoadingSession()
    {
        if (_videoQueueThumbnailCancellation is not null)
        {
            return;
        }

        ++_videoQueueThumbnailBatchId;
        _videoQueueThumbnailCancellation = new CancellationTokenSource();
    }

    private void CancelVideoQueueThumbnailLoading()
    {
        ++_videoQueueThumbnailBatchId;
        var cancellation = _videoQueueThumbnailCancellation;
        _videoQueueThumbnailCancellation = null;
        _videoQueueThumbnailQueue.Clear();
        _queuedVideoQueueThumbnails.Clear();
        cancellation?.Cancel();
        cancellation?.Dispose();
    }

    private void ReleaseVideoQueueThumbnails()
    {
        foreach (var item in PlaybackQueue)
        {
            item.ReleaseThumbnailSource();
        }
    }

    private async void VideoPlaylistList_ItemClick(object sender, ItemClickEventArgs args)
    {
        if (args.ClickedItem is PlayerQueueItem item)
            await PlaySelectedPlaybackQueueItemAsync(item);
    }

    private async void VideoPlaylistList_PreviewKeyDown(object sender, KeyRoutedEventArgs args)
    {
        if (args.Key != Windows.System.VirtualKey.Enter ||
            QueueRowActions.GetPlaybackTarget(args.OriginalSource) is not PlayerQueueItem item) return;

        args.Handled = true;
        await PlaySelectedPlaybackQueueItemAsync(item);
    }

    private async Task PlaySelectedPlaybackQueueItemAsync(PlayerQueueItem item)
    {
        if (!PlaybackQueue.Contains(item)) return;
        await ExecutePlaybackCommandAsync(() => Host.PlayQueueEntryAsync(item.Metadata.EntryId));
    }

    private void QueueCommands_Click(object sender, RoutedEventArgs args) =>
        Host.ShowQueueCommands((FrameworkElement)sender);

    private void VideoQueueMoreButton_Click(object sender, RoutedEventArgs args)
    {
        if (sender is Button { DataContext: PlayerQueueItem item } anchor)
            QueueRowActions.ShowMenu(anchor, item.Metadata.EntryId, RemovePlaybackQueueItemAsync);
    }

    private Task RemovePlaybackQueueItemAsync(Guid queueEntryId) =>
        ExecutePlaybackCommandAsync(() => _playbackCoordinator.RemoveQueueItemAsync(queueEntryId));

    private void ScrollVideoQueueToCurrentItem(MotionIntent intent)
    {
        if (_isClosed || _isClosing)
        {
            return;
        }

        _ = DispatcherQueue.TryEnqueue(() =>
        {
            var currentItem = PlaybackQueue.FirstOrDefault(item => item.IsCurrent);
            if (_isClosed ||
                _isClosing ||
                !_openPlayerFlyouts.Contains(VideoPlaylistFlyout) ||
                currentItem is null)
            {
                return;
            }

            MotionHelper.BringIntoView(
                VideoPlaylistList,
                currentItem,
                intent,
                ScrollIntoViewAlignment.Leading,
                verticalAlignmentRatio: 0);
        });
    }
}
