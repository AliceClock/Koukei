using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Koukei.Audio;
using Koukei.Application.Models;
using Koukei.Application.Services;
using Koukei.UI.Controls;
using Koukei.UI.Helpers;
using Koukei.UI.Navigation;
using Koukei.UI.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.Windows.ApplicationModel.Resources;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.Storage.Streams;
using Windows.System;
using WinRT.Interop;

namespace Koukei.UI.Pages;

public sealed partial class AudioPlayerPage : Page
{
    private readonly ResourceLoader _resources = new();
    private readonly AudioPlayerSession _session = App.Services.GetRequiredService<AudioPlayerSession>();
    private readonly AudioLyricsPreferenceStore _preferences = App.Services.GetRequiredService<AudioLyricsPreferenceStore>();
    private readonly MediaContentChangeNotifier _libraryChanges = App.Services.GetRequiredService<MediaContentChangeNotifier>();
    private readonly AudioPlayerPageModel _model;
    private readonly PlaybackCoordinator _queue = App.Services.GetRequiredService<PlaybackCoordinator>();
    private IReadOnlyList<AudioLyricLineViewModel> _lines = Array.Empty<AudioLyricLineViewModel>();
    private AudioLyricsDocument? _document;
    private (long Version, Guid? Id, string? Attachment) _identity;
    private int _activeLine = -1;
    private bool _loaded, _updating, _seeking, _following = true, _compact, _favoriteBusy;
    private long _artworkVersion;
    private string? _actionError;
    private static MainWindow? Shell => App.MainWindow as MainWindow;

    public AudioPlayerPage()
    {
        InitializeComponent();
        _model = new(_preferences, App.Services.GetRequiredService<IServiceScopeFactory>());
        PageTitle.Text = T("Title"); LyricsTitle.Text = T("Lyrics");
        LyricsTab.Text = T("Lyrics");
        UpNextTab.Text = Resource("AudioPage_UpNext", "Up next");
        AutomationProperties.SetName(SideTabs, T("Lyrics"));
        EmptyTitle.Text = T("EmptyTitle"); EmptyBody.Text = T("EmptyBody"); LibraryButton.Content = T("Library");
        FollowButton.Content = T("Follow"); ChooseLyricsButton.Content = T("ChooseLyrics");
        LyricsRetryButton.Content = T("Retry"); RetryButton.Content = T("Retry");
        VolumeLabel.Text = T("Volume");
        Label(BackButton, "Back"); Label(QueueButton, "Queue"); Label(MoreButton, "More");
        BackText.Text = T("Back");
        Label(PreviousButton, "Previous"); Label(NextButton, "Next");
        Label(RewindButton, "Rewind"); Label(ForwardButton, "Forward");
        Label(VolumeButton, "Volume"); Label(LyricsMenuButton, "LyricsSettings"); Label(ShuffleButton, "Shuffle");
        AutomationProperties.SetName(LyricsList, T("Lyrics"));
        AutomationProperties.SetName(SeekBar, T("Seek"));
        AutomationProperties.SetName(VolumeSlider, T("Volume"));
        LyricsList.AddHandler(PointerWheelChangedEvent, new PointerEventHandler(Lyrics_ManualInput), true);
        LyricsList.AddHandler(PointerPressedEvent, new PointerEventHandler(Lyrics_ManualInput), true);
    }

    private string T(string key) => _resources.GetString("AudioPage_" + key);
    private string Resource(string key, string fallback) => _resources.GetString(key) is { Length: > 0 } text ? text : fallback;
    private void Label(DependencyObject control, string key)
    {
        var text = T(key);
        AutomationProperties.SetName(control, text);
        ToolTipService.SetToolTip(control, text);
    }
    private static Visibility Visible(bool value) => value ? Visibility.Visible : Visibility.Collapsed;

    private void Page_Loaded(object sender, RoutedEventArgs args)
    {
        if (_loaded) return;
        _loaded = true;
        _session.StateChanged += Session_StateChanged;
        _session.PositionChanged += Session_PositionChanged;
        _session.MediaChanged += Session_MediaChanged;
        _model.Changed += Model_Changed;
        _preferences.Changed += Preferences_Changed;
        _libraryChanges.Changed += Library_Changed;
        _queue.PlaybackQueueChanged += Queue_Changed;
        RefreshUpNext();
        RefreshState(); UpdateLayoutMode();
        RefreshMedia(force: true);
        BackButton.Focus(FocusState.Programmatic);
    }

