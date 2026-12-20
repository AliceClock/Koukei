using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Koukei.Application.Models;
using Koukei.Audio;
using Koukei.UI.Helpers;
using Koukei.UI.Services;
using Koukei.Video;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace Koukei.UI;

public sealed partial class MainWindow
{
    internal const string AudioGlyph = "\uE8D6";
    internal const string VideoGlyph = "\uE714";

    private bool _heroAvailable;
    private bool _welcome;
    private string? _heroPath;
    private string? _heroArtworkPath;
    private Guid? _heroEntryId;
    private Guid? _resumeEntryId;
    private bool _heroIsAudio;
    private enum TransportState { Loading, Playing, Paused, Stopped, Failed }
    private volatile TransportState _lastTransportState;
    private PlayerFileRow[] _recentRows = [];
    private PlayerFileRow[] _queueRows = [];

    private void NowPlaying_Click(object sender, RoutedEventArgs e) => ShowNowPlaying();

    private void ShowNowPlaying()
    {
        if (_player.Snapshot.CurrentItem?.Kind == MediaLibraryItemKind.Video)
            _ = RunAsync(VideoPlayerView.ShowCurrentAsync);
        else ShowAudio();
    }

    private async void Continue_Click(object sender, RoutedEventArgs e)
    {
        if (_resumeEntryId is { } resume)
        {
            await RunAsync(() => PlayQueueEntryAsync(resume));
            return;
        }
        if (_heroEntryId is not { } entryId)
        {
            if (_heroPath is { } path) await PlayLocalAsync(new[] { path });
            return;
        }
        var state = _player.Snapshot;
        if (state.QueueEntryId != entryId) return;
        try
        {
            await _player.SetPausedAsync(GetTransportState(state) == TransportState.Playing, state.SessionId);
        }
        catch (Exception error) { ReportError(error); }
    }

    private void ContinueIdentity_Click(object sender, RoutedEventArgs e)
    {
        if (_heroEntryId.HasValue) ShowNowPlaying();
        else Continue_Click(sender, e);
    }

    /// <summary>Settings cleared the recent files: the home lists and hero follow.</summary>
    internal void RefreshHome() => RefreshDashboard();

