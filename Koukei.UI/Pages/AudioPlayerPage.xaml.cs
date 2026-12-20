using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Koukei.Audio;
using Koukei.Application.Models;
using Koukei.UI.Controls;
using Koukei.UI.Helpers;
using Koukei.UI.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.Windows.ApplicationModel.Resources;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.Storage.Streams;
using Windows.System;
using Windows.UI;
using Windows.UI.ViewManagement;
using WinRT.Interop;

namespace Koukei.UI.Pages;

public sealed partial class AudioPlayerPage : Page
{
    private readonly ResourceLoader _resources = new();
    private readonly UISettings _uiSettings = new();
    private readonly AccessibilitySettings _accessibility = new();
    private bool _highContrast;
    private readonly AudioPlayerSession _session;
    private readonly ShortcutStore _keys = App.Services.GetRequiredService<ShortcutProfiles>().Music;
    internal bool IsSeeking => _seeking;
    private readonly IAudioOutputService _output;
    private readonly AudioLyricsPreferenceStore _preferences;
    private readonly AudioPlayerPageModel _model;
    private readonly PlaybackCoordinator _queue;
    private AudioQueueRow[] _queueRows = [];
    private IReadOnlyList<AudioLyricLineViewModel> _lines = Array.Empty<AudioLyricLineViewModel>();
    private AudioLyricsDocument? _document;
    private (long Version, Guid? Id, string? Attachment) _identity;
    private int _activeLine = -1;
    private bool _loaded, _updating, _seeking, _following = true, _compact;
    private long _artworkVersion;
    private string? _actionError;
    private bool _outputRecovery, _restoreOutputFocus;
    // Ambience: the sampled cover colour (null without artwork) and the glow brush it tints.
    private Color? _ambientSource;
    private RadialGradientBrush? _ambientBrush;
    private static MainWindow? Shell => App.MainWindow as MainWindow;

    // Frame.Navigate requires a parameterless entry point.
    public AudioPlayerPage() : this(App.Services.GetRequiredService<AudioPlayerSession>(),
        App.Services.GetRequiredService<PlaybackCoordinator>(), App.Services.GetRequiredService<AudioLyricsPreferenceStore>(),
        App.Services.GetRequiredService<AudioOutputServices>()) { }

    internal AudioPlayerPage(AudioPlayerSession session, PlaybackCoordinator queue,
        AudioLyricsPreferenceStore preferences, AudioOutputServices output)
    {
        _session = session;
        _queue = queue;
        _preferences = preferences;
        _output = output.Output;
        InitializeComponent();
        AudioNetwork.GoLive += () => Shell?.ReturnToLive();
        ((ScrollViewer)OutputFlyout.Content).Content = new AudioOutputControl(output)
        {
            MaxWidth = (double)Microsoft.UI.Xaml.Application.Current.Resources["KoukeiAudioOutputFlyoutMaximumWidth"]
        };
        _model = _session.GetLyrics(_preferences);
        HeadingText.Set(PageTitle, T("Title"));
        LyricsTab.Text = T("Lyrics");
        QueueTab.Text = T("QueueTab");
        AutomationProperties.SetName(SideTabs, T("Title"));
        AutomationProperties.SetName(QueueList, T("Queue"));
        EmptyTitle.Text = T("EmptyTitle"); EmptyBody.Text = T("EmptyBody"); LibraryButton.Content = T("OpenFiles");
        QueueEmptyTitle.Text = T("QueueEmpty"); QueueEmptyBody.Text = T("QueueEmptyBody");
        QueueOpenButton.Content = T("OpenFiles");
        FollowLabel.Text = T("Follow");
        ChooseLyricsButton.Content = T("ChooseLyrics");
        LyricsRetryButton.Content = T("Retry"); RetryButton.Content = T("Retry");
        VolumeLabel.Text = T("Volume");
        Label(BackButton, "Back");
        ShortcutKeyboard.SetHint(BackButton, T("Back"), MainWindow.MusicBackKey, _resources);
        Label(MoreButton, "More");
        Label(VolumeButton, "Volume"); Label(LyricsMenuButton, "LyricsSettings");
        Label(StopLineLoop, "StopLineLoop");
        Label(PreviousLyricMatch, "PreviousMatch");
        Label(NextLyricMatch, "NextMatch");
        Label(CloseLyricSearch, "CloseSearch");
        LyricSearchBox.PlaceholderText = T("SearchLyrics");
        AutomationProperties.SetName(LyricSearchBox, T("SearchLyrics"));
        AutomationProperties.SetName(LyricsList, T("Lyrics"));
        AutomationProperties.SetName(SeekBar, T("Seek"));
        AutomationProperties.SetName(VolumeSlider, T("Volume"));
        LyricsList.AddHandler(PointerWheelChangedEvent, new PointerEventHandler(Lyrics_ManualInput), true);
        LyricsList.AddHandler(PointerPressedEvent, new PointerEventHandler(Lyrics_ManualInput), true);
        if (MotionHelper.AnimationsEnabled)
            AmbientGlow.OpacityTransition = new ScalarTransition { Duration = AmbienceDuration };
    }

    private static TimeSpan AmbienceDuration => TimeSpan.FromMilliseconds(
        (double)Microsoft.UI.Xaml.Application.Current.Resources["KoukeiMotionArtworkMilliseconds"]);

    private string T(string key) => _resources.GetString("AudioPage_" + key);
    private void Label(DependencyObject control, string key, ShortcutAction? action = null)
    {
        var text = T(key);
        AutomationProperties.SetName(control, text);
        if (action.HasValue) ShortcutKeyboard.SetHint(control, text, _keys[action.Value], _resources);
        else ToolTipService.SetToolTip(control, text);
    }

    private void RefreshKeyHints()
    {
        ShortcutKeyboard.SetVolumeHelp(_keys, _resources, VolumeButton);
        Label(QueueButton, "Queue", ShortcutAction.ShowQueue);
        Label(FollowButton, "Follow", ShortcutAction.ShowLyrics);
        Label(PreviousButton, "Previous", ShortcutAction.PreviousTrack);
        Label(NextButton, "Next", ShortcutAction.NextTrack);
        Label(ShuffleButton, "Shuffle", ShortcutAction.Shuffle);
        ShortcutKeyboard.SetHint(LyricsTab, LyricsSourceText.Text, _keys[ShortcutAction.ShowLyrics], _resources);
    }

    private void MusicKeysChanged(object? sender, EventArgs args)
    {
        RefreshKeyHints();
        RefreshState();
    }
    private static Visibility Visible(bool value) => value ? Visibility.Visible : Visibility.Collapsed;

