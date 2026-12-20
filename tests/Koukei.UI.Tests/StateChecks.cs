using System;
using System.IO;
using System.Threading.Tasks;
using Koukei.UI.Helpers;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using static Koukei.UI.WinUIRegression;

namespace Koukei.UI;

public sealed partial class MainWindow
{
    internal async Task VerifyStateTransitionsAsync()
    {
        // Vary the input mode while WinUI is showing a synthetic button state.
        var palette = ThemeHelper.Palette(Root.ActualTheme);
        for (int i = 0; i < 10; i++)
            await CheckGlassButtonAsync(palette, i % 2 == 0 ? FocusState.Pointer : FocusState.Keyboard);

        // Reproduce the two input-mode changes observed after CodeActivated.
        var button = WelcomeOpenButton;
        foreach (var mode in new[] { FocusState.Pointer, FocusState.Programmatic })
        {
            Check(button.Focus(FocusState.Keyboard), "focus welcome before activation");
            UpdateKeyboardFocusOnActivation(WindowActivationState.Deactivated);
            UpdateKeyboardFocusOnActivation(WindowActivationState.CodeActivated);
            Check(button.Focus(mode), $"reclassify welcome focus to {mode}");
            await UntilAsync(() => !IsRestoringKeyboardFocus, "welcome focus restoration");
            Check(button.FocusState == FocusState.Keyboard, "welcome restores keyboard mode");
        }
        UpdateKeyboardFocusOnActivation(WindowActivationState.Deactivated);
        UpdateKeyboardFocusOnActivation(WindowActivationState.PointerActivated);
        Check(button.Focus(FocusState.Pointer), "pointer activates welcome");
        await Task.Yield();
        Check(!IsRestoringKeyboardFocus && button.FocusState == FocusState.Pointer, "mouse activation wins");

        var video = Path.Combine(Path.GetDirectoryName(Environment.GetEnvironmentVariable("KOUKEI_SMOKE_VIDEO"))!, "seek-resume.mkv");
        await PlayLocalAsync(new[] { video });
        try
        {
            await _videoView!.VerifyActivationFocusAsync();
            await _videoView.ReplayActivationAsync(UpdateKeyboardFocusOnActivation);
        }
        finally { await VideoPlayerView.CloseCurrentAsync(); }
    }
}

public sealed partial class VideoPlayerView
{
    internal async Task ReplayActivationAsync(Action<WindowActivationState> activateHost)
    {
        int pass = 0;
        async Task ReplayAsync(string stage)
        {
            activateHost(WindowActivationState.Deactivated);
            HandleWindowActivation(WindowActivationState.Deactivated);
            await Task.Delay(stage == "idle-long" ? 3050 : 75);
            CheckAway();
            activateHost(WindowActivationState.CodeActivated);
            HandleWindowActivation(WindowActivationState.CodeActivated);
            if (stage == "timeline")
            {
                var mode = ++pass % 2 == 0 ? FocusState.Programmatic : FocusState.Pointer;
                Check(PlaybackSeekBar.Focus(mode), $"reclassify timeline focus to {mode}");
            }
            await UntilAsync(() => !Host.IsRestoringKeyboardFocus, "timeline focus restoration");
            await Task.Delay(60);
        }
        await _player.SeekAbsoluteAsync(0);
        await UntilAsync(() => _playbackState.IsPaused && _playbackState.Position == 0, "paused at first frame");
        await VerifyVideoForegroundAsync(ReplayAsync, Check);
    }

    private async Task CheckTimelineFocusAsync(bool reactivate = false)
    {
        Check(PlaybackSeekBar.Focus(FocusState.Keyboard), "keyboard can focus timeline");
        if (reactivate)
        {
            // Exercise the real handler without activating a desktop window or sending input.
            HandleWindowActivation(WindowActivationState.Deactivated);
            HandleWindowActivation(WindowActivationState.CodeActivated);
        }

        // Focus() updates the focused element before WinUI routes GotFocus.
        // Never refocus on failure: losing focus must still fail the test.
        bool OwnsFocus() => ReferenceEquals(FocusManager.GetFocusedElement(XamlRoot), PlaybackSeekBar) &&
            PlaybackSeekBar.FocusState == FocusState.Keyboard;
        await UntilAsync(() => !OwnsFocus() || PlaybackSeekBar.TrackSizeForTest == 6, "keyboard track did not reach six DIP");
        Check(OwnsFocus() && HasPlayerChromeKeyboardFocus(), "timeline owns keyboard focus");
        Check(PlaybackSeekBar.TrackSizeForTest == 6, "timeline thickens to six DIP with keyboard focus");
        Check(_isPlayerChromeVisible && !_playerChromeTimer.IsRunning, "focused timeline keeps transport visible");
    }

    internal async Task VerifyActivationFocusAsync()
    {
        await _player.SetPausedAsync(true);
        await UntilAsync(() => PlaybackSeekBar.IsEnabled && PlaybackSeekBar.ActualWidth > 0, "timeline ready");
        for (int i = 0; i < 20; i++)
        {
            SetPlayerChromeVisible(true);
            if (i % 2 == 0) Check(PlayPauseButton.Focus(FocusState.Keyboard), "focus play button");
            else Check(PlaybackSeekBar.Focus(FocusState.Pointer), "pointer focuses timeline");
            await UntilAsync(() => PlaybackSeekBar.TrackSizeForTest == 4, "resting track before focus");
            ShowVolumeFlyout();
            await UntilAsync(() => VolumeFlyout.IsOpen && HasOpenPlayerFlyout, "open volume");
            VolumeFlyout.Hide();
            await UntilAsync(() => !HasOpenPlayerFlyout && !VolumeFlyout.IsOpen, "dismiss volume");
            SetPlayerChromeVisible(false);
            ApplyPlayerPalette();
            SetPlayerChromeVisible(true);
            await CheckTimelineFocusAsync(reactivate: true);
        }
        // The focus event is delivered asynchronously, sometimes after deactivation.
        Check(PlaybackSeekBar.Focus(FocusState.Pointer), "pointer focus before deactivation");
        HandleWindowActivation(WindowActivationState.Deactivated);
        await UntilAsync(() => PlaybackSeekBar.TrackSizeForTest == 4, "pending pointer focus delivered");
        Check(!_isPlayerChromeVisible && !_playerChromeTimer.IsRunning, "late pointer focus keeps inactive controls hidden");
        HandleWindowActivation(WindowActivationState.CodeActivated);

        // A pointer-only focus must still be released, allowing automatic hiding.
        Check(PlaybackSeekBar.Focus(FocusState.Pointer), "change to pointer focus");
        HandleWindowActivation(WindowActivationState.CodeActivated);
        await UntilAsync(() => ReferenceEquals(FocusManager.GetFocusedElement(XamlRoot), RootPanel) &&
            PlaybackSeekBar.TrackSizeForTest == 4, "unclaimed focus returns to the canvas");
        Check(CanAutoHidePlayerChrome, "pointer-only activation permits automatic hiding");
    }
}
