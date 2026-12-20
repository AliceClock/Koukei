using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Koukei.UI.Helpers;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using WinRT.Interop;
using static Koukei.UI.WinUIRegression;

namespace Koukei.UI;

public sealed partial class MainWindow
{
    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(nint hwnd);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint hwnd, out uint process);

    internal async Task VerifyForegroundAsync(bool videoOnly)
    {
        var owner = WindowNative.GetWindowHandle(this);
        var peer = nint.Parse(Environment.GetEnvironmentVariable("KOUKEI_TEST_PEER")!);
        using var handoff = EventWaitHandle.OpenExisting(Path.GetFileName(Environment.GetEnvironmentVariable("KOUKEI_PLAYER_DATA_HOME")!)!);
        GetWindowThreadProcessId(peer, out var peerPid);
        Check(peerPid != 0 && peerPid != Environment.ProcessId, $"Owner PID {Environment.ProcessId}, peer PID {peerPid}");
        await UntilAsync(() => Root.ActualWidth > 0 && WelcomeOpenButton.IsLoaded, "welcome ready");
        await SetTestSizeAsync(1280, 800);
        App.WriteStartupDiagnostic($"FOREGROUND READY owner={owner} peer={peer}");
        if (!NativeWindowEffects.IsForegroundWindow(owner) && !NativeWindowEffects.BringToFront(owner))
        {
            AppWindow.Title = "Koukei · 前台切换测试 · 请单击空白处开始";
            NativeWindowEffects.FlashTaskbar(owner);
            App.WriteStartupDiagnostic("WAIT FOR INITIAL ACTIVATION");
            await UntilAsync(() => NativeWindowEffects.IsForegroundWindow(owner), "Windows did not foreground isolated Koukei", 90000);
            NativeWindowEffects.StopTaskbarFlash(owner);
            AppWindow.Title = "Koukei";
        }
        await Task.Delay(300);

        int away = 0, back = 0, rounds = 0, failures = 0;
        void Verify(bool success, string label)
        {
            if (!success) failures++;
            App.WriteStartupDiagnostic((success ? "OK " : "ISSUE ") + label);
        }

        void Observe(object sender, WindowActivatedEventArgs args)
        {
            if (args.WindowActivationState == WindowActivationState.Deactivated) away++;
            else back++;
            var target = FocusManager.GetFocusedElement(Root.XamlRoot) as FrameworkElement;
            App.WriteStartupDiagnostic($"WINDOW {args.WindowActivationState} away={away} back={back} target={target?.Name} focus={target?.FocusState}");
        }

        async Task AwaitOwnerAsync()
        {
            if (NativeWindowEffects.IsForegroundWindow(owner)) return;
            App.WriteStartupDiagnostic("PAUSE foreground moved outside the test pair");
            NativeWindowEffects.FlashTaskbar(owner);
            await UntilAsync(() => NativeWindowEffects.IsForegroundWindow(owner), "test remained in background", 60000);
            NativeWindowEffects.StopTaskbarFlash(owner);
            await Task.Delay(250);
        }

        async Task SwitchAsync(string stage)
        {
            var cycle = rounds + 1;
            for (;;)
            {
                await AwaitOwnerAsync();
                if (!NativeWindowEffects.IsForegroundWindow(owner)) continue;
                int left = away, returned = back;
                var sent = SetForegroundWindow(peer);
                App.WriteStartupDiagnostic($"HANDOFF {cycle} {stage} sent={sent} peer={NativeWindowEffects.IsForegroundWindow(peer)} owner={NativeWindowEffects.IsForegroundWindow(owner)}");
                await UntilAsync(() => away > left, "missing deactivation event");
                if (!NativeWindowEffects.IsForegroundWindow(peer))
                {
                    await Task.Delay(75);
                    if (!NativeWindowEffects.IsForegroundWindow(peer)) continue;
                }
                // Stay in the other application past the timeout on the first
                // pointer handoff, including any pending GotFocus from the player.
                await Task.Delay(stage == "idle-long" ? 3050 : cycle % 3 == 0 ? 360 : 65);
                if (!NativeWindowEffects.IsForegroundWindow(peer)) continue;
                Check(away == left + 1, $"OUT {cycle} {stage} peer owns foreground");
                _videoView?.CheckAway();
                handoff.Set();
                await UntilAsync(() => !NativeWindowEffects.IsForegroundWindow(peer), "peer did not release foreground");
                if (!NativeWindowEffects.IsForegroundWindow(owner)) continue;
                await UntilAsync(() => back > returned, "missing foreground return");
                await Task.Delay(cycle % 2 == 0 ? 100 : 30);
                if (!NativeWindowEffects.IsForegroundWindow(owner)) continue;
                Check(back == returned + 1, $"IN {cycle} {stage} Koukei owns foreground");
                rounds++;
                return;
            }
        }

        Root.GotFocus += (_, e) =>
        {
            if (e.OriginalSource is FrameworkElement element)
                App.WriteStartupDiagnostic($"GOT {element.Name} {element.FocusState}");
        };
        Activated += Observe;
        try
        {
            var button = WelcomeOpenButton;
            var palette = ThemeHelper.Palette(Root.ActualTheme);
            var face = FindChild<Border>(button, "Face")!;
            var template = (FrameworkElement)VisualTreeHelper.GetChild(button, 0);
            var group = VisualStateManager.GetVisualStateGroups(template).Single(g => g.Name == "CommonStates");
            var bounds = ViewBounds(button);
            for (int i = 0; !videoOnly && i < 6; i++)
            {
                Check(button.Focus(FocusState.Keyboard), "welcome button focus");
                await Task.Delay(80);
                if (i % 2 == 0)
                {
                    Check(VisualStateManager.GoToState(button, "Pressed", false) &&
                        UsesColor(face.Background, palette, "KoukeiActionPressedBrush"), "welcome pressed");
                }
                await SwitchAsync("welcome");
                var state = group.CurrentState?.Name;
                App.WriteStartupDiagnostic($"BUTTON {state} focus={button.FocusState} down={button.IsPressed} pointer={button.IsPointerOver} bounds={ViewBounds(button)}");
                Verify(button.FocusState == FocusState.Keyboard, "welcome restores keyboard focus");
                Verify(!button.IsPressed && state is "Normal" or "PointerOver" &&
                    UsesColor(face.Background, palette, state == "Normal" ? "KoukeiActionFillBrush" : "KoukeiActionHoverBrush")
                    && ViewBounds(button).Equals(bounds), "welcome releases press and keeps bounds");
            }
            if (!videoOnly) await CaptureShellAsync("welcome-restored");
            await AwaitOwnerAsync();
            var file = Path.Combine(Path.GetDirectoryName(Environment.GetEnvironmentVariable("KOUKEI_SMOKE_VIDEO"))!, "seek-resume.mkv");
            await PlayLocalAsync(new[] { file });
            await _videoView!.VerifyVideoForegroundAsync(SwitchAsync, Verify);
            Check(rounds == (videoOnly ? 20 : 26) && away == back && away >= rounds && failures == 0, $"ROUNDS {rounds} away={away} back={back} failures={failures}");
        }
        finally
        {
            Activated -= Observe;
            if (_videoView != null) await VideoPlayerView.CloseCurrentAsync();
        }
    }
}