    private async void Recent_Click(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is PlayerFileRow item) await PlayLocalAsync(new[] { item.Path });
    }

    private async void QueueItem_Click(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is PlayerFileRow { QueueEntryId: { } id }) await RunAsync(() => PlayQueueEntryAsync(id));
    }

    private async void Queue_PreviewKeyDown(object sender, KeyRoutedEventArgs args)
    {
        if (args.Key != Windows.System.VirtualKey.Enter ||
            QueueRowActions.GetPlaybackTarget(args.OriginalSource) is not PlayerFileRow row) return;
        args.Handled = true;
        if (row.QueueEntryId is { } id) await RunAsync(() => PlayQueueEntryAsync(id));
        else await PlayLocalAsync(new[] { row.Path });
    }

    private void QueueMore_Click(object sender, RoutedEventArgs args)
    {
        if (sender is not Button { DataContext: PlayerFileRow row } anchor) return;
        if (row.QueueEntryId is { } id)
        {
            QueueRowActions.ShowMenu(anchor, id, entryId => RunAsync(() => _player.RemoveQueueItemAsync(entryId)));
            return;
        }
        var menu = CreateQueueMenu();
        AddCommand(menu, "QueueAdd", () => _ = PlayLocalAsync(new[] { row.Path }, append: true));
        var keyboard = anchor.FocusState == FocusState.Keyboard;
        AddCommand(menu, "Forget", () => _ = ForgetRecentAsync(row, keyboard));
        menu.ShowAt(anchor);
    }

    private async Task ForgetRecentAsync(PlayerFileRow row, bool keyboard)
    {
        var index = Recent.Items.IndexOf(row);
        await RunAsync(() => _history.ForgetAsync(row.Path));
        if (!keyboard || _closing) return;
        if (Recent.Items.Count > 0 && index >= 0)
            QueueRowActions.FocusItem(Recent, Recent.Items[Math.Min(index, Recent.Items.Count - 1)]);
        else (_welcome ? WelcomeOpenButton : OpenFilesButton).Focus(FocusState.Keyboard);
    }

    private static MenuFlyout CreateQueueMenu() => new()
    {
        MenuFlyoutPresenterStyle = (Style)Microsoft.UI.Xaml.Application.Current.Resources["KoukeiFloatingPresenterStyle"]
    };

    private void AddCommand(MenuFlyout menu, string key, Action action, bool enabled = true)
    {
        var item = new MenuFlyoutItem { Text = T(key), IsEnabled = enabled };
        item.Click += (_, _) => action();
        menu.Items.Add(item);
    }

    private void QueueCommands_Click(object sender, RoutedEventArgs args) => ShowQueueCommands((FrameworkElement)sender);

    internal void ShowQueueCommands(FrameworkElement anchor)
    {
        var menu = CreateQueueMenu();
        AddCommand(menu, "QueueAdd", () => OpenFiles(append: true));
        AddCommand(menu, "Network", OpenNetwork);
        AddCommand(menu, "Folder", OpenFolder);
        AddCommand(menu, "OpenPlaylist", OpenPlaylist);
        if (_player.PlaybackQueue.Count > 0)
        {
            AddCommand(menu, "SearchQueue", () => SearchQueue(anchor));
            AddCommand(menu, "EditQueue", () => _ = RunAsync(() => EditQueueAsync(anchor)));
            AddCommand(menu, "SavePlaylist", SavePlaylist);
            if (_player.PlaybackQueue.Any(e => e.IsOffline))
                AddCommand(menu, "Reconnect", () => _ = RunAsync(ReconnectAsync));
            menu.Items.Add(new MenuFlyoutSeparator());
            AddCommand(menu, "Trim", () => _player.TrimQueue(false));
            AddCommand(menu, "Keep", () => _player.TrimQueue(true), _player.Snapshot.CurrentItem is not null);
            AddCommand(menu, "ClearQueue", () => _ = ConfirmClearQueueAsync(anchor));
        }
        menu.ShowAt(anchor);
    }

    private async Task ConfirmClearQueueAsync(FrameworkElement anchor)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = anchor.XamlRoot, RequestedTheme = anchor.ActualTheme, Title = T("ClearQueue"), Content = T("ClearQueueConfirm"),
            PrimaryButtonText = T("ClearQueue"), CloseButtonText = _resources.GetString("PlayerSettings_Cancel"),
            DefaultButton = ContentDialogButton.Close
        };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary) await RunAsync(() => _player.ClearQueueAsync());
    }

    private void QueueChanged(object? sender, EventArgs args) => DispatcherQueue.TryEnqueue(() =>
    {
        if (_closing || _closed) return;
        if (_suspendedMini is { } tile && tile.EntryId != _player.Snapshot.QueueEntryId) _suspendedMini = null;
        ScheduleLocalTags();
        DeferArtworkForPlayback();
        RefreshDashboard(playbackChanged: true);
        SaveLocalQueue();
    });

    private static bool IsCue(string path) => Path.GetExtension(path).Equals(".cue", StringComparison.OrdinalIgnoreCase);
    private static bool IsAudio(string path) => IsCue(path) || AudioExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);
    private static bool PathEquals(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private void RefreshDashboard(bool playbackChanged = false)
    {
        var snapshot = _player.Snapshot;
        IReadOnlyList<PlaybackQueueItem> queue = snapshot.Queue;
        var current = snapshot.CurrentItem;
        var sameQueue = HasSameQueue(queue);
        if (sameQueue) UpdateCurrentRow(queue);
        if (sameQueue && playbackChanged && current is not null)
        {
            UpdateHero(null, current);
            UpdateNowPlayingButton();
            UpdateHeroVisibility();
            return;
        }

        var recent = _history.ReadRecent().Select(item =>
            (IsAudio(item.Path) ? _options.Current.ResumeAudio : _options.Current.ResumeVideo) &&
                _options.Current.RecordHistory ? item : item with { PositionTicks = null }).ToArray();
        _recentRows = recent.Select(CreateRecentRow).ToArray();
        var music = recent.Where(item => IsAudio(item.Path) && !IsCue(item.Path)).Select(item => item.Path).ToArray();
        if (!_recentMusic.SequenceEqual(music))
        {
            _recentMusic = music;
            ScheduleLocalTags();
        }
        Recent.ItemsSource = _recentRows;
        if (!sameQueue)
        {
            _queueRows = queue.Select(CreateQueueRow).ToArray();
            Queue.ItemsSource = _queueRows;
        }
        RecentCount.Text = recent.Length.ToString(CultureInfo.CurrentCulture);
        QueueCount.Text = queue.Count.ToString(CultureInfo.CurrentCulture);
        // In tab mode the tabs carry the headings, so they carry the counts too.
        RecentTab.Text = string.Format(CultureInfo.CurrentCulture, "{0}  {1}", _resources.GetString("PlayerHome_RecentTab/Text"), recent.Length);
        QueueTab.Text = string.Format(CultureInfo.CurrentCulture, "{0}  {1}", _resources.GetString("PlayerHome_QueueTab/Text"), queue.Count);
        RecentEmpty.Visibility = ToVisibility(recent.Length == 0);
        QueueEmpty.Visibility = ToVisibility(queue.Count == 0);
        _welcome = recent.Length == 0 && queue.Count == 0;
        WelcomeState.Visibility = ToVisibility(_welcome);
        LibraryPanels.Visibility = ToVisibility(!_welcome);
        UpdateHero(recent.FirstOrDefault(), current);
        UpdateNowPlayingButton();
        UpdateHeroVisibility();
    }

    private void UpdateNowPlayingButton() =>
        NowPlayingButton.Visibility = ToVisibility(_view != ShellView.Audio && _player.Snapshot.CurrentItem is not null);

    private static string FolderLabel(string path)
    {
        if (Koukei.Mpv.NetworkMedia.IsKey(path)) return Koukei.Mpv.NetworkMedia.DisplayPath(path);
        var folder = Path.GetDirectoryName(path);
        if (string.IsNullOrEmpty(folder)) return string.Empty;
        var name = Path.GetFileName(folder);
        return string.IsNullOrEmpty(name) ? folder : name;
    }

    private PlayerFileRow CreateRecentRow(RecentFile item)
    {
        var status = item.PositionTicks is > 0
            ? string.Format(CultureInfo.CurrentCulture, T("ResumeAt"), FormatPosition(item.PositionTicks.Value))
            : string.Empty;
        var title = _localTags.TryGetValue(item.Path, out var tag) ? tag.Title : Path.GetFileNameWithoutExtension(item.Path);
        var audio = IsAudio(item.Path);
        return new PlayerFileRow(string.IsNullOrWhiteSpace(title) ? item.Name : title, item.Path,
            tag.Artist ?? FolderLabel(item.Path), status, !audio, RowArtworkWidth(audio), false,
            meta: FormatRelative(item.LastPlayedAt), thumbnail: CachedThumbnail(item.Path, null));
    }

    private bool HasSameQueue(IReadOnlyList<PlaybackQueueItem> queue)
    {
        if (_queueRows.Length != queue.Count) return false;
        for (var i = 0; i < queue.Count; i++)
            if (_queueRows[i].QueueMetadata != QueueRowMetadata.From(queue[i])) return false;
        return true;
    }

    // Keep the realized containers, focus and scroll offset when only playback advances.
    private void UpdateCurrentRow(IReadOnlyList<PlaybackQueueItem> queue)
    {
        for (var i = 0; i < queue.Count; i++)
        {
            var row = _queueRows[i];
            if (row.IsCurrent != queue[i].IsCurrent)
                row.SetCurrent(queue[i].IsCurrent, QueueStatus(queue[i], i));
        }
    }

    private string QueueStatus(PlaybackQueueItem item, int index) => item.IsOffline ? T("Offline") :
        item.IsResumeTarget ? T("LastQueueItem") : item.IsCurrent ? T("CurrentItem") :
        string.Format(CultureInfo.CurrentCulture, T("QueuePosition"), index + 1);

    private PlayerFileRow CreateQueueRow(PlaybackQueueItem item, int index) => new(item.Title, item.FilePath,
        Koukei.Mpv.NetworkMedia.IsKey(item.FilePath) && string.IsNullOrWhiteSpace(item.Artist) ? FolderLabel(item.FilePath) :
        string.IsNullOrWhiteSpace(item.Artist) ? Path.GetExtension(item.FilePath).TrimStart('.').ToUpperInvariant() : item.Artist,
        QueueStatus(item, index),
        item.Kind != MediaLibraryItemKind.Audio,
        RowArtworkWidth(item.Kind == MediaLibraryItemKind.Audio), item.IsCurrent, item.QueueEntryId,
        thumbnail: item.IsOffline ? null : CachedThumbnail(item.FilePath, item.ThumbnailPath))
        { QueueMetadata = QueueRowMetadata.From(item) };

    private void UpdateHero(RecentFile? recent, PlaybackQueueItem? current)
    {
        string path, title, detail, openAction;
        _heroEntryId = current?.QueueEntryId;
        var resume = current is null ? _player.PlaybackQueue.FirstOrDefault(i => i.IsResumeTarget) : null;
        _resumeEntryId = resume?.QueueEntryId;
        bool audio;
        string? provided = null;
        if (current is not null)
        {
            path = current.FilePath;
            title = current.Title;
            audio = current.Kind == MediaLibraryItemKind.Audio;
            detail = string.IsNullOrWhiteSpace(current.Artist) ? FolderLabel(path) : current.Artist;
            provided = current.ThumbnailPath;
            openAction = T("ReturnToPlayback");
        }
        else if (resume is not null)
        {
            path = resume.FilePath;
            title = resume.Title;
            audio = resume.Kind == MediaLibraryItemKind.Audio;
            detail = FolderLabel(path);
            openAction = resume.IsOffline ? T("Retry") : _resources.GetString("PlayerWindow_Play");
            if (!resume.IsOffline && _options.Current.RecordHistory && _options.Current.Resume(resume.Kind) &&
                resume.PlaybackPosition is { } position)
                detail = string.Format(CultureInfo.CurrentCulture, T("ResumeAt"), FormatPosition(position.Ticks)) + " · " + detail;
            ContinueOverline.Text = T(resume.IsOffline ? "Offline" : "LastQueueItem");
            SetHeroAction(openAction, title, resume.IsOffline ? TransportState.Failed : TransportState.Paused);
        }
        else if (recent is { } item)
        {
            path = item.Path;
            var name = _localTags.TryGetValue(path, out var tag) ? tag.Title : Path.GetFileNameWithoutExtension(path);
            title = string.IsNullOrWhiteSpace(name) ? item.Name : name;
            audio = IsAudio(path);
            detail = string.Join(" · ", new[] { tag.Artist ?? FolderLabel(path), FormatRelative(item.LastPlayedAt) }
                .Where(part => !string.IsNullOrWhiteSpace(part)));
            openAction = item.PositionTicks is > 0
                ? string.Format(CultureInfo.CurrentCulture, T("ResumeAt"), FormatPosition(item.PositionTicks.Value))
                : T("PlayAgain");
            if (item.PositionTicks is > 0)
                detail = string.IsNullOrEmpty(detail) ? openAction : $"{openAction} · {detail}";
            ContinueOverline.Text = T(audio ? "RecentlyListened" : "RecentlyWatched");
            SetHeroAction(openAction, title, item.PositionTicks is > 0 ? TransportState.Paused : TransportState.Stopped);
        }
        else
        {
            _heroAvailable = false;
            _heroPath = null;
            ContinueImage.Source = null;
            return;
        }

        _heroAvailable = true;
        _heroIsAudio = audio;
        if (audio)
        {
            ContinueTitle.ClearValue(TextBlock.FontWeightProperty);
            HeadingText.Set(ContinueTitle, title);
        }
        else
        {
            ContinueTitle.FontWeight = Microsoft.UI.Text.FontWeights.Medium;
            ContinueTitle.Text = title;
        }
        if (current is not null) UpdateHeroTransport();
        var displayPath = Koukei.Mpv.NetworkMedia.DisplayPath(path);
        AutomationProperties.SetName(ContinueIdentity, $"{openAction} · {title} · {displayPath}");
        ToolTipService.SetToolTip(ContinueIdentity, $"{openAction} · {displayPath}");
        ContinueDetail.Text = detail;
        ContinueImage.IsVideo = !audio;
        ContinueKindGlyph.Glyph = audio ? AudioGlyph : VideoGlyph;
        ContinueKindText.Text = T(audio ? "AudioKind" : "VideoKind");
        AutomationProperties.SetName(ContinueArtwork, title);
        var file = ArtworkFile(path, provided);
        if (PathEquals(_heroPath, path) && string.Equals(_heroArtworkPath, file, StringComparison.OrdinalIgnoreCase) &&
            ContinueImage.Source is not null) return;
        _heroPath = path;
        _heroArtworkPath = file;
        ContinueImage.Source = file is null ? null : CreateBitmap(file, HeroArtworkWidth);
        if (file is null) RequestArtwork(path, priority: true);
    }

    private static TransportState GetTransportState(PlaybackSnapshot snapshot) => (snapshot.Audio?.Status, snapshot.Video?.Status) switch
    {
        (AudioPlaybackStatus.Playing, _) or (_, VideoPlaybackStatus.Playing) => TransportState.Playing,
        (AudioPlaybackStatus.Paused, _) or (_, VideoPlaybackStatus.Paused) => TransportState.Paused,
        (AudioPlaybackStatus.Stopped, _) or (_, VideoPlaybackStatus.Stopped) => TransportState.Stopped,
        (AudioPlaybackStatus.Failed, _) or (_, VideoPlaybackStatus.Failed) => TransportState.Failed,
        _ => TransportState.Loading
    };

    private void PlaybackSnapshotChanged(object? sender, PlaybackSnapshotChangedEventArgs args)
    {
        _options.Observe(args.Snapshot);
        ObserveStream(args.Snapshot);
        var state = GetTransportState(args.Snapshot);
        if (_lastTransportState == state) return;
        _lastTransportState = state;
        DispatcherQueue.TryEnqueue(() =>
        {
            RefreshDesktopLyrics();
            UpdateHeroTransport();
        });
    }

    private void UpdateHeroTransport()
    {
        if (_closing || !_heroEntryId.HasValue) return;
        var snapshot = _player.Snapshot;
        if (snapshot.QueueEntryId != _heroEntryId) return;
        var state = GetTransportState(snapshot);
        var (label, action) = state switch
        {
            TransportState.Playing => (T("NowPlayingOverline"), _resources.GetString("PlayerWindow_Pause")),
            TransportState.Paused => (_resources.GetString("PlayerWindow_StatePaused"), _resources.GetString("PlayerWindow_Play")),
            TransportState.Stopped => (T("Ended"), T("PlayAgain")),
            TransportState.Failed => (T("Failed"), T("Retry")),
            _ => (T("Loading"), _resources.GetString("PlayerWindow_Play"))
        };
        ContinueOverline.Text = label;
        SetHeroAction(action, ContinueTitle.Text, state);
    }

    private void SetHeroAction(string action, string title, TransportState state)
    {
        ContinueButton.IsEnabled = state != TransportState.Loading;
        ContinueActionGlyph.Glyph = state switch
        {
            TransportState.Playing => "\uF8AE",
            TransportState.Stopped => "\uE777",
            TransportState.Failed => "\uE72C",
            _ => "\uF5B0"
        };
        AutomationProperties.SetName(ContinueButton, $"{action} · {title}");
        var binding = _heroIsAudio && _heroEntryId.HasValue && state is not (TransportState.Loading or TransportState.Failed)
            ? _musicKeys[ShortcutAction.PlayPause] : null;
        ShortcutKeyboard.SetHint(ContinueButton, action, binding, _resources);
    }

    private static string FormatPosition(long ticks)
    {
        var time = TimeSpan.FromTicks(ticks);
        return time.TotalHours >= 1 ? $"{(int)time.TotalHours}:{time.Minutes:00}:{time.Seconds:00}" : $"{time.Minutes}:{time.Seconds:00}";
    }

    private string FormatRelative(DateTimeOffset value)
    {
        var local = value.ToLocalTime();
        var elapsed = DateTimeOffset.Now - local;
        if (elapsed < TimeSpan.FromMinutes(1)) return T("JustNow");
        if (elapsed < TimeSpan.FromHours(1))
            return string.Format(CultureInfo.CurrentCulture, T("MinutesAgo"), (int)elapsed.TotalMinutes);
        if (local.Date == DateTime.Today)
            return string.Format(CultureInfo.CurrentCulture, T("HoursAgo"), (int)elapsed.TotalHours);
        if (local.Date == DateTime.Today.AddDays(-1)) return T("Yesterday");
        return local.Year == DateTime.Today.Year
            ? local.ToString("m", CultureInfo.CurrentCulture)
            : local.ToString("d", CultureInfo.CurrentCulture);
    }
}

