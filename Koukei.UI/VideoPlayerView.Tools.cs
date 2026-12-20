using System;
using System.Linq;
using System.Threading.Tasks;
using Koukei.UI.Controls;
using Koukei.UI.Services;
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

    private async Task JumpAsync(double seconds, bool relative = false, Guid? expected = null)
    {
        var session = expected ?? _playbackState.SessionId;
        if (!CanSeekCurrentMedia() || session != _player.SessionId) return;
        var target = relative ? _playbackState.Position + seconds : seconds;
        if (_loopA is { } a && _loopB is { } b && (target < a || target >= b))
            await ClearLoopForJumpAsync(session);
        if (session != _player.SessionId) return;
        if (_player is IVideoTools tools) await tools.UserSeekAsync(session, seconds, relative);
        else if (relative) await _player.SeekRelativeAsync(seconds);
        else await _playbackCoordinator.SeekAbsoluteAsync(seconds, session);
    }

    private async Task ClearLoopForJumpAsync(Guid session)
    {
        if (_player is not IVideoAdjustments video) return;
        await video.LoopAsync(session, null, null);
        if (!_isClosed && _player.SessionId == session) UpdateLoopRange(null, null);
    }

    private async void UndoJump_Click(object sender, RoutedEventArgs args) => await UndoJumpAsync();

    private async Task UndoJumpAsync()
    {
        var session = _player.SessionId;
        if (_player is IVideoTools tools && tools.CanUndoSeek(session))
            await ExecutePlaybackCommandAsync(async () =>
            {
                if (_loopB.HasValue) await ClearLoopForJumpAsync(session);
                await tools.UndoSeekAsync(session);
            });
    }

    private void PrepareVideoTools()
    {
        SaveHdrItem.Visibility = _player is MpvVideoPlaybackService { ColorStatus.CanExportHdr: true }
            ? Visibility.Visible : Visibility.Collapsed;
        var session = _player.SessionId;
        var state = _playbackState;
        JumpTimeItem.IsEnabled = CanSeekCurrentMedia();
        PrepareBookmarks(session);
        ResetFileTracksItem.Visibility = !_isMiniMode && _playbackCoordinator.LocalVideo(session) != null ? Visibility.Visible : Visibility.Collapsed;
        _ = PreparePictureStreamsAsync(session);
        UndoJumpItem.IsEnabled = JumpTimeItem.IsEnabled && _player is IVideoTools tools && tools.CanUndoSeek(session);
        FrameBackItem.IsEnabled = FrameForwardItem.IsEnabled = state.IsPaused && CanSeekCurrentMedia();
        LoopRangeItem.IsEnabled = CanSeekCurrentMedia();
        LoopStartItem.IsEnabled = LoopRangeItem.IsEnabled && state.Position < state.Duration;
        LoopEndItem.IsEnabled = LoopRangeItem.IsEnabled && _loopA is not null && state.Position > _loopA;
        LoopCancelItem.IsEnabled = _loopA is not null;
        LoopStartItem.Text = _resourceLoader.GetString("VideoStartLoop/Text") + (_loopA is { } a ? " · " + PreciseTime(a) : "");
        LoopEndItem.Text = _resourceLoader.GetString("VideoEndLoop/Text") + (_loopB is { } b ? " · " + PreciseTime(b) : "");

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
                JumpAsync(chapter.StartTime, expected: session));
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
                var display = (_player as ISubtitlePresentation)?.CurrentDisplay ?? Host._options.Current.DisplayOptions();
                await video.ConfigureAsync(display with { Aspect = index });
                if (session == _player.SessionId) _aspectOverride = index;
            });
            AspectMenu.Items.Add(row);
        }
    }

    private static string PreciseTime(double seconds)
    {
        var milliseconds = (long)Math.Round(seconds * 1000, MidpointRounding.AwayFromZero);
        return $"{FormatTime(milliseconds / 1000)}.{milliseconds % 1000:000}";
    }

    private async void JumpTime_Click(object sender, RoutedEventArgs args) =>
        await ShowJumpDialogAsync(ReferenceEquals(sender, LoopRangeItem));

    private async Task ShowJumpDialogAsync(bool range)
    {
        if (!CanSeekCurrentMedia()) return;
        var session = _playbackState.SessionId;
        var duration = _playbackState.Duration;
        var mini = _isMiniMode;
        var start = new TextBox { Text = PreciseTime(range ? _loopA ?? _playbackState.Position : _playbackState.Position) };
        var end = new TextBox();
        var dialog = CreateTimeDialog(start, end, range, duration);
        if (await dialog.ShowAsync() == ContentDialogResult.Primary && session == _player.SessionId)
        {
            if (range && PlaybackTime.TryParseRange(start.Text, end.Text, duration, out var a, out var b))
                await SetLoopAsync(a, b);
            else if (!range && PlaybackTime.TryParse(start.Text, duration, out var seconds))
                await ExecutePlaybackCommandAsync(() => JumpAsync(seconds, expected: session));
        }
        if (!_isClosed && !_isClosing && mini == _isMiniMode && _isWindowActive && session == _player.SessionId)
        {
            if (mini) MiniChrome.Focus(FocusState.Keyboard);
            else PlayerMoreButton.Focus(FocusState.Programmatic);
        }
    }

    private ContentDialog CreateTimeDialog(TextBox start, TextBox end, bool range, double duration)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot, RequestedTheme = ElementTheme.Dark,
            Title = range ? LoopRangeItem.Text : JumpTimeItem.Text,
            PrimaryButtonText = _resourceLoader.GetString(range ? "VideoLoopApply" : "VideoGo"),
            CloseButtonText = _resourceLoader.GetString("PlayerSettings_Cancel"),
            DefaultButton = ContentDialogButton.Primary
        };
        var format = _resourceLoader.GetString("VideoTimeFormat");
        var panel = new StackPanel { Spacing = 12 };
        panel.Children.Add(new TextBlock { Text = format, TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(start);
        if (range)
        {
            start.Header = _resourceLoader.GetString("VideoLoopStart");
            end.Header = _resourceLoader.GetString("VideoLoopEnd");
            end.Text = _loopB is { } b ? PreciseTime(b) :
                _loopA < _playbackState.Position ? PreciseTime(_playbackState.Position) : "";
            panel.Children.Add(end);
            panel.Children.Add(new TextBlock
            {
                Text = string.Format(_resourceLoader.GetString("VideoLoopHint"), PreciseTime(duration)),
                TextWrapping = TextWrapping.Wrap,
                Style = (Style)Microsoft.UI.Xaml.Application.Current.Resources["KoukeiReadingTextStyle"]
            });
        }
        else AutomationProperties.SetName(start, JumpTimeItem.Text);
        dialog.Content = panel;
        void Validate() => dialog.IsPrimaryButtonEnabled = range
            ? PlaybackTime.TryParseRange(start.Text, end.Text, duration, out _, out _)
            : PlaybackTime.TryParse(start.Text, duration, out _);
        start.TextChanged += (_, _) => Validate();
        if (range) end.TextChanged += (_, _) => Validate();
        Validate();
        dialog.Opened += (_, _) => { start.Focus(FocusState.Programmatic); start.SelectAll(); };
        return dialog;
    }

    private async void Frame_Click(object sender, RoutedEventArgs args) =>
        await StepFrameAsync(ReferenceEquals(sender, FrameForwardItem));

    private async Task StepFrameAsync(bool forward)
    {
        if (_player is IVideoAdjustments video && _playbackState.IsPaused)
            await ExecutePlaybackCommandAsync(() => video.StepAsync(_player.SessionId, forward));
    }

    private async void Loop_Click(object sender, RoutedEventArgs args)
    {
        if (ReferenceEquals(sender, LoopStartItem)) await MarkLoopPointAsync(start: true);
        else if (ReferenceEquals(sender, LoopEndItem)) await MarkLoopPointAsync(start: false);
        else await SetLoopAsync(null, null);
    }

    private Task MarkLoopPointAsync(bool start)
    {
        var position = _playbackState.Position;
        if (!CanSeekCurrentMedia() || _isSeeking || _miniSeeking) return Task.CompletedTask;
        if (start) return SetLoopAsync(position, null);
        return position > _loopA ? SetLoopAsync(_loopA, position) : Task.CompletedTask;
    }

    private Task SetLoopAsync(double? a, double? b) => ExecutePlaybackCommandAsync(async () =>
    {
        var session = _playbackState.SessionId;
        if (_player is not IVideoAdjustments video || session != _player.SessionId || session == Guid.Empty) return;
        if (a.HasValue && (!CanSeekCurrentMedia() || a < 0 || a >= _playbackState.Duration)) return;
        if (b.HasValue && (a is null || b <= a || b > _playbackState.Duration)) return;
        await video.LoopAsync(session, b.HasValue ? a : null, b);
        if (_isClosed || _isClosing || _player.SessionId != session || _playbackState.SessionId != session) return;
        UpdateLoopRange(a, b);
        // Marking B can leave the playhead at or past the end. Enter the range
        // explicitly, also when paused or repeating a subtitle cue.
        if (b.HasValue && a is { } start) await JumpAsync(start, expected: session);
    });

    private void UpdateLoopRange(double? a, double? b)
    {
        _loopA = a;
        _loopB = b;
        var hint = _shortcuts[b.HasValue ? ShortcutAction.LoopCancel : ShortcutAction.LoopEnd];
        var suffix = hint.HasValue ? "" : "Unbound";
        var status = a is not { } start ? "" : b is { } end
            ? string.Format(_resourceLoader.GetString("VideoLoopActive" + suffix), PreciseTime(start), PreciseTime(end), hint)
            : string.Format(_resourceLoader.GetString("VideoLoopPending" + suffix), PreciseTime(start), hint);
        PlaybackSeekBar.SetLoopRange(a, b, status);
        MiniSeekBar.SetLoopRange(a, b, status);
        MiniLoopCancelItem.Visibility = a.HasValue ? Visibility.Visible : Visibility.Collapsed;
        if (_transcriptSession != Guid.Empty) UpdateLineLoopButton();
    }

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