    private void Page_Unloaded(object sender, RoutedEventArgs args)
    {
        if (!_loaded) return;
        _loaded = false;
        _session.StateChanged -= Session_StateChanged;
        _session.PositionChanged -= Session_PositionChanged;
        _session.MediaChanged -= Session_MediaChanged;
        _model.Changed -= Model_Changed;
        _preferences.Changed -= Preferences_Changed;
        _libraryChanges.Changed -= Library_Changed;
        _queue.PlaybackQueueChanged -= Queue_Changed;
        _model.Dispose();
        _artworkVersion++;
        if (_seeking) { _seeking = false; _session.CancelPreview(); }
    }

    private void Session_StateChanged(object? sender, EventArgs args) => RefreshState();
    private void Session_PositionChanged(object? sender, EventArgs args) => RefreshPosition();
    private void Session_MediaChanged(object? sender, EventArgs args) => RefreshMedia();
    private void Model_Changed(object? sender, EventArgs args) { if (_loaded) RefreshModel(); }
    private void Preferences_Changed(object? sender, EventArgs args)
    {
        if (!_model.IsSaving) DispatcherQueue.TryEnqueue(() => { if (_loaded) RefreshMedia(force: true); });
    }
    private void Library_Changed(object? sender, EventArgs args) => DispatcherQueue.TryEnqueue(() =>
    { if (_loaded) RefreshMedia(force: true); });

    private void RefreshMedia(bool force = false)
    {
        var item = _session.CurrentItem;
        var identity = (_session.MediaVersion, item?.MediaId, item?.PreferredAttachmentPath);
        if (!force && identity == _identity) return;
        _identity = identity;
        _following = true; _seeking = false; _activeLine = -1;
        TrackTitle.Text = item?.Title ?? _session.Metadata?.Title ?? T("Loading");
        ToolTipService.SetToolTip(TrackTitle, TrackTitle.Text);
        ArtistText.Text = item?.MediaId is not null
            ? item.Artist ?? string.Empty
            : item?.Artist ?? _session.Metadata?.Artist ?? string.Empty;
        AutomationProperties.SetName(Artwork, TrackTitle.Text);
        _ = LoadArtworkAsync();
        RefreshUpNext();
        _ = _model.LoadAsync(_session.Metadata?.FilePath, item?.MediaId, _session.Metadata?.Lyrics, item?.PreferredAttachmentPath);
        RefreshState();
    }

    private async Task LoadArtworkAsync()
    {
        var version = ++_artworkVersion;
        Artwork.Source = null;
        AmbientArtwork.Source = null;
        try
        {
            var bitmap = new BitmapImage { DecodePixelWidth = 480 };
            var thumbnail = _session.CurrentItem?.ThumbnailPath;
            if (!string.IsNullOrWhiteSpace(thumbnail) && File.Exists(thumbnail)) bitmap.UriSource = new Uri(Path.GetFullPath(thumbnail));
            else if (_session.Metadata?.AlbumArt is { Length: > 0 } bytes)
            {
                using var stream = new InMemoryRandomAccessStream();
                using (var writer = new DataWriter(stream.GetOutputStreamAt(0)))
                { writer.WriteBytes(bytes); await writer.StoreAsync(); }
                stream.Seek(0);
                await bitmap.SetSourceAsync(stream);
            }
            else return;
            if (_loaded && version == _artworkVersion) { Artwork.Source = bitmap; AmbientArtwork.Source = bitmap; }
        }
        catch { /* The branded placeholder remains visible for unavailable artwork. */ }
    }
    private void Artwork_ImageFailed(object sender, ExceptionRoutedEventArgs args) { Artwork.Source = null; AmbientArtwork.Source = null; }

    private void Queue_Changed(object? sender, EventArgs args) =>
        DispatcherQueue.TryEnqueue(() => { if (_loaded) RefreshUpNext(); });