    private void Page_Loaded(object sender, RoutedEventArgs args)
    {
        if (_loaded) return;
        _loaded = true;
        _highContrast = _accessibility.HighContrast;
        _options.Changed += PlayerOptionsChanged;
        _keys.Changed += MusicKeysChanged;
        RefreshKeyHints();
        SeekBar.SmallChange = _options.MusicSeekSeconds;
        _session.StateChanged += Session_StateChanged;
        _session.PositionChanged += Session_PositionChanged;
        _session.MediaChanged += Session_MediaChanged;
        _model.Changed += Model_Changed;
        _queue.PlaybackQueueChanged += Queue_Changed;
        RefreshQueue();
        RefreshState(); UpdateLayoutMode();
        RefreshMedia(force: true);
        RefreshModel();
        MainWindow.FocusPlaybackSurface(this);
        if (SideTabs.SelectedItem == QueueTab) FocusCurrentTrack();
    }

    private void Page_Unloaded(object sender, RoutedEventArgs args)
    {
        if (!_loaded) return;
        _loaded = false;
        StopLyricMotion();
        _options.Changed -= PlayerOptionsChanged;
        _keys.Changed -= MusicKeysChanged;
        _restoreOutputFocus = false;
        _session.StateChanged -= Session_StateChanged;
        _session.PositionChanged -= Session_PositionChanged;
        _session.MediaChanged -= Session_MediaChanged;
        _model.Changed -= Model_Changed;
        _queue.PlaybackQueueChanged -= Queue_Changed;
        CloseLyricTools();
        _artworkVersion++;
        if (_seeking) { _seeking = false; _session.CancelPreview(); }
    }

    private void Session_StateChanged(object? sender, EventArgs args) => RefreshState();
    private void Session_PositionChanged(object? sender, EventArgs args) => RefreshPosition();
    private void Session_MediaChanged(object? sender, EventArgs args) => RefreshMedia();
    private void Model_Changed(object? sender, EventArgs args) { if (_loaded) RefreshModel(); }
    private AudioMediaMetadata? _displayMetadata;
    private void RefreshMedia(bool force = false)
    {
        var item = _session.CurrentItem;
        var identity = (_session.MediaVersion, item?.QueueEntryId, item?.PreferredAttachmentPath);
        var metadata = _session.Metadata;
        var changed = identity != _identity;
        var stream = metadata != null && Koukei.Mpv.NetworkMedia.IsKey(metadata.FilePath);
        var title = stream ? metadata!.Title : item?.Title ?? metadata?.Title ?? T("Loading");
        if (!force && !changed && ReferenceEquals(metadata, _displayMetadata) && TrackTitle.Text == title) return;
        if (force || changed)
        {
            CloseLyricTools();
            _identity = identity;
            if (_activeLine >= 0 && _activeLine < _lines.Count) _lines[_activeLine].IsActive = false;
            _following = true; _seeking = false; _activeLine = -1;
        }
        _displayMetadata = metadata;
        HeadingText.Set(TrackTitle, title);
        ToolTipService.SetToolTip(TrackTitle, TrackTitle.Text);
        ArtistText.Text = stream ? metadata!.Artist ?? string.Empty : item?.MediaId is not null
            ? item.Artist ?? string.Empty
            : item?.Artist ?? _session.Metadata?.Artist ?? string.Empty;
        ArtistText.Visibility = Visible(!string.IsNullOrWhiteSpace(ArtistText.Text));
        AutomationProperties.SetName(Artwork, TrackTitle.Text);
        _ = LoadArtworkAsync();
        RefreshState();
    }

    private async Task LoadArtworkAsync()
    {
        var version = ++_artworkVersion;
        Artwork.Source = null;
        Color? ambient = null;
        try
        {
            var bitmap = new BitmapImage { DecodePixelType = DecodePixelType.Logical, DecodePixelWidth = (int)(double)Microsoft.UI.Xaml.Application.Current.Resources["KoukeiAudioPageWideArtworkSize"] };
            var thumbnail = _session.CurrentItem?.ThumbnailPath;
            if (!string.IsNullOrWhiteSpace(thumbnail) && File.Exists(thumbnail))
            {
                bitmap.UriSource = new Uri(Path.GetFullPath(thumbnail));
                var file = await StorageFile.GetFileFromPathAsync(Path.GetFullPath(thumbnail));
                using var stream = await file.OpenReadAsync();
                ambient = await SampleAmbientColorAsync(stream);
            }
            else if (_session.Metadata?.AlbumArt is { Length: > 0 } bytes)
            {
                using var stream = new InMemoryRandomAccessStream();
                using (var writer = new DataWriter(stream.GetOutputStreamAt(0)))
                { writer.WriteBytes(bytes); await writer.StoreAsync(); }
                stream.Seek(0);
                await bitmap.SetSourceAsync(stream);
                stream.Seek(0);
                ambient = await SampleAmbientColorAsync(stream);
            }
            else bitmap = null;
            if (_loaded && version == _artworkVersion) Artwork.Source = bitmap;
        }
        catch { /* The branded placeholder remains visible for unavailable artwork. */ }
        if (_loaded && version == _artworkVersion) await ChangeAmbienceAsync(ambient, version);
    }

