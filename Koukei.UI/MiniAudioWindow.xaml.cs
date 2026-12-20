using System;
using System.IO;
using System.Linq;
using Microsoft.UI.Xaml.Controls;
using System.Threading.Tasks;
using Koukei.Application.Models;
using Koukei.Audio;
using Koukei.UI.Controls;
using Koukei.UI.Helpers;
using Koukei.UI.Pages;
using Koukei.UI.Services;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.Windows.ApplicationModel.Resources;
using Windows.Foundation;
using Windows.Graphics;

namespace Koukei.UI;

public sealed partial class MiniAudioWindow : Window
{
    private readonly MainWindow _shell;
    private readonly PlaybackCoordinator _player;
    private readonly AudioPlayerSession _audio;
    private readonly PlayerOptionStore _options;
    private readonly ShortcutStore _keys;
    private readonly ResourceLoader _resources = new();
    private readonly OverlappedPresenter _presenter;
    private NowPlayingDetails? _details;
    private Guid? _seeking;
    private bool _settingVolume;
    private bool _closed;
    private double _scale;
    private AudioPlaybackStatus? _status;
    private bool? _muted;

    internal MiniAudioWindow(MainWindow shell, PlaybackCoordinator player, AudioPlayerSession audio,
        PlayerOptionStore options, ShortcutStore keys)
    {
        _shell = shell;
        _player = player;
        _audio = audio;
        _options = options;
        _keys = keys;
        InitializeComponent();
        Root.RequestedTheme = ThemeHelper.RootTheme;
        if (!Microsoft.UI.Composition.SystemBackdrops.MicaController.IsSupported())
            CanvasFallback.Visibility = Visibility.Visible;

        _presenter = (OverlappedPresenter)AppWindow.Presenter;
        _presenter.IsMaximizable = false;
        _presenter.IsResizable = false;
        _presenter.SetBorderAndTitleBar(true, false);
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "Koukei.ico"));
        WindowOwnership.MoveAndResizeOnMainWindowDisplay(this, new SizeInt32(PreferredWidth, 168));
        _shell.RestoreMiniPlacement(this, _presenter);
        Pin.IsChecked = _presenter.IsAlwaysOnTop;
        Pin_Click(Pin, null!);
        ToolTipService.SetToolTip(QuickMenu, T("More"));
        AutomationProperties.SetName(QuickMenu, T("More"));
        Root.Loaded += Root_Loaded;
        Closed += Window_Closed;
        _audio.StateChanged += Refresh;
        _audio.MediaChanged += Refresh;
        _audio.PositionChanged += PositionChanged;
        _keys.Changed += UpdateLabels;
        _options.Changed += OptionsChanged;
        ThemeHelper.ThemeChanged += ThemeChanged;
        OptionsChanged(null, EventArgs.Empty);
        UpdateLabels(null, EventArgs.Empty);
        Refresh(null, EventArgs.Empty);
    }

    private static int PreferredWidth => (int)(double)Microsoft.UI.Xaml.Application.Current.Resources["KoukeiMiniAudioWidth"];

    private void Root_Loaded(object sender, RoutedEventArgs args)
    {
        Root.XamlRoot.Changed += XamlRoot_Changed;
        FitContent();
        MainWindow.FocusPlaybackSurface(Root);
    }

    private void XamlRoot_Changed(XamlRoot sender, XamlRootChangedEventArgs args)
    {
        if (_scale != sender.RasterizationScale) FitContent();
    }

    private void Body_SizeChanged(object sender, SizeChangedEventArgs args) => FitContent();

    private void FitContent()
    {
        if (_closed || Root.XamlRoot is not { } root || Body.ActualHeight <= 0) return;
        _scale = root.RasterizationScale;
        var width = (int)Math.Round(PreferredWidth * _scale);
        var height = (int)Math.Ceiling(Body.ActualHeight * _scale);
        // ResizeClient reserves a system caption even with a hidden title bar.
        // Use the measured frame so the bottom inset matches the XAML padding at any DPI.
        var client = AppWindow.ClientSize;
        var outer = AppWindow.Size;
        if (client.Width != width || client.Height != height)
            AppWindow.Resize(new SizeInt32(width + outer.Width - client.Width, height + outer.Height - client.Height));

        // Only the track identity is a drag region. The controls keep native pointer input.
        var origin = Identity.TransformToVisual(Root).TransformPoint(new Point());
        InputNonClientPointerSource.GetForWindowId(AppWindow.Id).SetRegionRects(NonClientRegionKind.Caption,
            [new RectInt32((int)(origin.X * _scale), (int)(origin.Y * _scale),
                (int)(Identity.ActualWidth * _scale), (int)(Identity.ActualHeight * _scale))]);
    }

    private void Window_Closed(object sender, WindowEventArgs args)
    {
        _shell.SaveMiniPlacement(this, _presenter.IsAlwaysOnTop);
        _closed = true;
        if (Root.XamlRoot is { } root) root.Changed -= XamlRoot_Changed;
        _audio.StateChanged -= Refresh;
        _audio.MediaChanged -= Refresh;
        _audio.PositionChanged -= PositionChanged;
        _keys.Changed -= UpdateLabels;
        _options.Changed -= OptionsChanged;
        ThemeHelper.ThemeChanged -= ThemeChanged;
        _details = null;
    }

    private void ThemeChanged(object? sender, AppThemeChangedEventArgs args) => Root.RequestedTheme = args.RequestedTheme;

    private void OptionsChanged(object? sender, EventArgs args)
    {
        Lyrics.IsChecked = _options.Current.DesktopLyrics.Enabled;
        Timeline.SmallChange = _options.MusicSeekSeconds;
    }

    private string T(string name) => _resources.GetString("AudioPage_" + name);

    private void Label(FrameworkElement element, string name, ShortcutAction? key = null)
    {
        var text = T(name);
        AutomationProperties.SetName(element, text);
        ShortcutKeyboard.SetHint(element, text, key.HasValue ? _keys[key.Value] : null, _resources);
    }

    private void UpdateLabels(object? sender, EventArgs args)
    {
        Label(Pin, "MiniPin");
        Label(Expand, "MiniExpand");
        Label(Dismiss, "MiniClose");
        Label(Lyrics, "DesktopLyrics");
        Label(Previous, "Previous", ShortcutAction.PreviousTrack);
        Label(Next, "Next", ShortcutAction.NextTrack);
        Label(Volume, "Volume");
        ShortcutKeyboard.SetVolumeHelp(_keys, _resources, Volume);
        AutomationProperties.SetName(VolumeSlider, T("Volume"));
        AutomationProperties.SetName(Timeline, T("Seek"));
        _status = null;
        _muted = null;
        UpdateTransport();
    }

    private void Refresh(object? sender, EventArgs args)
    {
        if (_closed) return;
        var snapshot = _player.Snapshot;
        if (NowPlayingDetails.From(snapshot, _audio) is not { Kind: MediaLibraryItemKind.Audio } info)
        {
            Close();
            return;
        }
        if (_seeking.HasValue && _seeking != snapshot.SessionId) CancelSeek();
        if (_details != info)
        {
            var updateCover = _details?.Entry != info.Entry || _details?.ThumbnailPath != info.ThumbnailPath ||
                !ReferenceEquals(_details?.AlbumArt, info.AlbumArt);
            _details = info;
            Title = info.Title + " · Koukei";
            Track.Text = info.Title;
            if (updateCover) _ = LoadCoverAsync(info);
            _status = null;
        }
        Previous.IsEnabled = snapshot.CanPlayPrevious;
        Next.IsEnabled = snapshot.CanPlayNext;
        UpdateTransport();
        var sameTrack = snapshot.SessionId == _audio.State.SessionId;
        Timeline.IsEnabled = sameTrack && _audio.CanSeek;
        Play.IsEnabled = sameTrack && (_audio.CanControl || _audio.State.Status == AudioPlaybackStatus.Failed);
        Volume.IsEnabled = VolumeSlider.IsEnabled = sameTrack && _audio.CanControl && !_audio.State.IsDoP;
        Timeline.Maximum = Math.Max(1, _audio.State.Duration);
        _settingVolume = true;
        VolumeSlider.Value = _audio.Volume;
        _settingVolume = false;
        var duration = AudioPlayerPage.FormatTime(_audio.State.Duration);
        if (Total.Text != duration) Total.Text = duration;
        PositionChanged(null, EventArgs.Empty);
    }

    private void UpdateTransport()
    {
        var state = _audio.State;
        if (_status != state.Status)
        {
            _status = state.Status;
            var playing = _status == AudioPlaybackStatus.Playing;
            var action = _status switch
            {
                AudioPlaybackStatus.Playing => "Pause",
                AudioPlaybackStatus.Stopped => "Replay",
                AudioPlaybackStatus.Failed => "Retry",
                _ => "Play"
            };
            PlayGlyph.Glyph = playing ? "\uF8AE" : action is "Replay" or "Retry" ? "\uE72C" : "\uF5B0";
            Label(Play, action, ShortcutAction.PlayPause);
            Artist.Text = _status switch
            {
                AudioPlaybackStatus.Failed => T("PlaybackFailed"),
                AudioPlaybackStatus.Loading => T("Loading"),
                _ => _details?.Artist ?? _details?.Album ?? T(playing ? "Playing" : _status == AudioPlaybackStatus.Stopped ? "Ended" : "Paused")
            };
        }
        var muted = state.IsMuted || _audio.Volume <= 0;
        if (_muted == muted) return;
        _muted = muted;
        VolumeGlyph.Glyph = MuteGlyph.Glyph = muted ? "\uE74F" : "\uE767";
        Label(Mute, muted ? "Unmute" : "Mute", ShortcutAction.Mute);
    }

    private async Task LoadCoverAsync(NowPlayingDetails info)
    {
        Cover.Source = null;
        try
        {
            var image = new BitmapImage { DecodePixelType = DecodePixelType.Logical, DecodePixelWidth = (int)(double)Microsoft.UI.Xaml.Application.Current.Resources["KoukeiMiniPlayerArtworkSize"] };
            if (info.ThumbnailPath is { } path && File.Exists(path))
                image.UriSource = new Uri(Path.GetFullPath(path));
            else if (info.AlbumArt is { Length: > 0 } bytes)
            {
                using var stream = new MemoryStream(bytes, writable: false).AsRandomAccessStream();
                await image.SetSourceAsync(stream);
            }
            else return;
            if (!_closed && _details?.Entry == info.Entry && ReferenceEquals(_details?.AlbumArt, info.AlbumArt))
                Cover.Source = image;
        }
        catch (Exception ex) { App.WriteStartupDiagnostic("Mini player artwork unavailable.", ex); }
    }

    private void PositionChanged(object? sender, EventArgs args)
    {
        if (_seeking.HasValue) return;
        Timeline.Value = _audio.Position;
        SetElapsed(_audio.Position);
    }

    private void SetElapsed(double seconds)
    {
        var text = AudioPlayerPage.FormatTime(seconds);
        if (Elapsed.Text != text) Elapsed.Text = text;
    }

    private void Total_SizeChanged(object sender, SizeChangedEventArgs args) => Elapsed.MinWidth = args.NewSize.Width;
    private void Seek_Started(object? sender, EventArgs args) => _seeking = _audio.State.SessionId;
    private void Seek_ValueChanged(object? sender, PlayerSeekBarValueChangedEventArgs args)
    {
        if (_seeking.HasValue) SetElapsed(args.NewValue);
    }

    private void Seek_Canceled(object? sender, EventArgs args) => CancelSeek();
    private void CancelSeek()
    {
        _seeking = null;
        PositionChanged(null, EventArgs.Empty);
    }

    private async void Seek_Completed(object? sender, PlayerSeekBarSeekCompletedEventArgs args)
    {
        var session = _seeking;
        _seeking = null;
        if (session == _player.Snapshot.SessionId && session == _audio.State.SessionId)
            await _audio.SeekAsync(args.Value);
    }

    private void Root_PreviewKeyDown(object sender, KeyRoutedEventArgs args)
    {
        if (!_seeking.HasValue) _shell.MiniAudioKeyDown(Root, args);
    }

    internal MenuFlyout BuildQuickMenu()
    {
        var menu = new MenuFlyout();
        var queue = new MenuFlyoutSubItem { Text = T("Queue") };
        var items = _player.PlaybackQueue;
        var current = items.TakeWhile(i => !i.IsCurrent).Count();
        foreach (var item in items.Skip(Math.Clamp(current - 5, 0, Math.Max(0, items.Count - 12))).Take(12))
        {
            var row = new MenuFlyoutItem { Text = item.Title, IsEnabled = !item.IsOffline };
            if (item.IsCurrent) row.Icon = new SymbolIcon(Symbol.Accept);
            row.Click += async (_, _) => await _audio.RunAsync(() => _shell.PlayQueueEntryAsync(item.QueueEntryId, true));
            queue.Items.Add(row);
        }
        menu.Items.Add(queue);
        var shuffle = new ToggleMenuFlyoutItem { Text = T("Shuffle"), IsChecked = _audio.Shuffle };
        shuffle.Click += (_, _) => _audio.ToggleShuffle();
        menu.Items.Add(shuffle);
        var repeat = new MenuFlyoutSubItem { Text = T("Repeat" + _audio.Repeat) };
        foreach (var mode in Enum.GetValues<AudioRepeatMode>())
        {
            var entry = new ToggleMenuFlyoutItem { Text = T("Repeat" + mode), IsChecked = mode == _audio.Repeat };
            entry.Click += (_, _) => _player.RepeatMode = mode;
            repeat.Items.Add(entry);
        }
        menu.Items.Add(repeat);
        var speed = new MenuFlyoutSubItem { Text = T("Speed"), IsEnabled = !_audio.State.IsDoP };
        foreach (var rate in new[] { 0.5, 0.75, 1, 1.25, 1.5, 1.75, 2 })
        {
            var entry = new ToggleMenuFlyoutItem { Text = $"{rate:0.##}×", IsChecked = _audio.State.Speed == rate };
            entry.Click += async (_, _) => await _audio.SetSpeedAsync(rate);
            speed.Items.Add(entry);
        }
        menu.Items.Add(speed);
        return menu;
    }

    private void QuickMenu_Click(object sender, RoutedEventArgs args) => BuildQuickMenu().ShowAt(QuickMenu);

    private void Pin_Click(object sender, RoutedEventArgs args)
    {
        _presenter.IsAlwaysOnTop = Pin.IsChecked == true;
        PinIcon.Glyph = _presenter.IsAlwaysOnTop ? "\uE77A" : "\uE718";
    }

    private async void Lyrics_Click(object sender, RoutedEventArgs args)
    {
        var enabled = Lyrics.IsChecked == true;
        try { await _options.UpdateAsync(o => o with { DesktopLyrics = o.DesktopLyrics with { Enabled = enabled } }); }
        catch (Exception error) { OptionsChanged(null, EventArgs.Empty); _shell.ReportError(error); }
    }

    private void Dismiss_Click(object sender, RoutedEventArgs args) => Close();
    private void Expand_Click(object sender, RoutedEventArgs args) => _shell.ExpandMiniAudio();
    private async void Play_Click(object sender, RoutedEventArgs args) => await _audio.TogglePlaybackAsync();
    private async void Previous_Click(object sender, RoutedEventArgs args) => await _audio.PreviousAsync(PlayerActivationIntent.BackgroundContinuation);
    private async void Next_Click(object sender, RoutedEventArgs args) => await _audio.NextAsync(PlayerActivationIntent.BackgroundContinuation);
    private async void Mute_Click(object sender, RoutedEventArgs args) => await _audio.ToggleMuteAsync();
    private async void Volume_Changed(object sender, RangeBaseValueChangedEventArgs args)
    {
        if (!_settingVolume && !_closed) await _audio.SetVolumeAsync(args.NewValue);
    }
}