// Presentation-only rows preserve queue identity; playback and persistence remain in the existing services.
public sealed class PlayerFileRow(string title, string path, string detail, string status, bool isVideo, double artworkWidth, bool current,
    Guid? queueEntryId = null, string? meta = null, ImageSource? thumbnail = null) : INotifyPropertyChanged
{
    private ImageSource? _thumbnail = thumbnail;
    internal QueueRowMetadata? QueueMetadata { get; init; }

    public event PropertyChangedEventHandler? PropertyChanged;

    internal void UpdateTags(LocalTrackTags tags)
    {
        Title = tags.Title;
        if (!string.IsNullOrWhiteSpace(tags.Artist)) Detail = tags.Artist;
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(Detail));
        OnPropertyChanged(nameof(AccessibleName));
    }

    public string Title { get; private set; } = title;
    public string Path { get; } = path;
    public string DisplayPath => Koukei.Mpv.NetworkMedia.DisplayPath(Path);
    public string Detail { get; private set; } = detail;
    public string Status { get; private set; } = status;
    public bool IsVideo { get; } = isVideo;
    public string Glyph => IsVideo ? MainWindow.VideoGlyph : MainWindow.AudioGlyph;
    public double ArtworkWidth { get; } = artworkWidth;
    public Visibility StatusVisibility => string.IsNullOrEmpty(Status) ? Visibility.Collapsed : Visibility.Visible;
    public string Meta { get; } = meta ?? string.Empty;
    public Guid? QueueEntryId { get; } = queueEntryId;
    public bool IsCurrent { get; private set; } = current;
    public Visibility CurrentVisibility => IsCurrent ? Visibility.Visible : Visibility.Collapsed;
    public Visibility MetaVisibility => string.IsNullOrEmpty(Meta) ? Visibility.Collapsed : Visibility.Visible;
    public string AccessibleName => string.Join(", ", new[] { Title, Status, Meta, Detail, DisplayPath }.Where(part => !string.IsNullOrWhiteSpace(part)));

    internal void SetCurrent(bool isCurrent, string label)
    {
        IsCurrent = isCurrent;
        Status = label;
        OnPropertyChanged(nameof(CurrentVisibility));
        OnPropertyChanged(nameof(Status));
        OnPropertyChanged(nameof(AccessibleName));
    }

    public ImageSource? Thumbnail
    {
        get => _thumbnail;
        set
        {
            if (ReferenceEquals(_thumbnail, value)) return;
            _thumbnail = value;
            OnPropertyChanged();
        }
    }

    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