public sealed partial class VideoPlayerView
{
    private string ForegroundState() =>
        $"active={_isWindowActive} target={(FocusManager.GetFocusedElement(XamlRoot) as FrameworkElement)?.Name} focus={PlaybackSeekBar.FocusState} track={PlaybackSeekBar.TrackSizeForTest} visible={_isPlayerChromeVisible} timer={_playerChromeTimer.IsRunning} bar={ControlBar.Opacity:F2} hover={_isPointerOverControlBar}/{IsPointerOverTitleBar} paused={_playbackState.IsPaused} t={_playbackState.Position:F2}";

    internal void CheckAway()
    {
        App.WriteStartupDiagnostic("AWAY " + ForegroundState());
        Check(!_isWindowActive && !_isPlayerChromeVisible && !_playerChromeTimer.IsRunning && !ControlBar.IsHitTestVisible && !TitleBarChrome.IsHitTestVisible,
            "inactive window has no interactive chrome");
    }

    internal async Task VerifyVideoForegroundAsync(Func<string, Task> switchAsync, Action<bool, string> verify)
    {
        // States may hand off a video paused on its first frame. Only require
        // progress after unpausing, including on a fast machine that starts at 0.
        await UntilAsync(() => PlaybackSeekBar.IsEnabled && _playbackState.IsSeekable, "video ready");
        var session = _player.SessionId;
        foreach (bool paused in new[] { false, true })
        {
            await _player.SetPausedAsync(paused);
            await UntilAsync(() => _playbackState.IsPaused == paused && _playbackState.Position > 0, "video playing state");
            var initial = _playbackState.Position;
            await CheckTimelineFocusAsync();
            for (int i = 0; i < 6; i++)
            {
                await switchAsync("timeline");
                App.WriteStartupDiagnostic("RESTORED " + ForegroundState());
                verify(_isWindowActive && PlaybackSeekBar.FocusState == FocusState.Keyboard &&
                    ReferenceEquals(FocusManager.GetFocusedElement(XamlRoot), PlaybackSeekBar) &&
                    PlaybackSeekBar.TrackSizeForTest == 6 && _isPlayerChromeVisible && !_playerChromeTimer.IsRunning,
                    "timeline keeps keyboard focus and 6 DIP");
            }
            await Task.Delay(PlayerChromeAutoHideDelay + TimeSpan.FromMilliseconds(420));
            verify(_isPlayerChromeVisible && ControlBar.Opacity == 1 && TitleBarChrome.Opacity == 1 &&
                PlaybackSeekBar.FocusState == FocusState.Keyboard, "HOLD keyboard focus keeps controls visible");
            await Host.CaptureShellAsync(paused ? "paused-timeline" : "playing-timeline", ControlBar);
            Check(PlaybackSeekBar.Focus(FocusState.Pointer), "return to pointer");
            for (int i = 0; i < 4; i++)
            {
                await switchAsync(i == 0 ? "idle-long" : "idle");
                App.WriteStartupDiagnostic("RESTORED " + ForegroundState());
                verify(_isWindowActive && _isPlayerChromeVisible && PlaybackSeekBar.TrackSizeForTest == 4 &&
                    _playerChromeTimer.IsRunning, "pointer return arms hide timer");
            }
            var idle = Stopwatch.StartNew();
            await UntilAsync(() => (!_isPlayerChromeVisible && ControlBar.Opacity == 0 && TitleBarChrome.Opacity == 0) ||
                idle.ElapsedMilliseconds >= 4000, "idle timeout");
            verify(!_isPlayerChromeVisible && ControlBar.Opacity == 0 && TitleBarChrome.Opacity == 0 && !ControlBar.IsHitTestVisible && !TitleBarChrome.IsHitTestVisible && !_playerChromeTimer.IsRunning &&
                idle.ElapsedMilliseconds > 2000, $"AUTOHIDE {idle.ElapsedMilliseconds}ms " + ForegroundState());
            verify(session == _player.SessionId && paused == _playbackState.IsPaused &&
                (paused ? Math.Abs(_playbackState.Position - initial) < .1 : _playbackState.Position - initial > 5),
                "switches preserve session and play state");
        }
    }
}
