using System;
using System.Threading.Tasks;
using System.Linq;
using Koukei.UI.Controls;
using Koukei.UI.Helpers;
using Koukei.UI.Services;
using Koukei.Video;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;
using Command = Koukei.UI.Services.ShortcutAction;

namespace Koukei.UI;

public sealed partial class VideoPlayerView
{
    private readonly ShortcutStore _shortcuts = App.Services.GetRequiredService<ShortcutProfiles>().Video;
    private readonly ShortcutDispatcher _shortcutDispatcher;

    private void PlayerWindow_KeyDown(object sender, KeyRoutedEventArgs args)
    {
        if (args.Handled || args.Key == VirtualKey.Tab || !CanRouteKeyboard()) return;
        var key = ShortcutKeyboard.Read((int)args.Key);
        if (!HasShortcutFocus(key)) return;
        args.Handled = DispatchShortcut(key, args.KeyStatus.WasKeyDown);
    }

    // Pointer and keyboard focus both enable shortcuts. Only keyboard focus
    // pins the controls, so the auto-hide policy must remain independent.
    private bool HasShortcutFocus(ShortcutGesture key) =>
        FocusManager.GetFocusedElement(XamlRoot) is DependencyObject focused &&
        IsWithin(focused, this) && !ControlOwnsKey(focused, key);

    // Native focus is on the child HWND. Unlike the XAML path it needs an explicit Tab handoff.
    private bool HandleVideoKeyDown(int virtualKey, bool repeat)
    {
        if (!CanRouteKeyboard()) return false;
        var key = ShortcutKeyboard.Read(virtualKey);
        if (key == new ShortcutGesture('U', ShortcutModifiers.Ctrl))
        {
            if (!repeat) Host.OpenNetwork();
            return true;
        }
        if (key == new ShortcutGesture('O', ShortcutModifiers.Ctrl))
        {
            if (!repeat) Host.OpenFiles();
            return true;
        }
        if (key.Key == (int)VirtualKey.Tab)
        {
            FocusPlayerControlFromNative(key.Modifiers.HasFlag(ShortcutModifiers.Shift));
            return true;
        }
        return DispatchShortcut(key, repeat);
    }

    private bool CanRouteKeyboard() => _isAttached && !_isClosed && !_isClosing && _isWindowActive &&
        !HasOpenPlayerFlyout && _miniOpenFlyouts.Count == 0 && !_shortcutDialogOpen && XamlRoot != null;

    private static bool ControlOwnsKey(DependencyObject focused, ShortcutGesture key)
    {
        for (var element = focused; element != null; element = VisualTreeHelper.GetParent(element))
        {
            if (element is TextBox or PasswordBox or RichEditBox or AutoSuggestBox or ContentDialog or
                MenuFlyoutPresenter or ListViewBase or ComboBox or RangeBase) return true;
            if (element is ButtonBase && key.Key is 0x20 or 0x0D) return true;
            if (element is PlayerSeekBar && key.Key is 0x25 or 0x27 or 0x23 or 0x24) return true;
            if (element is VideoPlayerView) break;
        }
        return false;
    }

    private bool _shortcutDialogOpen;

    private bool DispatchShortcut(ShortcutGesture key, bool repeat)
    {
        if (key == new ShortcutGesture((int)VirtualKey.Escape))
        {
            if (_subtitleDrag != null || _positionMode)
            {
                CancelVideoClick();
                return true;
            }
            if (_isMiniMode && _miniPointer != null)
            {
                _miniSuppressTap = true;
                CompleteMiniGesture(canceled: true);
                return true;
            }
            if (_isMiniMode || !_isFullScreen) return false;
            if (!repeat) _ = SetFullScreenAsync(false);
            return true;
        }

        if (_miniPointer != null || _miniSeeking || _isSeeking || _isVideoVolumeAdjusting || _miniVolumeAdjusting)
            return false;
        var action = _shortcutDispatcher.Resolve(key, _isMiniMode ? ShortcutScope.Mini : ShortcutScope.Main, repeat);
        if (!action.HasValue) return false;
        if (_isMiniMode) RevealMiniControls();
        else NotifyPlayerInteraction();
        _ = ExecuteShortcutAsync(action.Value);
        return true;
    }

