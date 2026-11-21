using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Koukei.Application.Models;
using Koukei.UI.Controls;
using Koukei.UI.Pages;
using Koukei.UI.Services;
using KoukeiSonar.Exchange;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.AppLifecycle;
using Windows.ApplicationModel.Activation;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace Koukei.UI;

public sealed partial class MainWindow : Window
{
    private static readonly string[] AudioExtensions = [".aac", ".aif", ".aiff", ".alac", ".ape", ".dsf", ".dff",
        ".flac", ".m4a", ".mka", ".mp3", ".oga", ".ogg", ".opus", ".wav", ".wma", ".wv"];
    private static readonly string[] VideoExtensions = [".avi", ".flv", ".m2ts", ".m4v", ".mkv", ".mov", ".mp4",
        ".mpeg", ".mpg", ".mts", ".ogv", ".rmvb", ".ts", ".vob", ".webm", ".wmv"];
    private readonly PlaybackCoordinator _player = App.Services.GetRequiredService<PlaybackCoordinator>();
    private readonly PlaybackExchange _exchange = App.Services.GetRequiredService<PlaybackExchange>();
    private readonly PlayerHistory _history = App.Services.GetRequiredService<PlayerHistory>();
    private readonly AudioPlayerSession _audio = App.Services.GetRequiredService<AudioPlayerSession>();
    private readonly SystemMediaSession _systemMedia;
    private readonly PlaybackPowerSession _power;
    private readonly SemaphoreSlim _requests = new(1, 1);
    private readonly HashSet<Guid> _requestsAccepted = [];
    private bool _closing;
    private bool _closed;
    private bool _readyToClose;
    private Guid? _shownAudioEntry;

    public MainWindow()
    {
        InitializeComponent();
        _audio.Start(DispatcherQueue);
        _systemMedia = new SystemMediaSession(WindowNative.GetWindowHandle(this), DispatcherQueue, _player, _audio);
        _power = new PlaybackPowerSession(DispatcherQueue, _player, _audio);
        _player.PlaybackQueueChanged += QueueChanged;
        AppWindow.Closing += WindowClosing;
        Recent.ItemsSource = _history.ReadRecent();
    }

    internal async void AcceptActivation(AppActivationArguments activation)
    {
        if (_closing || _closed) return;
        try
        {
            switch (activation.Data)
            {
                case IFileActivatedEventArgs files:
                    Activate();
                    await PlayLocalAsync(files.Files.OfType<StorageFile>().Select(file => file.Path));
                    break;
                case IProtocolActivatedEventArgs protocol when PlaybackExchange.TryReadActivation(protocol.Uri, out var id):
                    Activate();
                    await RunAsync(() => PlayRequestAsync(id));
                    break;
                case IProtocolActivatedEventArgs:
                    ReportError(new InvalidDataException("Invalid playback activation."));
                    break;
                default:
                    Activate();
                    break;
            }
        }
        catch (Exception ex) { ReportError(ex); }
    }

    private async Task PlayRequestAsync(Guid id)
    {
        if (_requestsAccepted.Contains(id)) return;
        var request = await _exchange.ReadRequestAsync(id);
        var entries = request.Items.Select((item, index) => (item, index)).Where(pair => File.Exists(pair.item.Path)).ToArray();
        if (entries.Length == 0)
            throw new FileNotFoundException("None of the files in the requested queue are available.");

        var start = Array.FindIndex(entries, pair => pair.index >= request.StartIndex);
        if (start < 0) start = entries.Length - 1;
        var playable = entries.Select(pair =>
        {
            var item = pair.item;
            return new PlaybackQueueEntry(item.Part?.MediaId, item.Title, item.Path,
                (MediaLibraryItemKind)item.Kind, item.Artist, item.Album, item.Artwork, ToPosition(item.PositionTicks),
                item.Attachment, item.AudioTrack, item.SubtitleTrack, item.DisableSubtitles, item.Part?.FileId,
                item.Subtitles, item.Part?.PartId, item.Part?.VersionId, item.SequenceId)
            { QueueEntryId = item.EntryId, RequestId = request.Id };
        }).ToArray();
        if (request.Append) await _player.EnqueuePlaylistAsync(playable);
        else await _player.PlayPlaylistAsync(playable, start);
        _requestsAccepted.Add(id);
        if (entries.Length != request.Items.Length)
            ShowNotice($"{request.Items.Length - entries.Length} unavailable files were skipped.", InfoBarSeverity.Warning);
    }

    private Task PlayLocalAsync(IEnumerable<string> paths) => RunAsync(async () =>
    {
        var recent = _history.ReadRecent().ToDictionary(item => item.Path, StringComparer.OrdinalIgnoreCase);
        var entries = new List<PlaybackQueueEntry>();
        foreach (var path in paths.Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var ext = Path.GetExtension(path);
            var kind = AudioExtensions.Contains(ext, StringComparer.OrdinalIgnoreCase) ? MediaLibraryItemKind.Audio
                : VideoExtensions.Contains(ext, StringComparer.OrdinalIgnoreCase) ? MediaLibraryItemKind.Video : MediaLibraryItemKind.Unknown;
            if (kind == MediaLibraryItemKind.Unknown || !File.Exists(path)) continue;
            var position = recent.TryGetValue(path, out var item) ? ToPosition(item.PositionTicks) : null;
            entries.Add(new(null, Path.GetFileNameWithoutExtension(path), path, kind, PlaybackPosition: position));
        }

        if (entries.Count == 0) throw new FileNotFoundException("No supported audio or video files are available.");
        await _player.PlayPlaylistAsync(entries);
    });