    /// <summary>
    /// Averages a 24 px rendition of the cover, favouring colourful mid-tones so near-black
    /// borders and white backgrounds do not wash the result out. Runs on the decoder, not the UI.
    /// </summary>
    private static async Task<Color?> SampleAmbientColorAsync(IRandomAccessStream stream)
    {
        try
        {
            var decoder = await BitmapDecoder.CreateAsync(stream);
            var transform = new BitmapTransform { ScaledWidth = 24, ScaledHeight = 24, InterpolationMode = BitmapInterpolationMode.Fant };
            var data = await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Straight, transform,
                ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage);
            var pixels = data.DetachPixelData();
            double red = 0, green = 0, blue = 0, total = 0;
            for (var index = 0; index + 3 < pixels.Length; index += 4)
            {
                double b = pixels[index] / 255d, g = pixels[index + 1] / 255d, r = pixels[index + 2] / 255d, a = pixels[index + 3] / 255d;
                var max = Math.Max(r, Math.Max(g, b));
                var min = Math.Min(r, Math.Min(g, b));
                var saturation = max <= 0 ? 0 : (max - min) / max;
                var lightness = (max + min) / 2;
                var weight = a * (0.15 + saturation) * (1 - Math.Abs(lightness - 0.5) * 1.2);
                red += r * weight; green += g * weight; blue += b * weight; total += weight;
            }
            return total <= 0 ? null : Color.FromArgb(255, (byte)(red / total * 255), (byte)(green / total * 255), (byte)(blue / total * 255));
        }
        catch { return null; }
    }

    private async Task ChangeAmbienceAsync(Color? source, long version)
    {
        if (AmbientGlow.Opacity > 0 && MotionHelper.AnimationsEnabled)
        {
            AmbientGlow.Opacity = 0;
            await Task.Delay(AmbienceDuration);
            if (!_loaded || version != _artworkVersion) return;
        }
        _ambientSource = source;
        ApplyAmbience();
    }

    /// <summary>
    /// Keep the cover tint local and low in saturation so the transport and lyrics stay readable.
    /// </summary>
    private void ApplyAmbience()
    {
        var showAmbience = !_highContrast;
        var elevationKey = _compact ? "KoukeiCompactCoverElevation" : "KoukeiCoverElevation";
        Cover.Translation = showAmbience
            ? new(0, 0, (float)(double)Microsoft.UI.Xaml.Application.Current.Resources[elevationKey])
            : default;
        if (!showAmbience)
        {
            AmbientGlow.Visibility = Visibility.Collapsed;
            return;
        }

        var source = _ambientSource ?? ((SolidColorBrush)AmbientAccent.Background).Color;
        var tint = Tame(source, ActualTheme == ElementTheme.Light);
        _ambientBrush ??= new RadialGradientBrush
        {
            MappingMode = BrushMappingMode.RelativeToBoundingBox,
            GradientStops =
            {
                new GradientStop { Offset = 0 },
                new GradientStop { Offset = 0.55 },
                new GradientStop { Offset = 1 }
            }
        };
        _ambientBrush.GradientStops[0].Color = tint;
        _ambientBrush.GradientStops[1].Color = Color.FromArgb(112, tint.R, tint.G, tint.B);
        _ambientBrush.GradientStops[2].Color = Color.FromArgb(0, tint.R, tint.G, tint.B);
        // Centred behind the cover and fading out before the page's top edge, so the glow never
        // meets the title bar as a hard band.
        var center = _compact ? new Windows.Foundation.Point(0.15, 0.28) : new Windows.Foundation.Point(0.26, 0.44);
        _ambientBrush.Center = center;
        _ambientBrush.GradientOrigin = center;
        _ambientBrush.RadiusX = _compact ? 0.40 : 0.38;
        _ambientBrush.RadiusY = _compact ? 0.28 : 0.46;
        AmbientGlow.Background = _ambientBrush;
        AmbientGlow.Visibility = Visibility.Visible;
        AmbientGlow.Opacity = (double)Microsoft.UI.Xaml.Application.Current.Resources["KoukeiAudioAmbientOpacity"];
    }

    private static Color Tame(Color color, bool lightTheme)
    {
        double r = color.R / 255d, g = color.G / 255d, b = color.B / 255d;
        var max = Math.Max(r, Math.Max(g, b));
        var min = Math.Min(r, Math.Min(g, b));
        var delta = max - min;
        var hue = delta == 0 ? 0 : max == r ? 60 * (((g - b) / delta + 6) % 6) : max == g ? 60 * ((b - r) / delta + 2) : 60 * ((r - g) / delta + 4);
        var lightness = (max + min) / 2;
        var saturation = delta == 0 ? 0 : delta / (1 - Math.Abs(2 * lightness - 1));
        saturation = Math.Min(saturation * 0.8, 0.26);
        lightness = lightTheme ? 0.8 : 0.4;
        var chroma = (1 - Math.Abs(2 * lightness - 1)) * saturation;
        var x = chroma * (1 - Math.Abs(hue / 60 % 2 - 1));
        var m = lightness - chroma / 2;
        (double R, double G, double B) rgb = hue switch
        {
            < 60 => (chroma, x, 0),
            < 120 => (x, chroma, 0),
            < 180 => (0, chroma, x),
            < 240 => (0, x, chroma),
            < 300 => (x, 0, chroma),
            _ => (chroma, 0, x)
        };
        return Color.FromArgb(255, (byte)Math.Round((rgb.R + m) * 255), (byte)Math.Round((rgb.G + m) * 255), (byte)Math.Round((rgb.B + m) * 255));
    }

    private void Page_ActualThemeChanged(FrameworkElement sender, object args) => DispatcherQueue.TryEnqueue(() =>
    {
        if (!_loaded) return;
        _highContrast = _accessibility.HighContrast;
        var fullContrast = !_model.Lyrics.IsSynchronized || _highContrast;
        foreach (var line in _lines) line.FullContrast = fullContrast;
        RefreshPosition();
        ApplyAmbience();
    });

    private void Queue_Changed(object? sender, EventArgs args) =>
        DispatcherQueue.TryEnqueue(() => { if (_loaded) RefreshQueue(); });

    private void RefreshQueue()
    {
        var queue = _queue.PlaybackQueue;
        // Changing tracks must not reset keyboard focus or the user's scroll position.
        if (queue.Count == _queueRows.Length && queue.Zip(_queueRows).All(pair => pair.Second.Matches(pair.First)))
        {
            for (var i = 0; i < queue.Count; i++) _queueRows[i].IsCurrent = queue[i].IsCurrent;
        }
        else
        {
            var current = T("QueueCurrent");
            _queueRows = queue.Select(item => new AudioQueueRow(item, current)).ToArray();
            QueueList.ItemsSource = _queueRows;
        }
        QueueTab.Text = string.Format(CultureInfo.CurrentCulture, "{0}  {1}", T("QueueTab"), queue.Count);
        RefreshSidePanel();
    }

    private async void Queue_ItemClick(object sender, ItemClickEventArgs args)
    {
        if (args.ClickedItem is AudioQueueRow row)
            await _session.RunAsync(() => Shell?.PlayQueueEntryAsync(row.QueueEntryId) ?? _queue.PlayQueueItemAsync(row.QueueEntryId));
    }

    private async void Queue_PreviewKeyDown(object sender, KeyRoutedEventArgs args)
    {
        if (args.Key != VirtualKey.Enter || QueueRowActions.GetPlaybackTarget(args.OriginalSource) is not AudioQueueRow row) return;
        args.Handled = true;
        await _session.RunAsync(() => Shell?.PlayQueueEntryAsync(row.QueueEntryId) ?? _queue.PlayQueueItemAsync(row.QueueEntryId));
    }

    private void QueueRowMore_Click(object sender, RoutedEventArgs args)
    {
        if (sender is Button { DataContext: AudioQueueRow row } anchor)
            QueueRowActions.ShowMenu(anchor, row.QueueEntryId, RemoveQueueRowAsync);
    }

    private Task RemoveQueueRowAsync(Guid id) => _session.RunAsync(() => _queue.RemoveQueueItemAsync(id));

    private void SideTabs_SelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        if (!_loaded) return;
        if (SideTabs.SelectedItem == QueueTab)
        {
            StopLyricMotion();
            CloseSearch(false);
        }
        RefreshSidePanel();
        if (_following && SideTabs.SelectedItem == LyricsTab) ScrollToCurrent();
    }

    private void RefreshSidePanel()
    {
        var queue = SideTabs.SelectedItem == QueueTab;
        UIElement content = !queue ? LyricsBody : _queueRows.Length > 0 ? QueueList : QueueEmpty;
        ShowPanelContent(content, LyricsBody, QueueList, QueueEmpty);
        LyricsMenuButton.Visibility = Visible(!queue);
        StopLineLoop.Visibility = Visible(!queue && _loopIndex >= 0);
        UpdatePanelDetails();
        UpdateFollowButton();
    }

    // These controls share a grid cell. Retire the previous content before
    // revealing the new one, including during tab and focus changes.
    private static void ShowPanelContent(UIElement? selected, params ReadOnlySpan<UIElement> controls)
    {
        foreach (var control in controls)
            if (control != selected) control.Visibility = Visibility.Collapsed;
        if (selected != null) selected.Visibility = Visibility.Visible;
    }

    private void LyricsPanel_SizeChanged(object sender, SizeChangedEventArgs args)
    {
        UpdatePanelDetails();
        UpdateFollowButton();
    }

    private void UpdatePanelDetails()
    {
        // Reserve a usable row when a notice or larger text leaves little vertical space.
        var minimum = (double)Microsoft.UI.Xaml.Application.Current.Resources["KoukeiAudioPanelDetailsMinHeight"];
        var fits = LyricsPanel.ActualHeight >= minimum * _uiSettings.TextScaleFactor;
        UIElement? details = QueueList.Visibility == Visibility.Visible ? QueueModeText
            : LyricsBody.Visibility == Visibility.Visible && (LyricsList.Visibility == Visibility.Visible || _lyricMessage != null)
                ? LyricDetails : null;
        ShowPanelContent(fits || _searching || _lyricMessage != null ? details : null, LyricDetails, QueueModeText);
    }

    private void RefreshState()
    {
        _updating = true;
        try
        {
            var state = _session.State;
            IdentityHost.Visibility = Transport.Visibility = LyricsPanel.Visibility = Visible(_session.HasMedia);
            EmptyState.Visibility = Visible(!_session.HasMedia);
            QueueButton.IsEnabled = _session.HasMedia;
            PlaybackStatusPill.Visibility = Visible(state.Status != AudioPlaybackStatus.Playing);
            PlaybackStatus.Text = T(state.Status switch
            {
                AudioPlaybackStatus.Playing => "Playing", AudioPlaybackStatus.Paused => "Paused",
                AudioPlaybackStatus.Loading => "Loading", AudioPlaybackStatus.Failed => "PlaybackFailed",
                AudioPlaybackStatus.Stopped => "Ended", _ => "EmptyTitle"
            });
            var statusGlyph = state.Status switch
            {
                AudioPlaybackStatus.Playing => "\uF5B0", AudioPlaybackStatus.Paused => "\uF8AE",
                AudioPlaybackStatus.Stopped => "\uE72C", AudioPlaybackStatus.Failed => "\uE783", _ => null
            };
            PlaybackStatusGlyph.Visibility = Visible(statusGlyph is not null);
            if (statusGlyph is not null) PlaybackStatusGlyph.Glyph = statusGlyph;
            RefreshError();
            PlayIcon.Glyph = state.Status == AudioPlaybackStatus.Playing ? "\uF8AE" : "\uF5B0";
            AutomationProperties.SetItemStatus(PlayButton, PlaybackStatus.Text);
            Label(PlayButton, state.Status == AudioPlaybackStatus.Playing ? "Pause" : state.Status == AudioPlaybackStatus.Stopped ? "Replay" : "Play", ShortcutAction.PlayPause);
            PlayButton.IsEnabled = _session.CanControl;
            NextButton.IsEnabled = _session.CanNext; PreviousButton.IsEnabled = _session.CanPrevious;
            SeekBar.IsEnabled = _session.CanSeek;
            AudioNetwork.Update(state.Status == AudioPlaybackStatus.Failed ? null : state.Network, _session.CanSeek);
            SeekBar.BufferedUntil = _session.CanSeek && state.Network is { } cache ? state.Position + cache.Seconds : 0;
            SeekBar.Maximum = Math.Max(1, state.Duration);
            VolumeSlider.Value = _session.Volume;
            VolumeButton.IsEnabled = VolumeSlider.IsEnabled = MuteButton.IsEnabled = SpeedButton.IsEnabled = _session.CanControl && !state.IsDoP;
            VolumeIcon.Glyph = state.IsMuted || _session.Volume <= 0 ? "\uE74F" : "\uE767";
            MuteButton.Content = T(state.IsMuted ? "Unmute" : "Mute");
            ShortcutKeyboard.SetHint(MuteButton, (string)MuteButton.Content, _keys[ShortcutAction.Mute], _resources);
            ShuffleButton.IsChecked = _session.Shuffle;
            QueueModeText.Text = T((_session.Shuffle, _session.Repeat) switch
            {
                (_, AudioRepeatMode.One) => "RepeatOne",
                (true, AudioRepeatMode.All) => "QueueShuffleRepeat",
                (true, _) => "QueueShuffle",
                (false, AudioRepeatMode.All) => "QueueRepeatAll",
                _ => "QueueInOrder"
            });
            AutomationProperties.SetHelpText(QueueTab, QueueModeText.Text);
            ShortcutKeyboard.SetHint(QueueTab, QueueModeText.Text, _keys[ShortcutAction.ShowQueue], _resources);
            RepeatIcon.Glyph = _session.Repeat == AudioRepeatMode.One ? "\uE8ED" : "\uE8EE";
            RepeatButton.IsChecked = _session.Repeat != AudioRepeatMode.Off;
            Label(RepeatButton, RepeatKey(), ShortcutAction.RepeatMode);
            SpeedButton.Content = state.IsDoP ? "DoP" : string.Format(CultureInfo.CurrentCulture, "{0:0.##}×", state.Speed);
            Label(SpeedButton, state.IsDoP ? "Dop" : "Speed");
        }
        finally { _updating = false; }
        RefreshPosition();
    }

    private string RepeatKey() => _session.Repeat switch { AudioRepeatMode.All => "RepeatAll", AudioRepeatMode.One => "RepeatOne", _ => "RepeatOff" };
    private void RefreshPosition()
    {
        _updating = true;
        if (!_seeking) SeekBar.Value = _session.State.Network != null && !_session.CanSeek ? 0 : _session.Position;
        var positionText = FormatTime(_session.Position);
        var durationText = _session.State.Network != null && !_session.CanSeek ? "—" : FormatTime(_session.State.Duration);
        if (PositionText.Text != positionText) PositionText.Text = positionText;
        if (DurationText.Text != durationText) DurationText.Text = durationText;
        _updating = false;
        if (!_model.Lyrics.IsSynchronized) return;
        var index = AudioLyricsTimeline.ActiveLine(_model.Lyrics.Lines, _session.Position,
            _model.Preferences.OffsetMilliseconds, _model.Preferences.Rate);
        if (index != _activeLine)
        {
            var advance = _activeLine >= 0 && index == _activeLine + 1 && !_seeking &&
                _session.State.Status == AudioPlaybackStatus.Playing;
            StopLyricMotion();
            if (_activeLine >= 0 && _activeLine < _lines.Count) _lines[_activeLine].IsActive = false;
            _activeLine = index;
            if (index >= 0 && index < _lines.Count)
            {
                _lines[index].IsActive = true;
                if (_following && SideTabs.SelectedItem == LyricsTab) ScrollToCurrent(advance: advance);
            }
        }
        RefreshLyricClock();
    }
    // Tabular digits allow the measured total to reserve space for every elapsed time.
    private void DurationText_SizeChanged(object sender, SizeChangedEventArgs args) =>
        PositionText.MinWidth = args.NewSize.Width;

    internal static string FormatTime(double value)
    {
        var time = TimeSpan.FromSeconds(Math.Max(0, double.IsFinite(value) ? value : 0));
        return time.TotalHours >= 1 ? $"{(int)time.TotalHours}:{time.Minutes:00}:{time.Seconds:00}" : $"{(int)time.TotalMinutes}:{time.Seconds:00}";
    }

    private readonly PlayerOptionStore _options = App.Services.GetRequiredService<PlayerOptionStore>();
    private readonly LyricReadingState _reading = new();
    private static (int, bool, bool, int, int, int) LyricStyle(PlayerOptions o) =>
        (o.LyricAlignment, o.ShowTranslation, o.ShowRomanization, o.LyricSpacing, o.LyricWeight, o.LyricOpacity);
    private (int, bool, bool, int, int, int) _lyricStyle;
    private int _followPosition;
    private void PlayerOptionsChanged(object? sender, EventArgs args)
    {
        var options = _options.Current;
        _reading.Smooth = options.SmoothLyricScrolling;
        if (!_reading.Smooth) StopLyricMotion();
        var positionChanged = _followPosition != options.LyricFollowPosition;
        _followPosition = options.LyricFollowPosition;
        SeekBar.SmallChange = _options.MusicSeekSeconds;
        if (_lyricStyle != LyricStyle(options)) RefreshModel();
        else RefreshPosition();
        UpdateLayoutMode();
        if (positionChanged && _following && SideTabs.SelectedItem == LyricsTab) ScrollToCurrent();
    }

    private void RefreshModel()
    {
        var changed = !ReferenceEquals(_document, _model.Lyrics);
        var options = _options.Current;
        _reading.Smooth = options.SmoothLyricScrolling;
        if (_loopIndex >= 0 && (changed || _reading.Offset != _model.Preferences.OffsetMilliseconds || _reading.Rate != _model.Preferences.Rate))
            _ = StopLyricLoopAsync();
        _reading.SetClock(_model.Preferences.OffsetMilliseconds, _model.Preferences.Rate);
        if (changed || _lyricStyle != LyricStyle(options))
        {
            if (changed && _document is not null)
            {
                ClearLyricCalibration();
                CloseSearch(false);
                SetCountdown(0);
            }
            _document = _model.Lyrics;
            _activeLine = -1;
            var fullContrast = !_document.IsSynchronized || _highContrast;
            _followPosition = options.LyricFollowPosition;
            _lyricStyle = LyricStyle(options);
            _lines = _document.Lines.Select(line => new AudioLyricLineViewModel(line, options, _reading, fullContrast)).ToArray();
            LyricsList.ItemsSource = _lines;
            if (_searching) ShowSearchMatch(_match);
        }
        LyricsList.IsItemClickEnabled = _model.Lyrics.IsSynchronized;
        var loading = _model.IsLoading;
        var failed = !loading && _model.ErrorKey is not null;
        var showLyrics = _lines.Count > 0;
        ShowPanelContent(showLyrics ? LyricsList : LyricsEmpty, LyricsList, LyricsEmpty);
        LyricsBusy.IsActive = loading;
        LyricsBusy.Visibility = Visible(loading);
        LyricsEmptyTitle.Text = T(loading ? "LoadingLyrics" : _model.ErrorKey ?? "NoLyrics");
        LyricsEmptyBody.Text = loading ? string.Empty : T(failed ? "LyricsRecovery" : "NoLyricsBody");
        LyricsEmptyBody.Visibility = LyricsActions.Visibility = ChooseLyricsButton.Visibility = Visible(!loading);
        LyricsErrorIcon.Visibility = LyricsRetryButton.Visibility = Visible(failed);
        LyricsMenuButton.IsEnabled = ChooseLyricsButton.IsEnabled = !loading && !_model.IsSaving && _model.Path is not null;
        UpdateLyricsStatus();
        RefreshError();
        RefreshSidePanel(); RefreshPosition();
    }

    private void Page_SizeChanged(object sender, SizeChangedEventArgs args) => UpdateLayoutMode();
    private void UpdateLayoutMode()
    {
        if (PageBody is null || ActualWidth <= 0) return;
        var bodyWidth = PageBody.ActualWidth > 0 ? PageBody.ActualWidth : ActualWidth;
        _compact = bodyWidth < ResponsiveLayout.MediumUpperBound;
        var resources = Microsoft.UI.Xaml.Application.Current.Resources;
        var shortBody = PageBody.ActualHeight < (double)resources["KoukeiAudioPageArtworkSize"];
        PlayerColumn.Width = new GridLength(1, GridUnitType.Star);
        LyricsColumn.Width = _compact ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
        PageBody.ColumnSpacing = _compact ? 0 : (double)resources["KoukeiSpace32"];
        PageBody.RowSpacing = (double)resources[shortBody ? "KoukeiSpace8" : "KoukeiSpace16"];
        LyricsPanel.Padding = (Thickness)resources[shortBody ? "KoukeiAudioLyricsPanelPaddingCompact" : "KoukeiAudioLyricsPanelPadding"];
        LyricsPanel.RowSpacing = (double)resources[shortBody ? "KoukeiSpace4" : "KoukeiSpace8"];
        FollowLabel.Visibility = Visible(!_compact && _uiSettings.TextScaleFactor <= 1.25);
        Identity.RowSpacing = _compact ? 0 : (double)resources["KoukeiSpace24"];
        Grid.SetRowSpan(IdentityHost, _compact ? 1 : 2);
        IdentityHost.MaxHeight = _compact ? PageBody.ActualHeight / 3 : double.PositiveInfinity;
        IdentityHost.VerticalAlignment = _compact ? VerticalAlignment.Top : VerticalAlignment.Center;
        Grid.SetRow(LyricsPanel, _compact ? 1 : 0); Grid.SetColumn(LyricsPanel, _compact ? 0 : 1); Grid.SetRowSpan(LyricsPanel, _compact ? 1 : 2);
        Grid.SetColumnSpan(Cover, _compact ? 1 : 2);
        Grid.SetRow(IdentityText, _compact ? 0 : 1); Grid.SetColumn(IdentityText, _compact ? 1 : 0); Grid.SetColumnSpan(IdentityText, _compact ? 1 : 2);
        TrackTitle.TextAlignment = ArtistText.TextAlignment = _compact ? TextAlignment.Left : TextAlignment.Center;
        PlaybackStatusPill.HorizontalAlignment = _compact ? HorizontalAlignment.Left : HorizontalAlignment.Center;
        PageTitle.Style = (Style)resources[_compact ? "KoukeiSectionTitleTextStyle" : "KoukeiPageTitleTextStyle"];
        TrackTitle.Style = (Style)resources[_compact ? "KoukeiCompactTrackTextStyle" : "KoukeiDisplayTextStyle"];
        LyricsList.FontSize = _options.Current.LyricSize is >= 18 and <= 32 ? _options.Current.LyricSize : (double)resources[_compact || shortBody ? "KoukeiAudioLyricFontSize" : "KoukeiAudioWideLyricFontSize"];
        UpdateArtworkSize();
        Transport.Margin = (Thickness)resources[_compact ? "KoukeiAudioDockMarginCompact" : "KoukeiAudioDockMargin"];
        UpdateTransportLayout();
        if (_loaded) ApplyAmbience();
    }

    private void IdentityText_SizeChanged(object sender, SizeChangedEventArgs args) => UpdateArtworkSize();
    private void UpdateArtworkSize()
    {
        var resources = Microsoft.UI.Xaml.Application.Current.Resources;
        var minimum = (double)resources["KoukeiAudioPageCompactArtworkSize"];
        var available = PageBody.ActualHeight - IdentityText.ActualHeight - Identity.RowSpacing;
        var maximum = (double)resources[PageBody.ActualWidth >= ResponsiveLayout.ExpandedUpperBound
            ? "KoukeiAudioPageWideArtworkSize" : "KoukeiAudioPageArtworkSize"];
        Cover.Width = Cover.Height = _compact ? minimum : Math.Clamp(Math.Floor(available), minimum, maximum);
    }

    private void DockSurface_SizeChanged(object sender, SizeChangedEventArgs args)
    {
        // Keep the seek canvas inside the glass surface when the dock resizes.
        DockSurface.Clip = new RectangleGeometry { Rect = new Windows.Foundation.Rect(default, args.NewSize) };
    }

    private void TransportActions_SizeChanged(object sender, SizeChangedEventArgs args) => UpdateTransportLayout();
    private void UpdateTransportLayout()
    {
        if (TransportActions.ActualWidth <= 0) return;
        // The transport remains centred. Each side can overflow independently into More.
        var sideWidth = (TransportActions.ActualWidth - TransportCenter.ActualWidth) / 2 - TransportActions.ColumnSpacing;
        var icon = VolumeButton.Width;
        var showModes = sideWidth >= ShuffleButton.Width + RepeatButton.Width + PlaybackModes.Spacing;
        var speedLabel = (double)Microsoft.UI.Xaml.Application.Current.Resources["KoukeiAudioSpeedLabelWidth"];
        var speedWidth = speedLabel * _uiSettings.TextScaleFactor + SpeedButton.Padding.Left + SpeedButton.Padding.Right;
        var showSpeed = sideWidth >= icon + SecondaryControls.Spacing + Math.Max(SpeedButton.MinWidth, speedWidth);
        var focus = XamlRoot is { } root ? FocusManager.GetFocusedElement(root) as Control : null;
        var moveFocus = !showModes && (focus == ShuffleButton || focus == RepeatButton) ||
            !showSpeed && (focus == SpeedButton || SpeedMenu.IsOpen);
        if (!showSpeed && SpeedMenu.IsOpen) SpeedMenu.Hide();
        PlaybackModes.Visibility = Visible(showModes);
        SpeedButton.Visibility = Visible(showSpeed);
        if (moveFocus) MoreButton.Focus(FocusState.Keyboard);
    }

    private void Back_Click(object sender, RoutedEventArgs args) => Shell?.ReturnFromAudioPlayer();
    private void Library_Click(object sender, RoutedEventArgs args) => Shell?.OpenFiles();
    private void Queue_Click(object sender, RoutedEventArgs args) => ShowMusicPanel(ShortcutAction.ShowQueue);

    internal void ShowMusicPanel(ShortcutAction action)
    {
        if (action == ShortcutAction.ShowLyrics)
        {
            SideTabs.SelectedItem = LyricsTab;
            FollowCurrentLyrics();
            if (_loaded) MainWindow.FocusPlaybackSurface(this);
            return;
        }
        SideTabs.SelectedItem = QueueTab;
        if (_loaded) FocusCurrentTrack();
    }

    private void FocusCurrentTrack()
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            if (!_loaded || SideTabs.SelectedItem != QueueTab) return;
            // A shortcut from Home reveals both the frame and the virtualized list.
            // Realize the viewport before scrolling and handing off keyboard focus.
            QueueList.UpdateLayout();
            var row = _queueRows.FirstOrDefault(item => item.IsCurrent) ?? _queueRows.FirstOrDefault();
            if (row is null)
            {
                QueueOpenButton.Focus(FocusState.Keyboard);
                return;
            }
            QueueRowActions.FocusItem(QueueList, row);
        });
    }
    private async void Play_Click(object sender, RoutedEventArgs args) => await _session.TogglePlaybackAsync();
    private async void Retry_Click(object sender, RoutedEventArgs args)
    {
        if (!_outputRecovery)
        {
            await _session.RetryAsync();
            return;
        }
        _restoreOutputFocus = RetryButton.FocusState == FocusState.Keyboard;
        OutputFlyout.ShowAt(OutputButton);
    }

    private void OutputFlyout_Opened(object sender, object args) => RefreshError();
    private void OutputFlyout_Closed(object sender, object args)
    {
        if (!_loaded) return;
        RefreshError();
        if (!_restoreOutputFocus) return;
        _restoreOutputFocus = false;
        DispatcherQueue.TryEnqueue(() =>
        {
            if (_loaded && !OutputFlyout.IsOpen)
                (_outputRecovery && PlaybackError.IsOpen ? RetryButton : OutputButton).Focus(FocusState.Keyboard);
        });
    }
    private async void Previous_Click(object sender, RoutedEventArgs args) => await _session.PreviousAsync();
    private async void Next_Click(object sender, RoutedEventArgs args) => await _session.NextAsync();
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
    private void UpdateFollowButton()
    {
        var browsing = !_following && _model.Lyrics.IsSynchronized;
        if (browsing) StopLyricMotion();
        _reading.SetBrowsing(browsing);
        FollowLabel.Visibility = Visible(LyricsPanel.ActualWidth >= 560 && _uiSettings.TextScaleFactor <= 1.2);
        FollowButton.Visibility = Visible(SideTabs.SelectedItem == LyricsTab && LyricsList.Visibility == Visibility.Visible && browsing);
    }
    private void LyricsList_SizeChanged(object sender, SizeChangedEventArgs args)
    {
        if (!_loaded || args.NewSize.Height <= 0) return;
        if (_searching && _match >= 0)
            ScrollToMatch(MotionIntent.InitialPosition);
        else if (_following && SideTabs.SelectedItem == LyricsTab)
            ScrollToCurrent(MotionIntent.InitialPosition);
    }

    private void ScrollToCurrent(MotionIntent intent = MotionIntent.PlaybackFollow, bool advance = false)
    {
        if (_activeLine >= 0 && _activeLine < _lines.Count)
            MotionHelper.BringIntoView(LyricsList, _lines[_activeLine],
                _reading.Smooth && !_highContrast ? intent : MotionIntent.InitialPosition, ScrollIntoViewAlignment.Default,
                _followPosition / 100d, advance ? AnimateLyricFollow : null);
    }
    private void Follow_Click(object sender, RoutedEventArgs args) => FollowCurrentLyrics();
    private void FollowCurrentLyrics() { CloseSearch(false); _following = true; UpdateFollowButton(); ScrollToCurrent(); }
    private async void Lyrics_ItemClick(object sender, ItemClickEventArgs args)
    {
        if (args.ClickedItem is AudioLyricLineViewModel { Timestamp: { } timestamp })
        {
            CloseSearch(false);
            _following = true;
            UpdateFollowButton();
            await _session.SeekAsync(AudioLyricsTimeline.SeekPosition(timestamp, _model.Preferences.OffsetMilliseconds, _model.Preferences.Rate));
        }
    }

    private MenuFlyoutItem MenuItem(string key, Action action, bool enabled = true, ShortcutAction? shortcut = null)
    {
        var item = new MenuFlyoutItem { Text = T(key), IsEnabled = enabled };
        if (shortcut.HasValue) item.KeyboardAcceleratorTextOverride = _keys[shortcut.Value]?.ToString() ?? string.Empty;
        item.Click += (_, _) => action();
        return item;
    }
    private void MoreMenu_Opening(object sender, object args)
    {
        MoreMenu.Items.Clear();
        var mini = MenuItem("MiniPlayer", () => DispatcherQueue.TryEnqueue(() => Shell?.ShowMiniAudio()), _session.HasMedia);
        mini.Icon = new FontIcon { Glyph = "\uE8A7" };
        MoreMenu.Items.Add(mini);
        MoreMenu.Items.Add(new MenuFlyoutSeparator());
        MoreMenu.Items.Add(MenuItem("OpenFiles", () => Shell?.OpenFiles()));
        MoreMenu.Items.Add(MenuItem("ManageQueue", () =>
            DispatcherQueue.TryEnqueue(() => Shell?.ShowQueueCommands(MoreButton))));
        MoreMenu.Items.Add(new MenuFlyoutSeparator());
        var step = _options.MusicSeekSeconds;
        foreach (var direction in new[] { -1, 1 })
        {
            var item = MenuItem(direction == -1 ? "Rewind" : "Forward", () => _ = _session.SeekByAsync(direction * step),
                _session.CanSeek, direction == -1 ? ShortcutAction.Rewind : ShortcutAction.Forward);
            item.Text = string.Format(_resources.GetString(direction == -1 ? "PlayerWindow_RewindFormat" : "PlayerWindow_ForwardFormat"), step);
            MoreMenu.Items.Add(item);
        }
        AddMusicTools();
        var timer = new MenuFlyoutSubItem { Text = _resources.GetString("OptTimer/Header") };
        var labels = _resources.GetString("OptionsTimerValues").Split('|');
        var index = 0;
        foreach (var minutes in new[] { 0, 15, 30, 60, -1 })
        {
            var choice = new ToggleMenuFlyoutItem { Text = labels[index++], IsChecked = _queue.SleepMinutes == minutes };
            choice.Click += (_, _) => _queue.SetSleepTimer(minutes);
            timer.Items.Add(choice);
        }
        MoreMenu.Items.Add(timer);
        MoreMenu.Items.Add(MenuItem("AudioInfo", () => _ = ShowAudioInfoAsync(), _model.Path is not null));
        MoreMenu.Items.Add(new MenuFlyoutSeparator());
        if (PlaybackModes.Visibility == Visibility.Collapsed)
        {
            var shuffle = new ToggleMenuFlyoutItem { Text = T("Shuffle"), IsChecked = _session.Shuffle };
            shuffle.KeyboardAcceleratorTextOverride = _keys[ShortcutAction.Shuffle]?.ToString() ?? string.Empty;
            shuffle.Click += (_, _) => _session.ToggleShuffle(); MoreMenu.Items.Add(shuffle);
            MoreMenu.Items.Add(MenuItem(RepeatKey(), _session.CycleRepeat, shortcut: ShortcutAction.RepeatMode));
        }
        if (SpeedButton.Visibility == Visibility.Collapsed)
        {
            var speed = new MenuFlyoutSubItem { Text = T("Speed"), IsEnabled = !_session.State.IsDoP }; AddSpeeds(speed.Items); MoreMenu.Items.Add(speed);
        }
        if (PlaybackModes.Visibility == Visibility.Collapsed || SpeedButton.Visibility == Visibility.Collapsed)
            MoreMenu.Items.Add(new MenuFlyoutSeparator());
        MoreMenu.Items.Add(MenuItem("OpenLocation", () => _ = OpenLocationAsync(), _model.Path is { } path && !Koukei.Mpv.NetworkMedia.IsKey(path)));
    }
    private async Task ShowAudioInfoAsync()
    {
        var path = _model.Path;
        if (path is null) return;
        var session = _session.State.SessionId;
        try
        {
            var metadata = Koukei.Mpv.NetworkMedia.IsKey(path) ? null :
                await App.Services.GetRequiredService<IAudioMetadataService>().GetMetadataAsync(path);
            if (!_loaded || _model.Path != path || _session.State.SessionId != session) return;
            var output = _output.Output;
            string Format(string? codec, int? rate, int? bits, int? channels) =>
                string.Join(" · ", new[] { codec, rate is null ? null : $"{rate} Hz", bits is null ? null : $"{bits} bit",
                    channels is null ? null : $"{channels} ch" }.Where(v => !string.IsNullOrWhiteSpace(v)));
            var codec = metadata is { BitsPerSample: 1, SampleRate: { } rate } ? DsdAudio.Name(rate) : metadata?.CodecName;
            var source = metadata != null
                ? Format(codec, metadata.SampleRate, metadata.BitsPerSample, metadata.ChannelCount)
                : Format(Koukei.Mpv.NetworkMedia.DisplayPath(path), output.Source?.SampleRate, null, output.Source?.Channels);
            var actual = output.ApiOutput is { } api ? Format(api.SampleFormat, api.SampleRate, null, api.Channels) : "—";
            var mode = _resources.GetString(output.EffectiveMode == AudioOutputMode.Exclusive
                ? "AudioOutput_ExclusiveMode" : "AudioOutput_SharedMode");
            var conversion = output.Status == AudioOutputStatus.Ready && output.Source is { } decoded && output.ApiOutput is { } device
                ? output.DsdRate.HasValue ? AudioOutputControl.FormatDsd(_resources, output)
                    : decoded.SampleRate == device.SampleRate ? T("SameRate")
                    : string.Format(T("Resampled"), decoded.SampleRate, device.SampleRate)
                : "—";
            var continuity = (_output as MpvAudioPlaybackService)?.Continuity(session);
            var gapless = metadata == null || !_options.Current.Gapless ? T("GaplessOff") : T("Gapless" + (continuity ?? MpvAudioPlaybackService.ContinuityStatus.Idle));
            var details = new TextBlock { TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true,
                Style = (Style)Microsoft.UI.Xaml.Application.Current.Resources["KoukeiBodyTextStyle"],
                Text = $"{source}\n\n{T("ActualOutput")} · WASAPI {mode}\n{output.Device?.Name}\n{actual}\n{conversion}\n\n{gapless}" };
            await new ContentDialog { XamlRoot = XamlRoot, RequestedTheme = ActualTheme, Title = T("AudioInfo"),
                CloseButtonText = T("InfoClose"), Content = new ScrollViewer { Content = details, MaxHeight = 320 } }.ShowAsync();
        }
        catch (Exception ex) { ShowActionError(ex); }
    }

    private void SpeedMenu_Opening(object sender, object args) { SpeedMenu.Items.Clear(); AddSpeeds(SpeedMenu.Items); }
    private void AddSpeeds(IList<MenuFlyoutItemBase> items)
    {
        var session = _session.State.SessionId;
        PlaybackSpeedMenu.Populate(items, _session.State.Speed, _session.CanControl && !_session.State.IsDoP, _keys,
            speed => _session.RunAsync(() => _queue.SetSpeedAsync(speed, session)),
            () => _session.RunAsync(async () =>
            {
                if (await PlaybackSpeedMenu.EditAsync(this, _session.State.Speed) is { } value)
                    await _queue.SetSpeedAsync(value, session);
            }));
    }
    private async void ChooseLyrics_Click(object sender, RoutedEventArgs args)
    {
        var generation = _model.Generation;
        try
        {
            var picker = new FileOpenPicker { ViewMode = PickerViewMode.List, SuggestedStartLocation = PickerLocationId.MusicLibrary };
            picker.FileTypeFilter.Add(".lrc");
            picker.FileTypeFilter.Add(".txt");
            InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(App.MainWindow));
            var file = await picker.PickSingleFileAsync();
            if (file is not null && _loaded && generation == _model.Generation) await _model.ChangeSourceAsync(new(file.Path), generation);
        }
        catch (Exception ex) { if (_loaded && generation == _model.Generation) ShowActionError(ex); }
    }
    private async void ReloadLyrics_Click(object sender, RoutedEventArgs args)
    {
        if (_model.ErrorKey == "PreferencesReadError") _session.ReloadLyrics(); else await _model.ReloadAsync();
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
        RefreshError();
    }

    internal void RefreshError()
    {
        var state = _session.State;
        var lyricError = _lines.Count > 0 && _model.ErrorKey is { } key ? T(key) : null;
        var error = _actionError ?? _session.Error ?? state.ErrorMessage ?? lyricError;
        if (string.IsNullOrWhiteSpace(error))
        {
            _outputRecovery = false;
            // Clear a previous dismissal too, so a later failure can offer recovery again.
            InfoBarFeedback.SetConditionOpen(PlaybackError, false);
            return;
        }
        // Only the corresponding output failure can replace a playback error with the flyout.
        var output = _output.Output;
        var playbackFailed = _actionError is null && state.Status == AudioPlaybackStatus.Failed &&
            output.SessionId == state.SessionId && state.ErrorMessage == error;
        var streamFailed = playbackFailed && state.Network != null && (error.StartsWith("libmpv:", StringComparison.Ordinal)
            || output.Failure?.Code == AudioOutputFailureCode.TimedOut);
        _outputRecovery = !streamFailed && playbackFailed && output.Failure is { } failure && failure.Detail == error;
        if (streamFailed) error = Shell?.StreamMessage(state.SessionId) ?? _resources.GetString("PlayerHome_NetworkRetry");
        if (playbackFailed && output.Status == AudioOutputStatus.Idle)
            error = _resources.GetString("PlayerHome_FilesUnavailable");
        PlaybackError.Title = _outputRecovery ? _resources.GetString("AudioOutput_Failure/Title")
            : T(_actionError is not null || error == lyricError ? "ActionFailed" : "PlaybackFailed");
        PlaybackError.Message = _outputRecovery ? string.Empty : error;
        RetryButton.Content = _outputRecovery ? _resources.GetString("AudioOutput_Title/Text") : T("Retry");
        RetryButton.Visibility = Visible(_actionError is null && error != lyricError);
        InfoBarFeedback.SetConditionOpen(PlaybackError, !(_outputRecovery && OutputFlyout.IsOpen));
        Scaffold.IsNoticeVisible = PlaybackError.IsOpen;
    }
    private void PlaybackError_Closed(InfoBar sender, InfoBarClosedEventArgs args)
    {
        _actionError = null;
        Scaffold.IsNoticeVisible = false;
    }
}

