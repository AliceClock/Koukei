using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Koukei.UI.Helpers;
using Koukei.Mpv;
using Koukei.Video;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace Koukei.UI;

public sealed partial class MainWindow
{
    // Bound the in-memory index. The files live in the shared thumbnail cache.
    private const int ArtworkIndexLimit = 400;
    // Metadata and artwork use bounded background workers. Let playback take priority over
    // their disk access whenever playback starts or the queue changes.
    private static readonly TimeSpan ArtworkPlaybackQuietPeriod = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan ArtworkIdlePoll = TimeSpan.FromMilliseconds(500);

    // Media path -> cached artwork file, or null once a lookup found none.
    private readonly Dictionary<string, string?> _artwork = new(StringComparer.OrdinalIgnoreCase);
    private readonly LinkedList<string> _artworkRequests = new();
    private readonly HashSet<string> _artworkPending = new(StringComparer.OrdinalIgnoreCase);
    private readonly CancellationTokenSource _artworkLifetime = new();
    private bool _artworkWorkerRunning;
    private CancellationTokenSource? _artworkItemCancellation;
    private DateTime _artworkResumeAt;
    private SdrMapping _posterMapping = SdrMapping.Auto;
    private ulong _posterScreen;
    private VideoDisplayCapabilities? _posterDisplay;

    private void ArtworkWindowChanged(AppWindow sender, AppWindowChangedEventArgs args)
    {
        if ((args.DidPositionChange || args.DidSizeChange) && _options.Current.VideoColor.Displays != null &&
            sender.Presenter is not OverlappedPresenter { State: OverlappedPresenterState.Minimized })
            RefreshPosterMapping();
    }

    private void RefreshPosterMapping(bool initial = false)
    {
        var colors = _options.Current.VideoColor;
        if (colors.Displays != null)
            _posterDisplay = VideoPlayerView.ReadSettingsDisplay(AppWindow.Id, ref _posterScreen, _posterDisplay);
        var mapping = colors.ForDisplay(_posterDisplay?.MonitorKey ?? "").Mapping;
        if (_posterMapping == mapping) return;
        _posterMapping = mapping;
        if (initial) return;
        _artworkItemCancellation?.Cancel();
        if (_heroPath is { } hero && !_heroIsAudio && _artwork.TryGetValue(hero, out var old) && old == _heroArtworkPath)
        {
            _heroArtworkPath = null;
            ContinueImage.Source = null;
        }
        foreach (var path in _artwork.Keys.Where(key => !IsAudio(key)).ToArray()) _artwork.Remove(path);
        if (_heroPath != null && !_heroIsAudio && ContinueImage.Source == null) RequestArtwork(_heroPath, priority: true);
        // Keep the existing containers, scroll position and keyboard focus across displays.
        foreach (var row in _recentRows.Concat(_queueRows))
        {
            if (!row.IsVideo || row.Thumbnail == null || !string.IsNullOrWhiteSpace(row.QueueMetadata?.ThumbnailPath)) continue;
            row.Thumbnail = null;
            if ((row.QueueEntryId.HasValue ? Queue : Recent).ContainerFromItem(row) != null) RequestArtwork(row.Path);
        }
    }

    /// <summary>Settings cleared the thumbnail cache: forget the index so artwork is made again when shown.</summary>
    internal void ForgetArtwork()
    {
        _artwork.Clear();
        _heroPath = null;
        _queueRows = [];
        Queue.ItemsSource = null;
        RefreshDashboard();
    }

    // A cached file can disappear (Settings → clear cache); a missing one is simply looked up again.
    private string? ArtworkFile(string path, string? provided)
    {
        if (!string.IsNullOrWhiteSpace(provided) && File.Exists(provided)) return provided;
        if (!_artwork.TryGetValue(path, out var cached)) return null;
        if (cached is null || File.Exists(cached)) return cached;
        _artwork.Remove(path);
        return null;
    }

    private static double RowArtworkWidth(bool audio) =>
        (double)Microsoft.UI.Xaml.Application.Current.Resources[audio ? "KoukeiHomeRowArtworkHeight" : "KoukeiHomeRowArtworkWidth"];

    private double HeroArtworkWidth =>
        (double)Microsoft.UI.Xaml.Application.Current.Resources[_heroIsAudio ? "KoukeiHomeHeroArtworkHeight" : "KoukeiHomeHeroArtworkWidth"];