    /// <summary>The 接下来 tab: queue entries after the current one.</summary>
    private void RefreshUpNext()
    {
        var queue = _queue.PlaybackQueue;
        var current = Math.Max(0, queue.ToList().FindIndex(item => item.IsCurrent));
        UpNextList.ItemsSource = queue
            .Select((item, index) => (item, index))
            .Where(entry => entry.index > current)
            .Select(entry => new AudioUpNextItem(entry.item))
            .ToList();
        UpNextTab.Text = string.Format(CultureInfo.CurrentCulture, "{0}  {1}",
            Resource("AudioPage_UpNext", "Up next"), Math.Max(0, queue.Count - current - 1));
    }

    private async void UpNext_ItemClick(object sender, ItemClickEventArgs args)
    {
        if (args.ClickedItem is AudioUpNextItem item)
            await _session.RunAsync(() => _queue.PlayQueueItemAsync(item.QueueEntryId));
    }

    private void SideTabs_SelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        var upNext = sender.SelectedItem == UpNextTab;
        UpNextList.Visibility = Visible(upNext);
        LyricsBody.Visibility = Visible(!upNext);
        LyricsSourceText.Visibility = Visible(!upNext);
        LyricsMenuButton.Visibility = Visible(!upNext);
        if (upNext) FollowButton.Visibility = Visibility.Collapsed;
    }

    private void RefreshState()
    {
        _updating = true;
        try
        {
            var state = _session.State;
            Identity.Visibility = Transport.Visibility = LyricsPanel.Visibility = Visible(_session.HasMedia);
            EmptyState.Visibility = Visible(!_session.HasMedia);
            PlaybackStatus.Text = T(state.Status switch
            {
                AudioPlaybackStatus.Playing => "Playing", AudioPlaybackStatus.Paused => "Paused",
                AudioPlaybackStatus.Loading => "Loading", AudioPlaybackStatus.Failed => "PlaybackFailed",
                AudioPlaybackStatus.Stopped => "Ended", _ => "EmptyTitle"
            });
            PlaybackError.IsOpen = !string.IsNullOrWhiteSpace(_session.Error ?? _actionError);
            Scaffold.IsNoticeVisible = PlaybackError.IsOpen;
            PlaybackError.Title = T(_session.Error is null ? "ActionFailed" : "PlaybackFailed"); PlaybackError.Message = _session.Error ?? _actionError ?? string.Empty;
            RetryButton.Visibility = Visible(_session.Error is not null);
            PlayIcon.Glyph = state.Status == AudioPlaybackStatus.Playing ? "\uE769" : "\uE768";
            Label(PlayButton, state.Status == AudioPlaybackStatus.Playing ? "Pause" : state.Status == AudioPlaybackStatus.Stopped ? "Replay" : "Play");
            PlayButton.IsEnabled = _session.CanControl;
            NextButton.IsEnabled = _session.CanNext; PreviousButton.IsEnabled = _session.CanPrevious;
            SeekBar.IsEnabled = ForwardButton.IsEnabled = RewindButton.IsEnabled = _session.CanSeek;
            SeekBar.Maximum = Math.Max(1, state.Duration);
            VolumeSlider.Value = _session.Volume;
            VolumeButton.IsEnabled = _session.CanControl;
            VolumeIcon.Glyph = state.IsMuted || _session.Volume <= 0 ? "\uE74F" : "\uE767";
            MuteButton.Content = T(state.IsMuted ? "Unmute" : "Mute");
            ShuffleButton.IsChecked = _session.Shuffle;
            RepeatIcon.Glyph = _session.Repeat == AudioRepeatMode.One ? "\uE8ED" : "\uE8EE";
            Label(RepeatButton, RepeatKey());
            RepeatText.Text = T(RepeatKey());
            SpeedButton.Content = string.Format(CultureInfo.CurrentCulture, "{0:0.##}×", state.Speed);
            Label(SpeedButton, "Speed");
        }
        finally { _updating = false; }
        RefreshPosition();
    }

    private string RepeatKey() => _session.Repeat switch { AudioRepeatMode.All => "RepeatAll", AudioRepeatMode.One => "RepeatOne", _ => "RepeatOff" };
    private void RefreshPosition()
    {
        _updating = true;
        if (!_seeking) SeekBar.Value = _session.Position;
        var positionText = FormatTime(_session.Position);
        var durationText = FormatTime(_session.State.Duration);
        if (PositionText.Text != positionText) PositionText.Text = positionText;
        if (DurationText.Text != durationText) DurationText.Text = durationText;
        _updating = false;
        if (!_model.Lyrics.IsSynchronized) return;
        var index = AudioLyricsTimeline.ActiveLine(_model.Lyrics.Lines, _session.Position, _model.Preferences.OffsetMilliseconds);
        if (index == _activeLine) return;
        if (_activeLine >= 0 && _activeLine < _lines.Count) _lines[_activeLine].IsActive = false;
        _activeLine = index;
        if (index < 0 || index >= _lines.Count) return;
        _lines[index].IsActive = true;
        if (_following) ScrollToCurrent();
    }
    private static string FormatTime(double value)
    {
        var time = TimeSpan.FromSeconds(Math.Max(0, double.IsFinite(value) ? value : 0));
        return time.TotalHours >= 1 ? $"{(int)time.TotalHours}:{time.Minutes:00}:{time.Seconds:00}" : $"{(int)time.TotalMinutes}:{time.Seconds:00}";
    }

    private void RefreshModel()
    {
        var detail = _model.Detail;
        FavoriteButton.Visibility = Visible(detail is not null);
        FavoriteButton.IsEnabled = !_favoriteBusy;
        FavoriteIcon.Glyph = detail?.IsFavorite == true ? "\uEB52" : "\uEB51";
        Label(FavoriteButton, detail?.IsFavorite == true ? "Unfavorite" : "Favorite");
        var album = _session.CurrentItem?.Album ?? _session.Metadata?.Album;
        AlbumButton.Content = string.IsNullOrWhiteSpace(album) ? T("Collection") : album;
        AlbumButton.Visibility = Visible(detail?.CollectionId is not null && !_compact);
        if (!ReferenceEquals(_document, _model.Lyrics))
        {
            _document = _model.Lyrics;
            _activeLine = -1;
            _lines = _document.Lines.Select(line => new AudioLyricLineViewModel(line)).ToArray();
            LyricsList.ItemsSource = _lines;
        }
        LyricsList.IsItemClickEnabled = _model.Lyrics.IsSynchronized;
        LyricsList.Visibility = Visible(_lines.Count > 0 && _model.ErrorKey is null && !_model.IsLoading);
        LyricsEmpty.Visibility = Visible(LyricsList.Visibility != Visibility.Visible);
        LyricsBusy.IsActive = _model.IsLoading;
        LyricsBusy.Visibility = Visible(_model.IsLoading);
        LyricsEmptyTitle.Text = T(_model.IsLoading ? "LoadingLyrics" : _model.ErrorKey ?? "NoLyrics");
        LyricsEmptyBody.Text = _model.ErrorKey is null ? T("NoLyricsBody") : T("LyricsRecovery");
        LyricsRetryButton.Visibility = Visible(_model.ErrorKey is not null);
        ChooseLyricsButton.Visibility = Visible(!_model.IsLoading);
        LyricsMenuButton.IsEnabled = ChooseLyricsButton.IsEnabled = !_model.IsSaving && _model.Path is not null;
        var source = _model.Preferences.PreferredLyricsPath is { } path ? Path.GetFileName(path)
            : T(_model.Lyrics.Source == AudioLyricsSource.Embedded ? "Embedded" : "AutomaticSource");
        LyricsSourceText.Text = _model.Lyrics.IsSynchronized
            ? source + " · " + string.Format(CultureInfo.CurrentCulture, T("OffsetValue"), _model.Preferences.OffsetMilliseconds / 1000d)
            : source;
        ToolTipService.SetToolTip(LyricsSourceText, _model.Preferences.PreferredLyricsPath ?? source);
        UpdateFollowButton(); RefreshPosition();
    }

    private void Page_SizeChanged(object sender, SizeChangedEventArgs args) => UpdateLayoutMode();
    private void UpdateLayoutMode()
    {
        if (PageBody is null || ActualWidth <= 0) return;
        _compact = (PageBody.ActualWidth > 0 ? PageBody.ActualWidth : ActualWidth) < 960 || ActualHeight < 640;
        PlayerColumn.Width = new GridLength(1, GridUnitType.Star);
        LyricsColumn.Width = _compact ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
        PageBody.ColumnSpacing = _compact ? 0 : (double)Microsoft.UI.Xaml.Application.Current.Resources["KoukeiSpace24"];
        Grid.SetRowSpan(Identity, _compact ? 1 : 2);
        Grid.SetRow(LyricsPanel, _compact ? 1 : 0); Grid.SetColumn(LyricsPanel, _compact ? 0 : 1); Grid.SetRowSpan(LyricsPanel, _compact ? 1 : 3);
        Grid.SetColumnSpan(Cover, _compact ? 1 : 2);
        Grid.SetRow(IdentityText, _compact ? 0 : 1); Grid.SetColumn(IdentityText, _compact ? 1 : 0); Grid.SetColumnSpan(IdentityText, _compact ? 1 : 2);
        Cover.Width = Cover.Height = (double)Microsoft.UI.Xaml.Application.Current.Resources[_compact ? "KoukeiAudioPageCompactArtworkSize" : "KoukeiDetailCollectionArtworkSize"];
        SecondaryControls.Visibility = Visible(!_compact);
        TrackTitle.MaxLines = _compact ? 1 : 2;
        AlbumButton.Visibility = Visible(!_compact && _model?.Detail?.CollectionId is not null);
    }

    private void Back_Click(object sender, RoutedEventArgs args) => Shell?.ReturnFromAudioPlayer();
    private void Library_Click(object sender, RoutedEventArgs args) => Shell?.Navigate(typeof(MediaCategoryPage), new MediaLibraryNavigationRoute(MediaLibraryItemKind.Audio, MediaLibraryCategory.Music));
    private void Queue_Click(object sender, RoutedEventArgs args)
    {
        QueueButton.Focus(FocusState.Programmatic);
        Shell?.TogglePlaybackQueueSidebar(MediaLibraryItemKind.Audio);
    }
    private async void Play_Click(object sender, RoutedEventArgs args) => await _session.TogglePlaybackAsync();
    private async void Retry_Click(object sender, RoutedEventArgs args) => await _session.RetryAsync();
    private async void Previous_Click(object sender, RoutedEventArgs args) => await _session.PreviousAsync();
    private async void Next_Click(object sender, RoutedEventArgs args) => await _session.NextAsync();
    private async void Rewind_Click(object sender, RoutedEventArgs args) => await _session.SeekByAsync(-15);
    private async void Forward_Click(object sender, RoutedEventArgs args) => await _session.SeekByAsync(15);
    private async void Mute_Click(object sender, RoutedEventArgs args) => await _session.ToggleMuteAsync();
    private void Shuffle_Click(object sender, RoutedEventArgs args) => _session.ToggleShuffle();
    private void Repeat_Click(object sender, RoutedEventArgs args) => _session.CycleRepeat();
    private void Seek_Started(object? sender, EventArgs args) => _seeking = true;
    private void Seek_Canceled(object? sender, EventArgs args) { _seeking = false; _session.CancelPreview(); }
    private async void Seek_Completed(object? sender, PlayerSeekBarSeekCompletedEventArgs args)
    {
        if (!_seeking) return;
        _seeking = false;
        await _session.SeekAsync(args.Value);
    }
    private void Seek_ValueChanged(object? sender, PlayerSeekBarValueChangedEventArgs args) { if (!_updating && _seeking) _session.PreviewSeek(args.NewValue); }
    private async void Volume_Changed(object sender, RangeBaseValueChangedEventArgs args) { if (!_updating && _loaded) await _session.SetVolumeAsync(args.NewValue); }

    private void Lyrics_ManualInput(object sender, PointerRoutedEventArgs args) { _following = false; UpdateFollowButton(); }
    private void Lyrics_KeyDown(object sender, KeyRoutedEventArgs args)
    {
        if (args.Key is VirtualKey.Up or VirtualKey.Down or VirtualKey.PageUp or VirtualKey.PageDown or VirtualKey.Home or VirtualKey.End)
        { _following = false; UpdateFollowButton(); }
    }
    private void UpdateFollowButton() => FollowButton.Visibility = Visible(!_following && _model.Lyrics.IsSynchronized);
    private void ScrollToCurrent()
    {
        if (_activeLine >= 0 && _activeLine < _lines.Count)
            MotionHelper.BringIntoView(LyricsList, _lines[_activeLine], MotionIntent.PlaybackFollow, ScrollIntoViewAlignment.Default, .4);
    }
    private void Follow_Click(object sender, RoutedEventArgs args) { _following = true; UpdateFollowButton(); ScrollToCurrent(); }
    private async void Lyrics_ItemClick(object sender, ItemClickEventArgs args)
    {
        if (args.ClickedItem is AudioLyricLineViewModel { Timestamp: { } timestamp })
        { _following = true; UpdateFollowButton(); await _session.SeekAsync(AudioLyricsTimeline.SeekPosition(timestamp, _model.Preferences.OffsetMilliseconds)); }
    }

    private MenuFlyoutItem MenuItem(string key, Action action, bool enabled = true)
    {
        var item = new MenuFlyoutItem { Text = T(key), IsEnabled = enabled };
        item.Click += (_, _) => action();
        return item;
    }
    private void MoreMenu_Opening(object sender, object args)
    {
        MoreMenu.Items.Clear();
        if (_compact)
        {
            var shuffle = new ToggleMenuFlyoutItem { Text = T("Shuffle"), IsChecked = _session.Shuffle };
            shuffle.Click += (_, _) => _session.ToggleShuffle(); MoreMenu.Items.Add(shuffle);
            MoreMenu.Items.Add(MenuItem(RepeatKey(), _session.CycleRepeat));
            var speed = new MenuFlyoutSubItem { Text = T("Speed") }; AddSpeeds(speed.Items); MoreMenu.Items.Add(speed);
            MoreMenu.Items.Add(new MenuFlyoutSeparator());
        }
        if (_model.Detail is not null)
        {
            MoreMenu.Items.Add(MenuItem("Details", OpenDetails));
            if (_model.Detail.CollectionId is not null) MoreMenu.Items.Add(MenuItem("Collection", OpenAlbum));
            MoreMenu.Items.Add(MenuItem("AddPlaylist", () => _ = AddPlaylistAsync()));
        }
        MoreMenu.Items.Add(MenuItem("OpenLocation", () => _ = OpenLocationAsync(), _model.Path is not null));
    }
    private void SpeedMenu_Opening(object sender, object args) { SpeedMenu.Items.Clear(); AddSpeeds(SpeedMenu.Items); }
    private void AddSpeeds(IList<MenuFlyoutItemBase> items)
    {
        foreach (var speed in new[] { .5, .75, 1, 1.25, 1.5, 1.75, 2 })
        {
            var item = new ToggleMenuFlyoutItem { Text = $"{speed:0.##}×", IsChecked = Math.Abs(_session.State.Speed - speed) < .01, IsEnabled = _session.CanControl };
            item.Click += async (_, _) => await _session.SetSpeedAsync(speed); items.Add(item);
        }
    }
    private void LyricsMenu_Opening(object sender, object args)
    {
        LyricsMenu.Items.Clear();
        LyricsMenu.Items.Add(MenuItem("ChooseLyrics", () => ChooseLyrics_Click(this, new RoutedEventArgs())));
        LyricsMenu.Items.Add(MenuItem("Automatic", () => _ = _model.SaveAsync(new(), _model.Generation)));
        LyricsMenu.Items.Add(MenuItem("ReloadLyrics", () => _ = _model.ReloadAsync()));
        if (_model.Lyrics.IsSynchronized)
        {
            LyricsMenu.Items.Add(new MenuFlyoutSeparator());
            LyricsMenu.Items.Add(MenuItem("Earlier", () => AdjustOffset(-500), _model.Preferences.OffsetMilliseconds > -30000));
            LyricsMenu.Items.Add(MenuItem("Later", () => AdjustOffset(500), _model.Preferences.OffsetMilliseconds < 30000));
            LyricsMenu.Items.Add(MenuItem("ResetOffset", () => AdjustOffset(-_model.Preferences.OffsetMilliseconds)));
        }
    }
    private void AdjustOffset(int delta) => _ = _model.SaveAsync(_model.Preferences with
        { OffsetMilliseconds = Math.Clamp(_model.Preferences.OffsetMilliseconds + delta, -30000, 30000) }, _model.Generation);
    private async void ChooseLyrics_Click(object sender, RoutedEventArgs args)
    {
        var generation = _model.Generation;
        try
        {
            var picker = new FileOpenPicker { ViewMode = PickerViewMode.List, SuggestedStartLocation = PickerLocationId.MusicLibrary };
            picker.FileTypeFilter.Add(".lrc");
            InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(App.MainWindow));
            var file = await picker.PickSingleFileAsync();
            if (file is not null && _loaded && generation == _model.Generation) await _model.SaveAsync(new(file.Path, 0), generation);
        }
        catch (Exception ex) { if (_loaded && generation == _model.Generation) ShowActionError(ex); }
    }
    private async void ReloadLyrics_Click(object sender, RoutedEventArgs args)
    {
        if (_model.ErrorKey == "PreferencesReadError") RefreshMedia(force: true); else await _model.ReloadAsync();
    }

    private async void Favorite_Click(object sender, RoutedEventArgs args)
    {
        if (_favoriteBusy || _model.Detail is not { } detail) return;
        _favoriteBusy = true; FavoriteButton.IsEnabled = false;
        try
        {
            using var scope = App.Services.CreateScope();
            await scope.ServiceProvider.GetRequiredService<IMediaLibraryBus>().SetFavoriteAsync(detail.Id, !detail.IsFavorite);
            _libraryChanges.Publish();
        }
        catch (Exception ex) { if (_loaded) ShowActionError(ex); }
        finally { _favoriteBusy = false; if (_loaded) FavoriteButton.IsEnabled = true; }
    }
    private void Album_Click(object sender, RoutedEventArgs args) => OpenAlbum();
    private void OpenAlbum()
    {
        if (_model.Detail is { CollectionId: { } id } detail)
            Shell?.Navigate(typeof(MediaCollectionDetailPage), new MediaCollectionNavigationRoute(id, new(MediaLibraryItemKind.Audio, detail.Category)));
    }
    private void OpenDetails()
    {
        if (_model.Detail is { } detail)
            Shell?.Navigate(typeof(MediaDetailPage), new MediaDetailNavigationRoute(detail.Id, new MediaLibraryNavigationRoute(MediaLibraryItemKind.Audio, detail.Category)));
    }
    private async Task AddPlaylistAsync()
    {
        if (_model.Detail is not { } detail) return;
        try
        {
            using var scope = App.Services.CreateScope();
            var bus = scope.ServiceProvider.GetRequiredService<IPlaylistBus>();
            var selected = await PlaylistPickerHelper.ChooseOrCreateAsync(XamlRoot, bus, scope.ServiceProvider.GetRequiredService<IMediaLifecycleBus>(), Resource);
            if (selected is not null) await bus.AddItemsAsync(selected.Id, new[] { detail.Id }, selected.Revision);
        }
        catch (Exception ex) { if (_loaded) ShowActionError(ex); }
    }
    private async Task OpenLocationAsync()
    {
        if (_model.Path is not { } path) return;
        try
        {
            var folder = await StorageFolder.GetFolderFromPathAsync(Path.GetDirectoryName(path)!);
            var options = new FolderLauncherOptions();
            if (File.Exists(path)) options.ItemsToSelect.Add(await StorageFile.GetFileFromPathAsync(path));
            if (!await Launcher.LaunchFolderAsync(folder, options)) throw new IOException(T("LocationFailed"));
        }
        catch (Exception ex) { if (_loaded) ShowActionError(ex); }
    }
    private void ShowActionError(Exception ex)
    {
        _actionError = ex.Message;
        PlaybackError.Title = T("ActionFailed"); PlaybackError.Message = ex.Message;
        PlaybackError.IsOpen = true; Scaffold.IsNoticeVisible = true;
    }
    private void PlaybackError_Closed(InfoBar sender, InfoBarClosedEventArgs args)
    {
        _actionError = null;
        Scaffold.IsNoticeVisible = false;
    }
}

/// <summary>One upcoming entry of the playback queue.</summary>
public sealed class AudioUpNextItem(PlaybackQueueItem item)
{
    public Guid QueueEntryId { get; } = item.QueueEntryId;

    public string Title { get; } = item.Title;

    public string Artist { get; } = item.Artist ?? string.Empty;

    public Microsoft.UI.Xaml.Media.ImageSource? Thumbnail { get; } =
        string.IsNullOrWhiteSpace(item.ThumbnailPath) || !File.Exists(item.ThumbnailPath)
            ? null
            : new BitmapImage { DecodePixelWidth = 80, UriSource = new Uri(item.ThumbnailPath) };
}