    private static TimeSpan? ToPosition(long? ticks) => ticks is > 0 ? TimeSpan.FromTicks(ticks.Value) : null;

    private async Task RunAsync(Func<Task> operation)
    {
        await _requests.WaitAsync();
        try
        {
            if (_closing || _closed) return;
            Notice.IsOpen = false;
            await operation();
            Recent.ItemsSource = _history.ReadRecent();
        }
        catch (Exception ex) { ReportError(ex); }
        finally { _requests.Release(); }
    }

    internal async void OpenFiles()
    {
        if (_closing) return;
        try
        {
            var picker = new FileOpenPicker();
            InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(this));
            foreach (var ext in AudioExtensions.Concat(VideoExtensions)) picker.FileTypeFilter.Add(ext);
            var files = await picker.PickMultipleFilesAsync();
            if (files.Count > 0) await PlayLocalAsync(files.Select(file => file.Path));
        }
        catch (Exception ex) { ReportError(ex); }
    }

    private void Open_Click(object sender, RoutedEventArgs e) => OpenFiles();
    private void NowPlaying_Click(object sender, RoutedEventArgs e)
    {
        if (_player.PlaybackQueue.Any(item => item.IsCurrent && item.Kind == MediaLibraryItemKind.Video))
            _ = RunAsync(PlayerWindow.RequestCurrentForegroundActivationAsync);
        else ShowAudio();
    }

    private void Queue_Click(object sender, RoutedEventArgs e) => ReturnFromAudioPlayer();
    internal void TogglePlaybackQueueSidebar(MediaLibraryItemKind kind) => ReturnFromAudioPlayer();
    internal void ReturnFromAudioPlayer()
    {
        Dashboard.Visibility = Visibility.Visible;
        AudioFrame.Visibility = Visibility.Collapsed;
        Recent.ItemsSource = _history.ReadRecent();
    }

    private void ShowAudio()
    {
        if (AudioFrame.Content is null) AudioFrame.Navigate(typeof(AudioPlayerPage));
        Dashboard.Visibility = Visibility.Collapsed;
        AudioFrame.Visibility = Visibility.Visible;
    }

    private async void Recent_Click(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is RecentFile item) await PlayLocalAsync([item.Path]);
    }

    private async void QueueItem_Click(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is PlaybackQueueItem item) await RunAsync(() => _player.PlayQueueItemAsync(item.QueueEntryId));
    }

    private void Root_DragOver(object sender, DragEventArgs e)
    {
        if (e.DataView.Contains(StandardDataFormats.StorageItems)) e.AcceptedOperation = DataPackageOperation.Copy;
    }

    private async void Root_Drop(object sender, DragEventArgs e)
    {
        if (!e.DataView.Contains(StandardDataFormats.StorageItems)) return;
        try { await PlayLocalAsync((await e.DataView.GetStorageItemsAsync()).OfType<StorageFile>().Select(file => file.Path)); }
        catch (Exception ex) { ReportError(ex); }
    }

    private void QueueChanged(object? sender, EventArgs args) => DispatcherQueue.TryEnqueue(() =>
    {
        if (_closing || _closed) return;
        var queue = _player.PlaybackQueue;
        Queue.ItemsSource = queue.ToArray();
        if (queue.FirstOrDefault(item => item.IsCurrent && item.Kind == MediaLibraryItemKind.Audio) is { } current &&
            current.QueueEntryId != _shownAudioEntry)
        {
            _shownAudioEntry = current.QueueEntryId;
            ShowAudio();
        }
    });

    private async void Settings_Click(object sender, RoutedEventArgs e)
    {
        var settings = new StackPanel { Spacing = 16 };
        settings.Children.Add(new AudioOutputControl());
        settings.Children.Add(new VideoPlaybackOptionsControl());
        await new ContentDialog { XamlRoot = Root.XamlRoot, Title = "Playback settings", Content = new ScrollViewer { Content = settings },
            CloseButtonText = "Close" }.ShowAsync();
    }

    internal void ReportError(Exception error) => ShowNotice(error.Message, InfoBarSeverity.Error);
    private void ShowNotice(string message, InfoBarSeverity severity)
    {
        Notice.Message = message;
        Notice.Severity = severity;
        Notice.IsOpen = true;
    }

    private async void WindowClosing(AppWindow sender, AppWindowClosingEventArgs e)
    {
        if (_readyToClose) return;
        e.Cancel = true;
        if (_closing) return;
        _closing = true;
        await _requests.WaitAsync();
        try
        {
            _player.PlaybackQueueChanged -= QueueChanged;
            _systemMedia.Dispose();
            _power.Dispose();
            _audio.Dispose();
            await _player.StopAllAsync();
            await _player.FlushPlaybackProgressAsync();
            await App.CloseAsync();
        }
        catch (Exception ex) { App.WriteStartupDiagnostic("Player shutdown failed.", ex); }
        finally
        {
            _requests.Release();
            _closed = _readyToClose = true;
            DispatcherQueue.TryEnqueue(Close);
        }
    }
}