public sealed class AudioQueueRow(PlaybackQueueItem item, string currentLabel) : INotifyPropertyChanged
{
    private bool _isCurrent = item.IsCurrent;
    public event PropertyChangedEventHandler? PropertyChanged;
    public Guid QueueEntryId => item.QueueEntryId;
    public string Title { get; } = QueueRowActions.DisplayTitle(item);
    public bool IsVideo => item.Kind == MediaLibraryItemKind.Video;
    public string Detail => string.IsNullOrWhiteSpace(item.Artist)
        ? Koukei.Mpv.NetworkMedia.IsKey(item.FilePath) ? Koukei.Mpv.NetworkMedia.DisplayPath(item.FilePath)
            : Path.GetExtension(item.FilePath).TrimStart('.').ToUpperInvariant() : item.Artist;
    public string CurrentLabel => currentLabel;
    public string AccessibleName => IsCurrent ? $"{currentLabel}, {Title}, {Detail}" : $"{Title}, {Detail}";
    public Visibility CurrentVisibility => IsCurrent ? Visibility.Visible : Visibility.Collapsed;
    public bool IsCurrent
    {
        get => _isCurrent;
        set
        {
            if (_isCurrent == value) return;
            _isCurrent = value;
            PropertyChanged?.Invoke(this, new(nameof(IsCurrent)));
            PropertyChanged?.Invoke(this, new(nameof(CurrentVisibility)));
            PropertyChanged?.Invoke(this, new(nameof(AccessibleName)));
        }
    }

    internal bool Matches(PlaybackQueueItem entry) => QueueRowMetadata.From(item) == QueueRowMetadata.From(entry);

    // Only realized rows request a thumbnail. The placeholder stays visible on a decode failure.
    public BitmapImage? Thumbnail => Uri.TryCreate(item.ThumbnailPath, UriKind.Absolute, out var source) && source.IsFile
        ? new BitmapImage
        {
            DecodePixelType = DecodePixelType.Logical,
            DecodePixelWidth = (int)(double)Microsoft.UI.Xaml.Application.Current.Resources["KoukeiWorkspaceArtworkSize"],
            UriSource = source
        } : null;
}