    private async Task ExecuteShortcutAsync(Command action)
    {
        try
        {
            switch (action)
            {
                case Command.PlayPause: await TogglePauseAsync(); break;
                case Command.Mute: await ToggleMuteAsync(); break;
                case Command.SpeedUp:
                case Command.SpeedDown:
                case Command.SpeedReset:
                    var speed = PlaybackSpeed.Adjust(_playbackState.Speed, action);
                    await ExecutePlaybackCommandAsync(() => _player.SetSpeedAsync(speed));
                    break;
                case Command.VolumeUp:
                case Command.VolumeDown:
                    var volume = _pendingVideoVolume ?? _playbackState.Volume;
                    await QueueVideoVolumeAsync(volume + (action == Command.VolumeUp ? Interaction.VolumeStep : -Interaction.VolumeStep), commitImmediately: true);
                    break;
                case Command.Rewind:
                case Command.Forward:
                    var step = GetAdaptiveSeekSeconds(_playbackState.Duration);
                    await ExecutePlaybackCommandAsync(() => JumpAsync(action == Command.Forward ? step : -step, relative: true));
                    break;
                case Command.PreviousItem when _playbackCoordinator.CanPlayPrevious:
                case Command.NextItem when _playbackCoordinator.CanPlayNext:
                    var intent = _isMiniMode ? PlayerActivationIntent.BackgroundContinuation : PlayerActivationIntent.UserInitiated;
                    await ExecutePlaybackCommandAsync(() => action == Command.PreviousItem
                        ? _playbackCoordinator.PlayPreviousAsync(activationIntent: intent)
                        : _playbackCoordinator.PlayNextAsync(activationIntent: intent));
                    break;
                case Command.PreviousChapter:
                case Command.NextChapter:
                    var at = _playbackState.Position + 0.05;
                    var chapter = action == Command.NextChapter
                        ? _chapterList.FirstOrDefault(c => c.StartTime > at)
                        : _chapterList.Where(c => c.StartTime <= at).Reverse().Skip(1).FirstOrDefault();
                    if (chapter != null && CanSeekCurrentMedia())
                        await ExecutePlaybackCommandAsync(() => JumpAsync(chapter.StartTime));
                    break;
                case Command.UndoSeek: await UndoJumpAsync(); break;
                case Command.JumpToTime:
                    _shortcutDialogOpen = true;
                    try { await ShowJumpDialogAsync(false); }
                    finally { _shortcutDialogOpen = false; }
                    break;
                case Command.PreviousFrame:
                case Command.NextFrame:
                    if (CanSeekCurrentMedia()) await StepFrameAsync(action == Command.NextFrame);
                    break;
                case Command.LoopStart: await MarkLoopPointAsync(true); break;
                case Command.LoopEnd: await MarkLoopPointAsync(false); break;
                case Command.LoopCancel: await SetLoopAsync(null, null); break;
                case Command.Subtitles:
                case Command.AudioTracks:
                    var anchor = _isMiniMode ? MiniMoreButton : PlayerMoreButton;
                    if (anchor.IsEnabled)
                        await ShowTrackSelectionMenuAsync(anchor, action == Command.Subtitles ? VideoTrackType.Subtitle : VideoTrackType.Audio);
                    break;
                case Command.SubtitleLeft:
                case Command.SubtitleRight:
                case Command.SecondarySubtitleLeft:
                case Command.SecondarySubtitleRight:
                case Command.SubtitleUp:
                case Command.SubtitleDown:
                case Command.SubtitleReset:
                case Command.SecondarySubtitleUp:
                case Command.SecondarySubtitleDown:
                case Command.SecondarySubtitleReset:
                    await NudgeSubtitleAsync(action);
                    break;
                case Command.Transcript: OpenTranscript(); break;
                case Command.SaveFrame: await CaptureFrameAsync(""); break;
                case Command.SaveSubtitledFrame: await CaptureFrameAsync("Subtitles"); break;
                case Command.CopyFrame: await CaptureFrameAsync("Copy"); break;
                case Command.FullScreen: await SetFullScreenAsync(!_isFullScreen); break;
                case Command.ExpandMini: AttachToHost(); break;
                case Command.CloseVideo: await CloseWithAnimationAsync(); break;
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { ShowCommandFailure(ex.Message); }
    }

    private void ShortcutsChanged(object? sender, EventArgs args)
    {
        RefreshShortcutHints();
        if (_loopA.HasValue) UpdateLoopRange(_loopA, _loopB);
    }

    private void RefreshShortcutHints()
    {
        void Apply(Command command, params FrameworkElement[] targets)
        {
            var hint = _shortcuts[command].ToString();
            foreach (var target in targets)
            {
                AutomationProperties.SetAcceleratorKey(target, hint);
                if (target is MenuFlyoutItem item) item.KeyboardAcceleratorTextOverride = hint;
                else
                {
                    var label = AutomationProperties.GetName(target);
                    SetPlayerElementDescription(target, string.IsNullOrEmpty(label)
                        ? _resourceLoader.GetString("Shortcut" + command) : label, refreshHint: true);
                }
            }
        }

        Apply(Command.PlayPause, PlayPauseButton, ContextPlayPauseItem, MiniPlayPauseButton, MiniMenuPlayPause);
        Apply(Command.Mute, MiniMuteButton);
        ShortcutKeyboard.SetVolumeHelp(_shortcuts, _resourceLoader, MuteButton, MiniVolumeButton);
        Apply(Command.Rewind, RewindButton, MoreRewindItem);
        Apply(Command.Forward, ForwardButton, MoreForwardItem);
        Apply(Command.PreviousItem, PreviousButton);
        Apply(Command.NextItem, NextButton);
        Apply(Command.UndoSeek, UndoJumpItem);
        Apply(Command.JumpToTime, JumpTimeItem);
        Apply(Command.NextFrame, FrameForwardItem);
        Apply(Command.PreviousFrame, FrameBackItem);
        Apply(Command.LoopStart, LoopStartItem);
        Apply(Command.LoopEnd, LoopEndItem);
        Apply(Command.LoopCancel, LoopCancelItem, MiniLoopCancelItem);
        Apply(Command.Subtitles, SubtitleTrackButton, MoreSubtitleTrackItem);
        Apply(Command.AudioTracks, AudioTrackButton, MoreAudioTrackItem);
        Apply(Command.Transcript, MoreTranscriptItem);
        Apply(Command.SaveFrame, MoreScreenshotItem);
        Apply(Command.SaveSubtitledFrame, SaveSubtitlesItem);
        Apply(Command.CopyFrame, CopyCleanItem);
        Apply(Command.FullScreen, FullScreenButton, MoreFullScreenItem);
        Apply(Command.ExpandMini, MiniExpandButton, MiniExpandItem);
        Apply(Command.CloseVideo, CloseShortcutItem, MiniCloseItem, MiniCloseButton);
    }
}