    private ImageSource? CachedThumbnail(string path, string? provided) => ArtworkFile(path, provided) is { } file
        ? CreateBitmap(file, RowArtworkWidth(IsAudio(path)))
        : null;

    // Decode at the displayed size, never the source resolution.
    private static BitmapImage CreateBitmap(string file, double logicalWidth) => new()
    {
        DecodePixelType = DecodePixelType.Logical,
        DecodePixelWidth = (int)Math.Ceiling(logicalWidth),
        UriSource = new Uri(file)
    };

    private void FileList_ContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (!args.InRecycleQueue && args.Item is PlayerFileRow { Thumbnail: null } row) RequestArtwork(row.Path);
    }

    /// <summary>Queues artwork for a realized row (or the hero); one item at a time, off the UI thread.</summary>
    private void RequestArtwork(string path, bool priority = false)
    {
        if (Koukei.Mpv.NetworkMedia.IsKey(path)) return;
        if (_closing || _artwork.ContainsKey(path) || !_artworkPending.Add(path)) return;
        if (priority) _artworkRequests.AddFirst(path); else _artworkRequests.AddLast(path);
        RunArtworkWorker();
    }

    /// <summary>Stops the in-flight artwork item (it is retried later) and keeps the gate free for playback.</summary>
    private void DeferArtworkForPlayback()
    {
        _artworkResumeAt = DateTime.UtcNow + ArtworkPlaybackQuietPeriod;
        _artworkItemCancellation?.Cancel();
    }

    private async void RunArtworkWorker()
    {
        if (_artworkWorkerRunning) return;
        _artworkWorkerRunning = true;
        var lifetime = _artworkLifetime.Token;
        try
        {
            while (_artworkRequests.First is { } next && !lifetime.IsCancellationRequested)
            {
                // Artwork waits while another view covers the lists or playback has just started.
                var quiet = _artworkResumeAt - DateTime.UtcNow;
                if (_view != ShellView.Home || quiet > TimeSpan.Zero)
                {
                    await Task.Delay(quiet > TimeSpan.Zero ? quiet : ArtworkIdlePoll, lifetime);
                    continue;
                }

                _artworkRequests.RemoveFirst();
                var path = next.Value;
                using var item = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
                _artworkItemCancellation = item;
                string? file = null;
                var mapping = _posterMapping;
                try { file = await Task.Run(() => LoadArtworkAsync(path, mapping, item.Token), item.Token); }
                catch (OperationCanceledException) when (item.IsCancellationRequested) { }
                catch (Exception ex) { Debug.WriteLine(ex); }
                finally { _artworkItemCancellation = null; }
                if (_closing || _closed || lifetime.IsCancellationRequested) return;
                if (item.IsCancellationRequested)
                {
                    // Deferred for playback, not failed: retry it rather than recording "no artwork".
                    _artworkRequests.AddFirst(path);
                    continue;
                }

                _artworkPending.Remove(path);
                if (_artwork.Count >= ArtworkIndexLimit) _artwork.Clear();
                _artwork[path] = file;
                if (file is not null) ApplyArtwork(path, file);
            }
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        finally { _artworkWorkerRunning = false; }
    }

    private async Task<string?> LoadArtworkAsync(string path, SdrMapping mapping, CancellationToken token)
    {
        if (!File.Exists(path)) return null;
        if (IsAudio(path))
        {
            var album = PlayerArtworkCache.GetPath(path, "album");
            if (File.Exists(album)) return album;
            var metadata = await _audioMetadata.GetMetadataAsync(path, token);
            if (metadata.AlbumArt is not { Length: > 0 } art) return null;
            // A cancelled write must never leave a truncated file that later reads as cached artwork.
            var partial = album + ".partial";
            await File.WriteAllBytesAsync(partial, art, token);
            File.Move(partial, album, overwrite: true);
            return album;
        }

        return await PlayerArtworkCache.PosterAsync(_thumbnails, path, mapping, token);
    }

    private void ApplyArtwork(string path, string file)
    {
        foreach (var row in _recentRows.Concat(_queueRows).Where(row => PathEquals(row.Path, path) && row.Thumbnail is null))
            row.Thumbnail = CreateBitmap(file, row.ArtworkWidth);
        if (PathEquals(_heroPath, path) && ContinueImage.Source is null)
        {
            _heroArtworkPath = file;
            ContinueImage.Source = CreateBitmap(file, HeroArtworkWidth);
        }
    }
}
