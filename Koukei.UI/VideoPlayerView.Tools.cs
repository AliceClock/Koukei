using System;
using System.Linq;
using System.Threading.Tasks;
using Koukei.UI.Controls;
using Koukei.Video;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;

namespace Koukei.UI;

public sealed partial class VideoPlayerView
{
    private double? _loopA, _loopB;
    private int? _aspectOverride;
    private PictureControls _pictureControls = new();
    private PlayerSeekBarChapter[] _chapterList = [];

    private void PrepareVideoTools()
    {
        var session = _player.SessionId;
        var state = _playbackState;
        JumpTimeItem.IsEnabled = CanSeekCurrentMedia();
        FrameBackItem.IsEnabled = FrameForwardItem.IsEnabled = state.IsPaused && CanSeekCurrentMedia();
        LoopStartItem.IsEnabled = CanSeekCurrentMedia();
        LoopEndItem.IsEnabled = _loopA is not null && state.Position > _loopA;
        LoopCancelItem.IsEnabled = _loopA is not null;
        LoopStartItem.Text = _resourceLoader.GetString("VideoStartLoop/Text") + (_loopA is { } a ? " · " + FormatTime(a) : "");
        LoopEndItem.Text = _resourceLoader.GetString("VideoEndLoop/Text") + (_loopB is { } b ? " · " + FormatTime(b) : "");

        ChapterMenu.Items.Clear();
        ChapterMenu.Visibility = _chapterList.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        var active = _chapterList.LastOrDefault(c => c.StartTime <= state.Position);
        foreach (var chapter in _chapterList)
        {
            var row = new ToggleMenuFlyoutItem
            {
                Text = FormatTime(chapter.StartTime) + "   " + chapter.Title,
                IsChecked = ReferenceEquals(active, chapter), IsEnabled = JumpTimeItem.IsEnabled
            };
            row.Click += async (_, _) => await ExecutePlaybackCommandAsync(() =>
                _playbackCoordinator.SeekAbsoluteAsync(chapter.StartTime, session));
            ChapterMenu.Items.Add(row);
        }

        AspectMenu.Items.Clear();
        var labels = _resourceLoader.GetString("OptionsAspectValues").Split('|');
        for (var i = 0; i < labels.Length; i++)
        {
            var index = i;
            var row = new ToggleMenuFlyoutItem { Text = labels[index],
                IsChecked = index == (_aspectOverride ?? Host._options.Current.Aspect) };
            row.Click += async (_, _) => await ExecutePlaybackCommandAsync(async () =>
            {
                if (_player is not IVideoAdjustments video || session != _player.SessionId) return;
                await video.ConfigureAsync(Host._options.Current.DisplayOptions() with { Aspect = index });
                if (session == _player.SessionId) _aspectOverride = index;
            });
            AspectMenu.Items.Add(row);
        }
    }

    private async void JumpTime_Click(object sender, RoutedEventArgs args)
    {
        var session = _player.SessionId;
        var input = new TextBox { Text = FormatTime(_playbackState.Position), Header = _resourceLoader.GetString("VideoTimeFormat") };
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot, RequestedTheme = ElementTheme.Dark, Title = JumpTimeItem.Text, Content = input,
            PrimaryButtonText = _resourceLoader.GetString("VideoGo"),
            CloseButtonText = _resourceLoader.GetString("PlayerSettings_Cancel"),
            DefaultButton = ContentDialogButton.Primary
        };
        input.TextChanged += (_, _) => dialog.IsPrimaryButtonEnabled =
            PlaybackTime.TryParse(input.Text, _playbackState.Duration, out _);
        dialog.Opened += (_, _) => { input.Focus(FocusState.Programmatic); input.SelectAll(); };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary &&
            PlaybackTime.TryParse(input.Text, _playbackState.Duration, out var seconds))
            await ExecutePlaybackCommandAsync(() => _playbackCoordinator.SeekAbsoluteAsync(seconds, session));
        if (!_isClosed) PlayerMoreButton.Focus(FocusState.Programmatic);
    }

    private async void Frame_Click(object sender, RoutedEventArgs args)
    {
        if (_player is IVideoAdjustments video && _playbackState.IsPaused)
            await ExecutePlaybackCommandAsync(() => video.StepAsync(_player.SessionId, ReferenceEquals(sender, FrameForwardItem)));
    }

    private async void Loop_Click(object sender, RoutedEventArgs args)
    {
        if (ReferenceEquals(sender, LoopStartItem)) await SetLoopAsync(_playbackState.Position, null);
        else if (ReferenceEquals(sender, LoopEndItem)) await SetLoopAsync(_loopA, _playbackState.Position);
        else await SetLoopAsync(null, null);
    }

    private Task SetLoopAsync(double? a, double? b) => ExecutePlaybackCommandAsync(async () =>
    {
        if (_player is not IVideoAdjustments video) return;
        var session = _player.SessionId;
        if (b.HasValue && (a is null || b <= a)) return;
        await video.LoopAsync(session, b.HasValue ? a : null, b);
        if (_player.SessionId == session) { _loopA = a; _loopB = b; }
    });

    private void Picture_Click(object sender, RoutedEventArgs args)
    {
        if (_player is not IVideoAdjustments video) return;
        var session = _player.SessionId;
        var panel = new StackPanel { Spacing = 8, Width = Math.Min(268, Math.Max(120, ActualWidth - 72)), RequestedTheme = ElementTheme.Dark };
        var names = _resourceLoader.GetString("VideoPictureLabels").Split('|');
        var values = new[] { _pictureControls.Brightness, _pictureControls.Contrast, _pictureControls.Saturation, _pictureControls.Hue };
        var sliders = new Slider[4];
        var applying = false;
        void Update()
        {
            var controls = new PictureControls((int)sliders[0].Value, (int)sliders[1].Value, (int)sliders[2].Value, (int)sliders[3].Value);
            _ = ExecutePlaybackCommandAsync(async () =>
            {
                await video.SetPictureAsync(session, controls);
                if (session == _player.SessionId) _pictureControls = controls;
            });
        }
        for (var i = 0; i < sliders.Length; i++)
        {
            var slider = sliders[i] = new Slider { Minimum = -100, Maximum = 100, StepFrequency = 1, Header = names[i], Value = values[i] };
            AutomationProperties.SetName(slider, names[i]);
            slider.ValueChanged += (_, _) => { if (!applying) Update(); };
            panel.Children.Add(slider);
        }
        var reset = new Button { Content = _resourceLoader.GetString("OptionsReset/Content"),
            Style = (Style)Microsoft.UI.Xaml.Application.Current.Resources["KoukeiSecondaryButtonStyle"] };
        reset.Click += (_, _) =>
        {
            applying = true;
            foreach (var s in sliders) s.Value = 0;
            applying = false;
            Update();
        };
        panel.Children.Add(reset);
        var flyout = new Flyout
        {
            FlyoutPresenterStyle = (Style)RootPanel.Resources["PlayerFlyoutStyle"],
            Content = new ScrollViewer { Content = panel, MaxHeight = Math.Max(90, ActualHeight - 104) }
        };
        flyout.Opened += PlayerFlyout_Opened;
        flyout.Closed += PlayerFlyout_Closed;
        DispatcherQueue.TryEnqueue(() => { if (!_isClosed) flyout.ShowAt(PlayerMoreButton); });
    }
}
