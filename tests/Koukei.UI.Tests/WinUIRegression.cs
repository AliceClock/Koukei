using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Koukei.Audio;
using Koukei.UI.Helpers;
using Koukei.UI.Services;
using Koukei.Video;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Composition;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Foundation;
using Windows.Graphics;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;
using static Koukei.UI.WinUIRegression;

namespace Koukei.UI
{

// Compiled only by WinUIRegression.targets, never by the shipping player.
internal static partial class WinUIRegression
{
    [STAThread]
    public static void Main()
    {
        var folder = Environment.GetEnvironmentVariable("KOUKEI_PLAYER_DATA_HOME")!;
        var log = Environment.GetEnvironmentVariable("KOUKEI_UI_STARTUP_DIAGNOSTICS");
        var part = Environment.GetEnvironmentVariable("KOUKEI_TEST_PART");
        if (string.IsNullOrEmpty(folder) || !Path.GetFileName(folder).StartsWith("winui-", StringComparison.Ordinal) ||
            Path.GetDirectoryName(log) != folder || part is not ("All" or "Network" or "Queues" or "Settings" or "Music" or "Video" or "Recovery" or "Sleep" or "Preview" or "States" or "Foreground" or "ForegroundVideo" or "LoopKeys" or "MusicKeys" or "MediaControls" or "ShellControls" or "MediaKeys" or "ShellMessages" or "MiniAudio" or "DesktopLyrics" or "MusicSwitch" or "Subtitles" or "Shortcuts" or "VideoPreferences" or "VideoAdvanced" or "Hdr" or "HdrRecovery" or "HdrSleep" or "HdrDisplays" or "HdrHotplug" or "HdrMiniRecovery"))
            throw new InvalidOperationException("Use the isolated Run-WinUIRegression.ps1 launcher.");

        var wait = Stopwatch.StartNew();
        using var audioLease = Koukei.Tests.AudioDeviceLease.AcquireAsync().GetAwaiter().GetResult();
        App.WriteStartupDiagnostic($"WASAPI test lease acquired after {wait.ElapsedMilliseconds} ms.");
        var music = Directory.CreateDirectory(Path.Combine(folder, "Koukei Sessions")).FullName;
        var files = Enumerable.Range(0, 128).Select(n => MakeSilentFile(music, n)).ToArray();
        WinRT.ComWrappersSupport.InitializeComWrappers();
        Microsoft.UI.Xaml.Application.Start(_ =>
        {
            var queue = DispatcherQueue.GetForCurrentThread();
            SynchronizationContext.SetSynchronizationContext(new DispatcherQueueSynchronizationContext(queue));
            var app = new App();
            queue.TryEnqueue(DispatcherQueuePriority.Low, async () =>
            {
                try
                {
                    var shell = App.MainWindow!;
                    if (part is "Foreground" or "ForegroundVideo")
                        await shell.VerifyForegroundAsync(part == "ForegroundVideo");
                    else if (part == "HdrMiniRecovery")
                        await shell.VerifyMiniPowerRecoveryAsync();
                    else if (part == "Hdr")
                        await shell.VerifyHdrAsync();
                    else if (part == "VideoPreferences")
                        await shell.VerifyVideoPreferencesAsync();
                    else if (part == "VideoAdvanced")
                        await shell.VerifyVideoAdvancedAsync();
                    else if (part == "Settings")
                        await shell.VerifySettingsNavigationAsync();
                    else if (part is "HdrDisplays" or "HdrHotplug")
                        await shell.VerifyPhysicalDisplaysAsync(part);
                    else if (part == "Subtitles")
                        await shell.VerifySubtitleEditingAsync();
                    else if (part == "Network")
                        await shell.VerifyNetworkAsync();
                    else if (part == "Queues")
                        await shell.VerifyLocalQueueAsync(files);
                    else if (part is "MediaControls" or "ShellControls" or "MediaKeys" or "ShellMessages")
                        await shell.VerifyMediaControlsAsync(files, part);
                    else if (part == "MiniAudio")
                        await shell.VerifyMiniAudioAsync(files);
                    else if (part == "DesktopLyrics")
                        await shell.VerifyDesktopLyricsAsync(files);
                    else if (part == "Shortcuts")
                        await shell.VerifyShortcutsAsync(files);
                    else if (part == "MusicSwitch")
                        await shell.VerifyMusicSwitchKeysAsync(files);
                    else if (part == "MusicKeys")
                        await shell.VerifyPhysicalMusicKeysAsync(files);
                    else if (part == "LoopKeys")
                        await shell.VerifyLoopKeysAsync();
                    else if (part == "Preview")
                        await shell.VerifyPreviewAsync();
                    else if (part is "Recovery" or "Sleep" or "HdrRecovery" or "HdrSleep")
                        await shell.VerifyPowerRecoveryAsync(files[1], part is "Sleep" or "HdrSleep", part is "HdrRecovery" or "HdrSleep");
                    else
                        await shell.WinUIRegressionAsync(files, part);
                    App.WriteStartupDiagnostic("WINUI PASS " + part);
                }
                catch (Exception error)
                {
                    App.WriteStartupDiagnostic("WINUI ERROR", error);
                }
                finally { App.MainWindow?.Close(); }
            });
        });
    }

    internal const int SilentFileSampleRate = 48000;

    private static string MakeSilentFile(string folder, int n)
    {
        var file = Path.Combine(folder, $"{n:00} · 光景测试曲.wav");
        if (n == 0)
        {
            File.WriteAllText(Path.ChangeExtension(file, ".lrc"),
                "[00:00.00]第一行随播放点亮\n[00:08.00]第二行的文字与第一行对齐\n[00:16.00]第三行等待切换\n[00:21.00]最后一行");
        }
        const int rate = SilentFileSampleRate;
        var bytes = n < 3 ? rate * 4 * 24 : rate;
        using var writer = new BinaryWriter(File.Create(file));
        writer.Write("RIFF"u8); writer.Write(bytes + 36); writer.Write("WAVEfmt "u8);
        writer.Write(16); writer.Write((short)1); writer.Write((short)2);
        writer.Write(rate); writer.Write(rate * 4); writer.Write((short)4); writer.Write((short)16);
        writer.Write("data"u8); writer.Write(bytes); writer.Write(new byte[bytes]);
        return file;
    }

    internal static void Check(bool condition, string label)
    {
        if (!condition) throw new InvalidOperationException(label);
        App.WriteStartupDiagnostic("OK " + label);
    }

    internal static async Task UntilAsync(Func<bool> ready, string label, int timeoutMs = 4500)
    {
        var clock = Stopwatch.StartNew();
        while (!ready())
        {
            if (clock.ElapsedMilliseconds > timeoutMs) throw new TimeoutException(label);
            await Task.Delay(25);
        }
    }

    internal static T? FindChild<T>(DependencyObject root, string? name = null) where T : FrameworkElement
    {
        if (root is T match && (name is null || match.Name == name)) return match;
        for (var n = 0; n < VisualTreeHelper.GetChildrenCount(root); n++)
            if (FindChild<T>(VisualTreeHelper.GetChild(root, n), name) is { } child) return child;
        return null;
    }

    internal static T FindPresenter<T>(DependencyObject item) where T : FrameworkElement
    {
        for (var node = VisualTreeHelper.GetParent(item); node != null; node = VisualTreeHelper.GetParent(node))
            if (node is T presenter) return presenter;
        throw new InvalidOperationException($"Missing {typeof(T).Name}");
    }
}

// The throw-only command surface prevents this fixture from selecting, saving or opening any device.
internal sealed class OutputFixture(string path) : IAudioPlaybackService, IAudioOutputService
{
    public event EventHandler<AudioPlaybackStateChangedEventArgs>? StateChanged;
    public event EventHandler<AudioMediaChangedEventArgs>? MediaChanged;
    public event EventHandler<AudioOutputChangedEventArgs>? OutputChanged;
    public event EventHandler<AudioPlaybackEndedEventArgs>? PlaybackEnded { add { } remove { } }
    public event EventHandler? OutputDevicesChanged { add { } remove { } }

    public AudioOutputPreferences OutputPreferences { get; } = new();
    public AudioOutputSnapshot Output { get; private set; } = new(Guid.NewGuid(), new(), null, AudioOutputMode.Shared, AudioOutputStatus.Idle);
    private AudioPlaybackState _state = AudioPlaybackState.Empty;

    public void SetFailure(bool failed)
    {
        var id = failed ? Output.SessionId : Guid.NewGuid();
        AudioOutputFailure? failure = failed ? new(AudioOutputFailureCode.DeviceUnavailable, "Simulated disconnected device") : null;
        Output = Output with { SessionId = id, Status = failed ? AudioOutputStatus.Failed : AudioOutputStatus.Ready, Failure = failure };
        _state = _state with { SessionId = id, Status = failed ? AudioPlaybackStatus.Failed : AudioPlaybackStatus.Paused,
            Duration = 24, ErrorMessage = failure?.Detail };
        OutputChanged?.Invoke(this, new(Output));
        StateChanged?.Invoke(this, new(_state));
        if (!failed) MediaChanged?.Invoke(this, new(new(path, Path.GetFileNameWithoutExtension(path), null, null, null), id));
    }

    public Task<IReadOnlyList<AudioOutputDevice>> GetOutputDevicesAsync(CancellationToken token = default) =>
        Task.FromResult<IReadOnlyList<AudioOutputDevice>>(Array.Empty<AudioOutputDevice>());
    public Task<AudioPlaybackState> GetPlaybackStateAsync(CancellationToken token = default) => Task.FromResult(_state);
    public Task SetOutputPreferencesAsync(AudioOutputPreferences preferences, CancellationToken token = default) => throw new NotSupportedException();
    public Task RetryOutputAsync(AudioOutputRetry? retry = null, CancellationToken token = default) => throw new NotSupportedException();
    public Task PlayAsync(AudioPlaybackRequest request, CancellationToken token = default) => throw new NotSupportedException();
    public Task SetPausedAsync(bool paused, CancellationToken token = default) => throw new NotSupportedException();
    public Task SeekAbsoluteAsync(double seconds, CancellationToken token = default) => throw new NotSupportedException();
    public Task SetVolumeAsync(double volume, CancellationToken token = default) => throw new NotSupportedException();
    public Task SetMutedAsync(bool muted, CancellationToken token = default) => throw new NotSupportedException();
    public Task SetSpeedAsync(double speed, CancellationToken token = default) => throw new NotSupportedException();
    public Task StopAsync(CancellationToken token = default) => throw new NotSupportedException();
    public Task CloseAsync(CancellationToken token = default) => throw new NotSupportedException();
}

public sealed partial class MainWindow
{
    private double _testHeroHeight;

    internal async Task WinUIRegressionAsync(string[] audio, string part)
    {
        await UntilAsync(() => Root.XamlRoot is not null && Root.ActualWidth > 0, "shell load");
        await SetTestSizeAsync(1280, 800);
        App.WriteStartupDiagnostic($"Text scale {new Windows.UI.ViewManagement.UISettings().TextScaleFactor:P0}");
        Check(WelcomeState.Visibility == Visibility.Visible && DashboardHeader.Visibility == Visibility.Collapsed &&
              WelcomeOpenButton.IsEnabled && WelcomeOpenButton.ActualWidth > 0 && ContinueCard.Visibility == Visibility.Collapsed,
            "empty home presents a single open action");
        await CaptureShellAsync("welcome");
        var requested = ThemeHelper.RootTheme;
        var highContrast = new Windows.UI.ViewManagement.AccessibilitySettings().HighContrast;
        var dictionaries = Microsoft.UI.Xaml.Application.Current.Resources.MergedDictionaries[1].ThemeDictionaries;
        foreach (var choice in new[] { ElementTheme.Dark, ElementTheme.Light, ElementTheme.Default, requested })
        {
            ThemeHelper.RootTheme = choice;
            await Task.Delay(100);
            Check(ThemeHelper.RootTheme == choice && (choice == ElementTheme.Default || Root.ActualTheme == choice),
                $"switch to {choice}, effective {Root.ActualTheme}");
            CheckWordmark(highContrast);
            if (!highContrast) await CheckTitleBarIconAsync();
            var expected = highContrast ? Visibility.Collapsed : Visibility.Visible;
            Check(GlassAtmosphere.Visibility == expected && !GlassAtmosphere.IsHitTestVisible,
                $"{choice} glass decorations are {expected} and pass through input");
            var palette = ThemeHelper.Palette(Root.ActualTheme);
            CheckAccentButton(WelcomeOpenButton, palette);
            if (!highContrast)
            {
                Check(GlassAtmosphere.ActualWidth > 0 && IsSoftWarmLight(GlassAtmosphere.Background) &&
                      IsSoftWarmLight(FindChild<Border>(GlassAtmosphere)?.Background) &&
                      UsesColor(WelcomeOpenButton.Background, palette, "KoukeiActionFillBrush"),
                    $"{choice} keeps both window lights subtle and refreshes the primary action");
            }
        }
        if (part == "States")
        {
            await VerifyStateTransitionsAsync();
            return;
        }
        if (!highContrast) await CheckGlassButtonAsync((ResourceDictionary)dictionaries[Root.ActualTheme.ToString()]);
        Check(MotionHelper.GetDuration(MotionPreset.Fast).TotalMilliseconds == 120 &&
              MotionHelper.GetDuration(MotionPreset.Standard).TotalMilliseconds == 180 &&
              MotionHelper.GetDuration(MotionPreset.Panel).TotalMilliseconds == 220 &&
              MotionHelper.GetDuration(MotionPreset.Page).TotalMilliseconds == 240, "motion timing 120/180/220/240");
        CheckArtworkPalette((ResourceDictionary)dictionaries["Light"], (ResourceDictionary)dictionaries["Dark"]);
        foreach (var name in new[] { "Light", "Dark", "Default" })
        {
            var colors = (ResourceDictionary)dictionaries[name];
            CheckGlassPalette(colors, name);
            CheckSemanticColors(colors, name);
        }
        var hc = (ResourceDictionary)dictionaries["HighContrast"];
        Check(hc["KoukeiTimelineProgressBrush"] is SolidColorBrush &&
              hc["KoukeiLightGlassBrush"] is SolidColorBrush { Color.A: 255 } &&
              hc["KoukeiFrostedGlassBrush"] is SolidColorBrush { Color.A: 255 } &&
              hc["KoukeiGlassEdgeBrush"] is SolidColorBrush { Color.A: 255 } &&
              (Visibility)hc["KoukeiToolGlassVisibility"] == Visibility.Collapsed &&
              hc["KoukeiOpticalRimBrush"] is SolidColorBrush { Color.A: 255 } &&
              hc["KoukeiGlassAcrylicBrush"] is SolidColorBrush { Color.A: 255 } &&
              hc["KoukeiVideoControlBarBrush"] is SolidColorBrush { Color.A: 255 } &&
              hc["KoukeiMiniVideoControlBarBrush"] is SolidColorBrush { Color.A: 255 } &&
              hc["KoukeiMiniVideoBottomFadeBrush"] is SolidColorBrush { Color.A: 0 } &&
              hc["KoukeiVideoTitleSurfaceBrush"] is SolidColorBrush { Color.A: 255 } &&
              hc["KoukeiQueueOutlineBrush"] is SolidColorBrush { Color.A: 255 }, "high contrast solid progress, video bar and outlines");
        Check(MotionHelper.AnimationsEnabled == new Windows.UI.ViewManagement.UISettings().AnimationsEnabled,
            $"motion follows the OS setting, enabled={MotionHelper.AnimationsEnabled}");
        Check(new PlayerThemePalette().Progress == ((SolidColorBrush)((ResourceDictionary)dictionaries[
            new Windows.UI.ViewManagement.AccessibilitySettings().HighContrast ? "HighContrast" : "Dark"])["KoukeiTimelineProgressBrush"]).Color,
            "runtime video progress is read from the forced dark or high contrast dictionary");
        if (Environment.GetEnvironmentVariable("KOUKEI_QA_ENGLISH") == "True")
            Check(OpenFilesLabel.Text == "Open files", "English XAML resources loaded");
        CheckFonts();
        var rows = audio.Select((path, i) => new RecentFile(path, null, DateTimeOffset.Now.AddMinutes(-i - 2))).ToArray();
        File.WriteAllText(Path.Combine(Environment.GetEnvironmentVariable("KOUKEI_PLAYER_DATA_HOME")!, "recent-files.json"), JsonSerializer.Serialize(rows));
        RefreshDashboard();
        await Task.Delay(200);
        Root.UpdateLayout();
        Check(ContinueCard.Visibility == Visibility.Visible && Math.Abs(ContinueArtwork.ActualWidth - ContinueArtwork.ActualHeight) < 1,
            "recent music hero shows a square cover");
        Check(Recent.Background is SolidColorBrush { Color.A: 0 } &&
              UsesColor(ContinueCard.Background, ThemeHelper.Palette(Root.ActualTheme), "KoukeiFrostedGlassBrush"),
            "clear list under the frosted home banner");
        Check(ContinueTitle.Text.Contains("光景测试曲") && AutomationProperties.GetName(ContinueArtwork).Contains("光景测试曲"),
            "mixed title preserves the full text and artwork accessible name");
        var recentCover = FindChild<FrameworkElement>((DependencyObject)Recent.ContainerFromIndex(0), "RowArtwork")!;
        Check(recentCover.ActualWidth > 0 && Math.Abs(recentCover.ActualWidth - recentCover.ActualHeight) < 1,
            "recent music row shows a square cover");
        CheckListArtwork(recentCover, highContrast);
        Check(ContinueImage is { PlaceholderOpacity: 1, Opacity: 1 } && FindChild<Image>(ContinueImage) is { Opacity: 1 },
            "home hero keeps full cover opacity");
        _testHeroHeight = ContinueCard.ActualHeight;
        await CaptureShellAsync("home");
        await CheckCrimsonHomeAsync(rows[0]);
        if (requested == ElementTheme.Default)
        {
            // Scope the contrast preview to this root. No Windows preferences are changed.
            var preview = new ResourceDictionary();
            foreach (var entry in hc) preview[entry.Key] = entry.Value;
            Root.Resources.MergedDictionaries.Add(preview);
            ThemeHelper.RootTheme = Root.ActualTheme == ElementTheme.Dark ? ElementTheme.Light : ElementTheme.Dark;
            await Task.Delay(240);
            Check(ContinueCard.Background is SolidColorBrush { Color.A: 255 } &&
                  ContinueCard.BorderBrush is SolidColorBrush { Color.A: 255 } outline &&
                  outline.Color == ((SolidColorBrush)hc["KoukeiQueueOutlineBrush"]).Color,
                "contrast preview replaces the translucent hero and restores the system outline");
            Check(GlassAtmosphere.Visibility == Visibility.Collapsed, "contrast preview removes the atmosphere");
            CheckAccentButton(ContinueButton, hc);
            CheckWordmark(true);
            CheckListArtwork(recentCover, highContrast: true);
            await CaptureShellAsync("contrast-preview");
            Check(UsesColor(FindChild<Border>(ContinueButton, "Face")?.Background, hc, "KoukeiActionFillBrush") &&
                  UsesColor(ContinueButton.Foreground, hc, "KoukeiActionTextBrush"),
                "contrast swaps the playback disc and glyph to the system highlight pair");
            Root.Resources.MergedDictionaries.Remove(preview);
            ThemeHelper.RootTheme = requested;
            await Task.Delay(240);
            CheckListArtwork(recentCover, highContrast);
        }
        Check(Recent.ItemsPanelRoot is ItemsStackPanel && Recent.Items.Count > 100 &&
              Recent.ContainerFromIndex(Recent.Items.Count - 1) == null, "long history keeps offscreen rows virtualized");
        await SetTestSizeAsync(760, 620);
        Check(ContinueCard.Visibility == Visibility.Collapsed && OpenFilesButton.ActualHeight >= 39, "short window collapses hero and preserves open action");
        var compactPalette = ThemeHelper.Palette(Root.ActualTheme);
        CheckAccentButton(OpenFilesButton, compactPalette);
        Check(UsesColor(OpenFilesButton.Background, compactPalette, "KoukeiActionFillBrush") &&
              UsesColor(OpenFilesButton.Foreground, compactPalette, "KoukeiActionTextBrush"),
            "open action regains the primary colors when the hero is hidden");
        await CaptureShellAsync("home-standard");
        await SetTestSizeAsync(480, 800);
        var title = ContinueTitle.Text;
        var scaled = new[] { ContinueTitle, ContinueDetail, ContinueOverline };
        Check(ContinueTitle.FontSize == 18 && ContinueDetail.FontSize == 13, "compact hero and metadata sizes");
        HeadingText.Set(ContinueTitle, string.Concat(Enumerable.Repeat("夜航 · A very long title / ", 8)));
        foreach (var t in scaled) t.FontSize *= 1.5;
        await Task.Delay(200);
        Check(ContinueButton.ActualWidth > 0 && ContinueButton.TransformToVisual(Root).TransformPoint(new Point(ContinueButton.ActualWidth, 0)).X <= Root.ActualWidth+1 &&
              ContinueIdentity.ActualWidth > 0, "long bilingual title and local 150% hero text keep action inside window");
        await CaptureShellAsync("home-long-150");
        // Restore style inheritance so wide windows don't keep the compact local override.
        foreach (var t in scaled) t.ClearValue(TextBlock.FontSizeProperty);
        HeadingText.Set(ContinueTitle, title);
        await SetTestSizeAsync(480, 520);
        Check(ContinueCard.Visibility == Visibility.Collapsed && OpenFilesButton.ActualWidth > 0 && Recent.ActualHeight > 80,
            "minimum home gives the list space");
        await CaptureShellAsync("home-compact");
        await SetTestSizeAsync(1280, 800);
        Check(ContinueTitle.FontSize == 32 && ContinueTitle.FontFamily.Source.Contains("Nunito-VF.ttf"),
            "home heading restores the full 32 DIP song style after text scaling");
        Check(!VideoPlayerView.ReportPlaybackError(new InvalidOperationException("idle")) && _view == ShellView.Home,
            "idle player does not accept video errors");
        await PlayLocalAsync(new[] { Path.Combine(Path.GetDirectoryName(audio[0])!, "not-present.mp4") });
        Check(_view == ShellView.Home && _videoView is null && Notice.IsOpen && Notice.Severity == InfoBarSeverity.Error &&
              ReferenceEquals(Notice.ActionButton, NoticeOpenButton),
            "missing media stays on home with a visible error");
        await Task.Delay(250);
        if (!highContrast)
        {
            var noticePalette = ThemeHelper.Palette(Root.ActualTheme);
            Check(UsesColor(FindChild<Border>(Notice, "ContentRoot")?.Background, noticePalette, "InfoBarErrorSeverityBackgroundBrush") &&
                  UsesColor(FindChild<TextBlock>(Notice, "IconBackground")?.Foreground, noticePalette, "KoukeiDangerBrush"),
                "missing media uses the error surface and danger icon");
        }
        await CaptureShellAsync("missing-media");
        Notice.IsOpen = false;
        if (part != "Video") await CheckMusicAsync(audio);
        if (part == "Music") return;

        var video = Environment.GetEnvironmentVariable("KOUKEI_SMOKE_VIDEO")!;
        var second = Environment.GetEnvironmentVariable("KOUKEI_SMOKE_SECOND_VIDEO")!;
        await PlayLocalAsync(audio.Prepend(second).Prepend(video));
        Check(_videoView != null && _view == ShellView.Video && !Notice.IsOpen,
            Notice.IsOpen ? "video activation failed " + Notice.Message : "video activation");
        await _videoView!.WinUIRegressionVideoAsync();
        await VerifyVideoResumeAsync(Path.Combine(Path.GetDirectoryName(video)!, "seek-resume.mkv"));
    }

    private async Task VerifyVideoResumeAsync(string path)
    {
        const double target = 16.5;
        await PlayLocalAsync(new[] { path });
        await UntilAsync(() => _player.Snapshot.Video is { IsSeekable: true, Position: > 0 }, "resume fixture ready");
        var session = _player.Snapshot.SessionId;
        await _player.SetPausedAsync(true, session);
        await _player.SeekAbsoluteAsync(target, session);
        await UntilAsync(() => _player.Snapshot.Video is { IsPaused: true, Position: >= target }, "resume marker");
        await _videoView!.CheckResumeSubtitleAsync(select: true);
        await VideoPlayerView.CloseCurrentAsync();
        await _player.FlushPlaybackProgressAsync();
        var saved = _history.ReadRecent().Single(x => x.Path == path).PositionTicks;
        Check(saved.HasValue && Math.Abs(TimeSpan.FromTicks(saved.Value).TotalSeconds - target) <= .04,
            "close records the exact paused position with a selected subtitle");

        await PlayLocalAsync(new[] { path });
        await UntilAsync(() => _player.Snapshot.SessionId != session &&
            _player.Snapshot.Video is { IsPaused: false, Position: >= target }, "history position applied");
        var clock = Stopwatch.StartNew();
        var start = _player.Snapshot.Video!.Position;
        await _videoView!.CheckResumeSubtitleAsync(select: false);
        await Task.Delay(650);
        var position = _player.Snapshot.Video!.Position;
        Check(start < target + .3 && Math.Abs(position - start - clock.Elapsed.TotalSeconds) < .1,
            $"reopening local video restores the selected subtitle and plays continuously from {start:F3} to {position:F3}");
        await VideoPlayerView.CloseCurrentAsync();
        await _player.FlushPlaybackProgressAsync();
    }

    private async Task CheckMusicAsync(string[] audio)
    {
        await PlayLocalAsync(new[] { Path.GetDirectoryName(audio[0])! });
        await UntilAsync(() => _view == ShellView.Audio && Queue.Items.Count == audio.Length, "explicit audio folder open");
        Check(_player.LocalQueueFiles().SequenceEqual(audio), "folder opens 128 audio files in numeric order and skips lyrics");
        var playing = _player.Snapshot;
        await PlayLocalAsync(new[] { audio[0] }, append: true);
        var appended = _player.PlaybackQueue.Last();
        Check(_player.Snapshot.SessionId == playing.SessionId && appended.QueueEntryId != playing.QueueEntryId &&
            _player.PlaybackQueue.Count == audio.Length + 1, "append duplicate path without interrupting playback");
        await _player.MoveQueueItemAsync(appended.QueueEntryId, playing.QueueEntryId!.Value, QueuePlacement.After);
        Check(_player.PlaybackQueue[1].QueueEntryId == appended.QueueEntryId, "move appended identity after current");
        await _options.UpdateAsync(o => o with { RestoreQueue = true });
        Check(ReadState<string[]>("queue")?.SequenceEqual(_player.LocalQueueFiles()) == true,
            "queue snapshot remembers order and duplicate local paths");
        await _options.UpdateAsync(o => o with { RestoreQueue = false });
        Check(!File.Exists(StatePath("queue")), "turning queue restoration off removes the snapshot");
        await _player.RemoveQueueItemAsync(appended.QueueEntryId);
        Check(_player.Snapshot.SessionId == playing.SessionId, "remove duplicate preserves playback");
        Check(!Notice.IsOpen && _player.PlaybackQueue[0].IsCurrent,
            Notice.IsOpen ? "music activation failed " + Notice.Message : "music activation");
        await Task.Delay(440);
        var page = (Pages.AudioPlayerPage)AudioFrame.Content;
        page.VerifyQuietStatus();
        await page.VerifyLyricsAsync();
        await CaptureShellAsync("music");
        await page.VerifyLyricToolsAsync(this);
        await page.VerifyInlineQueueAsync();
        Check(_view == ShellView.Audio && ReferenceEquals(AudioFrame.Content, page), "queue keeps music page open");
        await CaptureShellAsync("music-queue");
        page.ShowTestLyrics();
        await SetTestSizeAsync(1920, 1080);
        page.VerifyAudioLayout(wide: true);
        page.VerifyWideArtworkAndLyrics();
        await CaptureShellAsync("music-desktop", maxWidth: 960);
        await SetTestSizeAsync(1280, 620);
        page.VerifyAudioLayout(wide: true);
        await CaptureShellAsync("music-wide-short");
        await SetTestSizeAsync(480, 520);
        page.VerifyAudioLayout(wide: false);
        await page.VerifyCompactLyricsAsync();
        await CaptureShellAsync("music-compact");
        await SetTestSizeAsync(1280, 800);
        ReturnFromAudioPlayer();
        await Task.Delay(300);
        var playingText = AutomationProperties.GetName(ContinueButton);
        var pauseGlyph = ContinueActionGlyph.Glyph;
        Continue_Click(ContinueButton, null!);
        await UntilAsync(() => _audio.State.Status == AudioPlaybackStatus.Paused &&
            AutomationProperties.GetName(ContinueButton) != playingText && ContinueActionGlyph.Glyph != pauseGlyph, "home pause action and status update");
        Check(_view == ShellView.Home && _player.PlaybackQueue[0].IsCurrent, "pause stays on home with same song");
        CheckQueueMetadata();
        await CaptureShellAsync("home-paused");
        Continue_Click(ContinueButton, null!);
        await UntilAsync(() => _audio.State.Status == AudioPlaybackStatus.Playing &&
            AutomationProperties.GetName(ContinueButton) == playingText && ContinueActionGlyph.Glyph == pauseGlyph, "home resume action and status update");
        Check(_view == ShellView.Home && _player.PlaybackQueue[0].IsCurrent, "resume stays on home with same song");
        Queue.ScrollIntoView(Queue.Items[15], ScrollIntoViewAlignment.Leading);
        await Task.Delay(250);
        var item = (ListViewItem)Queue.ContainerFromIndex(15);
        Check(item.Focus(FocusState.Keyboard), "keyboard focus in scrolled queue");
        await Task.Delay(150);
        var scroll = FindChild<ScrollViewer>(Queue)!;
        var offset = scroll.VerticalOffset;
        var source = Queue.ItemsSource;
        await _player.PlayNextAsync(activationIntent: PlayerActivationIntent.BackgroundContinuation);
        await Task.Delay(300);
        Check(_view == ShellView.Home && _player.PlaybackQueue[1].IsCurrent && ReferenceEquals(source, Queue.ItemsSource),
            "background advance updates active item without opening a page or replacing the queue");
        Check(offset > 0 && Math.Abs(scroll.VerticalOffset - offset) < 2 &&
              IsWithin(FocusManager.GetFocusedElement(Root.XamlRoot) as DependencyObject, item),
            "scrolled queue keeps focus and offset");
        ShowAudio();
        await Task.Delay(400);
        var emptyLyrics = (Pages.AudioPlayerPage)AudioFrame.Content;
        await emptyLyrics.VerifyNoLyricsAsync();
        await CaptureShellAsync("music-no-lyrics");
        ReturnFromAudioPlayer();
        await Task.Delay(280);
        ShowSettings();
        await Task.Delay(750);
        await CaptureShellAsync("settings");
        await _player.PlayNextAsync(activationIntent: PlayerActivationIntent.BackgroundContinuation);
        await Task.Delay(300);
        Check(_view == ShellView.Settings && _viewBeforeSettings == ShellView.Home && _player.PlaybackQueue[2].IsCurrent,
            "background advance leaves settings and its return target intact");
        var settings = (Pages.SettingsPage)SettingsFrame.Content;
        await SetTestSizeAsync(480, 520);
        await settings.CheckChoicesAsync(this);
        await CaptureShellAsync("settings-compact");
        await settings.CheckPreferencesAsync(this);
        await SetTestSizeAsync(1280, 800);
        await settings.VisitAsync("VideoPage");
        var decoderSettings = FindChild<Controls.VideoPlaybackOptionsControl>(settings)!;
        await decoderSettings.VerifyContextAsync(active: false);
        await settings.VisitAsync("OutputPage");
        var output = FindChild<Controls.AudioOutputControl>(settings)!;
        await output.VerifyRecoveryAsync(this);
        ReturnFromSettings();
        Check(_view == ShellView.Home, "settings returns to home after advance");
        await _player.StopAllAsync();
        await SetTestSizeAsync(480, 520);
        var fixture = new OutputFixture(audio[0]);
        using var session = new AudioPlayerSession(fixture, _player);
        session.Start(Root.DispatcherQueue);
        var simulated = new Pages.AudioPlayerPage(session, _player, App.Services.GetRequiredService<AudioLyricsPreferenceStore>(),
            new AudioOutputServices(fixture, _player, new AudioOutputPreferenceStore()));
        Grid.SetRow(simulated, 2);
        Root.Children.Add(simulated);
        try { await simulated.VerifyOutputEntryAsync(this, fixture); }
        finally { Root.Children.Remove(simulated); }
        await SetTestSizeAsync(1280, 800);
    }

    private void CheckQueueMetadata()
    {
        var rows = _player.PlaybackQueue.ToArray();
        var first = rows[0];
        var audioRow = new Pages.AudioQueueRow(first, "Current");
        PlaybackQueueItem Replace(string? artist, string? artwork, bool current) =>
            new(first.MediaId, first.Title, first.FilePath, first.Kind, current, artist, first.Album, artwork,
                TimeSpan.FromSeconds(42), first.PreferredAttachmentPath) { QueueEntryId = first.QueueEntryId };
        rows[0] = Replace(first.Artist, first.ThumbnailPath, !first.IsCurrent);
        Check(HasSameQueue(rows) && audioRow.Matches(rows[0]), "position and selection preserve home and music rows");
        rows[0] = Replace("Changed artist", first.ThumbnailPath, first.IsCurrent);
        Check(!HasSameQueue(rows) && !audioRow.Matches(rows[0]), "artist-only changes invalidate home and music rows");
        rows[0] = Replace(first.Artist, "changed-art.png", first.IsCurrent);
        Check(!HasSameQueue(rows) && !audioRow.Matches(rows[0]), "artwork-only changes invalidate home and music rows");
    }

    internal async Task SetTestSizeAsync(int width, int height)
    {
        if (AppWindow.Presenter is OverlappedPresenter { State: not OverlappedPresenterState.Restored } presenter)
        {
            App.WriteStartupDiagnostic($"Restoring {presenter.State} test presenter before resize to {width} x {height}");
            presenter.Restore();
            await UntilAsync(() => presenter.State == OverlappedPresenterState.Restored, "restore test window before resizing");
            await Task.Delay(170);
            Root.UpdateLayout();
        }
        var scale = Root.XamlRoot.RasterizationScale;
        // The title bar is extended into the client. Compensate using the actual XAML root.
        for (int pass = 0; pass < 3; pass++)
        {
            var dx = width - Root.ActualWidth;
            var dy = height - Root.ActualHeight;
            if (Math.Abs(dx) < 1 && Math.Abs(dy) < 1) break;
            var current = AppWindow.Size;
            var target = new SizeInt32(current.Width + (int)Math.Round(dx * scale),
                current.Height + (int)Math.Round(dy * scale));
            var prior = Root.ActualSize;
            AppWindow.Resize(target);
            // Never apply a second correction to new HWND bounds using stale XAML measurements.
            var wait = Stopwatch.StartNew();
            while (Root.ActualSize == prior && wait.ElapsedMilliseconds < 1500)
                await Task.Delay(25);
            Root.UpdateLayout();
            App.WriteStartupDiagnostic($"Resize {pass + 1} to {width} x {height} DIP, " +
                $"presenter={AppWindow.Presenter.Kind}/{(AppWindow.Presenter as OverlappedPresenter)?.State}, " +
                $"target={target.Width}x{target.Height}px actual={AppWindow.Size.Width}x{AppWindow.Size.Height}px " +
                $"root={Root.ActualSize} after {wait.ElapsedMilliseconds}ms");
        }
        await Task.Delay(260);
        Root.UpdateLayout();
        Check(Math.Abs(Root.ActualWidth - width) < 2 && Math.Abs(Root.ActualHeight - height) < 2,
            $"client area requested {width} x {height}, measured {Root.ActualWidth:0} x {Root.ActualHeight:0}");
        App.WriteStartupDiagnostic($"Viewport {Root.ActualWidth:0} x {Root.ActualHeight:0} {Root.ActualTheme}");
    }

    private async Task CheckGlassButtonAsync(ResourceDictionary palette, FocusState? focusChange = null)
    {
        var button = WelcomeOpenButton;
        var face = FindChild<Border>(button, "Face")!;
        var template = (FrameworkElement)VisualTreeHelper.GetChild(button, 0);
        var group = VisualStateManager.GetVisualStateGroups(template).Single(g => g.Name == "CommonStates");
        var bounds = ViewBounds(button);
        var previous = FocusManager.GetFocusedElement(Root.XamlRoot) as Control;
        foreach (var (state, key) in new[] { ("Normal", "KoukeiActionFillBrush"), ("PointerOver", "KoukeiActionHoverBrush"),
                     ("Pressed", "KoukeiActionPressedBrush"), ("Disabled", "KoukeiDisabledActionBrush") })
        {
            if (state == "Disabled")
            {
                button.IsEnabled = false;
                await UntilAsync(() => group.CurrentState?.Name == state, "native disabled state");
            }
            else
            {
                // Read the forced setters in this dispatch. The next focus or pointer
                // event lets ButtonBase recompute CommonStates from the real input.
                Check(VisualStateManager.GoToState(button, state, false), $"open button enters {state}");
            }
            Root.UpdateLayout();
            Check(group.CurrentState?.Name == state, $"expected {state}, got {group.CurrentState?.Name}");
            Check(UsesColor(face.Background, palette, key), $"{state} uses {key}");
            Check(ViewBounds(button).Equals(bounds), $"{state} keeps button bounds");
            if (button.IsEnabled) CheckAccentButton(button, palette);
            else Check(UsesColor(face.BorderBrush, palette, "KoukeiQueueOutlineBrush"), "disabled button drops the glass rim");

            if (state == "Pressed" && focusChange is { } focus)
            {
                Check(button.Focus(focus), $"focus open button via {focus}");
                await UntilAsync(() => group.CurrentState?.Name is "Normal" or "PointerOver", "button resets synthetic press");
                Check(ViewBounds(button).Equals(bounds), "focus change preserves open button bounds");
            }
        }
        button.IsEnabled = true;
        await UntilAsync(() => group.CurrentState?.Name != "Disabled", "button re-enabled");
        Check(button.UseSystemFocusVisuals && button.Focus(FocusState.Keyboard) && button.FocusState == FocusState.Keyboard,
            "open button retains keyboard focus visuals after re-enabling");
        previous?.Focus(FocusState.Programmatic);
    }

    // Rasterize our own XAML only. Composition video itself is verified independently.
    internal async Task CaptureShellAsync(string name, FrameworkElement? target = null, int maxWidth = 1280)
    {
        try
        {
            target ??= Root;
            target.UpdateLayout();
            var bitmap = new RenderTargetBitmap();
            // RenderAsync applies the XamlRoot DPI scale again. Keep the PNG near one pixel per DIP.
            var scale = Math.Min(1, maxWidth / target.ActualWidth) / target.XamlRoot.RasterizationScale;
            int width = (int)Math.Round(target.ActualWidth * scale), height = (int)Math.Round(target.ActualHeight * scale);
            // An acrylic flyout can report IsOpen before the compositor presents its first frame.
            // Reject uniform BGRA frames before compositing the backdrop, including fully transparent ones.
            byte[] pixels;
            for (var attempt = 0; ; attempt++)
            {
                try { await bitmap.RenderAsync(target, width, height); }
                catch (ArgumentException ex) when (attempt < 5 && ex.HResult == unchecked((int)0x80070057) &&
                    width > 0 && height > 0 && target.IsLoaded && target.XamlRoot != null)
                {
                    // A flyout can still be replacing its composition surface after
                    // the calibration chart is removed. Use the same bounded retry
                    // as a transparent first frame, never accept a missing image.
                    App.WriteStartupDiagnostic($"Waiting for a renderable surface of {name}");
                    await Task.Delay(120);
                    bitmap = new RenderTargetBitmap();
                    continue;
                }
                var buffer = await bitmap.GetPixelsAsync();
                pixels = new byte[buffer.Length];
                using (var reader = DataReader.FromBuffer(buffer)) reader.ReadBytes(pixels);
                if (pixels.Length > 4 && !pixels.AsSpan(4).SequenceEqual(pixels.AsSpan(0, pixels.Length - 4))) break;
                if (attempt == 5) throw new InvalidOperationException($"Empty snapshot for {name}");
                App.WriteStartupDiagnostic($"Waiting for first visible frame of {name}");
                await Task.Delay(120);
            }
            // The system Mica backdrop is outside the XAML tree. Place the premultiplied snapshot on
            // the matching theme fallback without changing any brushes or visuals in the running app.
            var themes = Microsoft.UI.Xaml.Application.Current.Resources.MergedDictionaries[1].ThemeDictionaries;
            var key = new Windows.UI.ViewManagement.AccessibilitySettings().HighContrast
                ? "HighContrast" : target.ActualTheme.ToString();
            if (themes.TryGetValue(key, out var theme) && theme is ResourceDictionary palette &&
                palette.TryGetValue("KoukeiCanvasFallbackBrush", out var brush) && brush is SolidColorBrush background)
            {
                var c = background.Color;
                for (var p = 0; p < pixels.Length; p += 4)
                {
                    int a = 255 - pixels[p + 3];
                    if (a == 0) continue;
                    pixels[p] = (byte)Math.Min(255, pixels[p] + (c.B * a + 127) / 255);
                    pixels[p + 1] = (byte)Math.Min(255, pixels[p + 1] + (c.G * a + 127) / 255);
                    pixels[p + 2] = (byte)Math.Min(255, pixels[p + 2] + (c.R * a + 127) / 255);
                    pixels[p + 3] = 255;
                }
            }
            using var memory = new InMemoryRandomAccessStream();
            var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, memory);
            encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied,
                (uint)bitmap.PixelWidth, (uint)bitmap.PixelHeight, 96, 96, pixels);
            await encoder.FlushAsync();
            using var input = new DataReader(memory.GetInputStreamAt(0));
            var bytes = new byte[await input.LoadAsync((uint)memory.Size)];
            input.ReadBytes(bytes);
            var file = Path.Combine(Environment.GetEnvironmentVariable("KOUKEI_PLAYER_DATA_HOME")!, name + ".png");
            await File.WriteAllBytesAsync(file, bytes);
            App.WriteStartupDiagnostic($"Snapshot {name} {bitmap.PixelWidth} x {bitmap.PixelHeight}");
        }
        catch (Exception error) { App.WriteStartupDiagnostic($"Snapshot failed {name}", error); throw; }
    }

    private Rect ViewBounds(FrameworkElement element) =>
        element.TransformToVisual(Root).TransformBounds(new Rect(0, 0, element.ActualWidth, element.ActualHeight));

    private Rect[] HomeLayout() => new FrameworkElement[]
        { DashboardHeader, ContinueCard, ContinueArtwork, LibraryTabs, Recent, Queue, DropFootnote }
        .Where(element => element.ActualWidth > 0 && element.Visibility == Visibility.Visible)
        .Select(ViewBounds).ToArray();

    private async Task CheckEdgeAsync(ListView list, bool top)
    {
        var scroll = FindChild<ScrollViewer>(list)!;
        var index = top ? 0 : list.Items.Count - 1;
        for (var n = 0; n < 3; n++)
        {
            scroll.ChangeView(null, top ? 0 : scroll.ScrollableHeight, null, true);
            await Task.Delay(70);
            list.UpdateLayout();
        }
        var item = (ListViewItem)list.ContainerFromIndex(index);
        Check(item is not null && item.Focus(FocusState.Keyboard), $"{list.Name} row {index} reachable");
        await Task.Delay(100);
        var row = ViewBounds(item!);
        var viewport = ViewBounds(scroll);
        Check(row.Top >= viewport.Top - 2 && row.Bottom <= viewport.Bottom + 2, $"{list.Name} row {index} inside its viewport");
    }

    internal async Task CheckCornersAsync()
    {
        Check(_videoMini && _view == ShellView.Home && Queue.Items.Count > 20 && Recent.Items.Count > 20,
            "two long home lists in mini mode");
        Check(ContinueCard.Visibility == Visibility.Visible && Math.Abs(ContinueCard.ActualHeight - _testHeroHeight) < 2 &&
            ContinueArtwork.ActualWidth > ContinueArtwork.ActualHeight && ContinueDetail.Visibility == Visibility.Visible,
            "floating video leaves the full home hero intact");
        Check(MiniVideoLayer.Background is null && !VideoTileStroke.IsHitTestVisible &&
            VideoTileStroke.Visibility == Visibility.Visible && VideoFrame.CornerRadius.TopLeft == 12,
            "only the video tile accepts input in the overlay layer");
        if (!new Windows.UI.ViewManagement.AccessibilitySettings().HighContrast)
            Check(VideoTileGlass.BorderBrush is AcrylicBrush && VideoTileGlass.CornerRadius.TopLeft == 14 &&
                VideoTileGlass.BorderThickness == new Thickness(2) &&
                Math.Abs(VideoTileGlass.ActualWidth - VideoHost.ActualWidth - 4) < 1 &&
                Math.Abs(VideoTileGlass.ActualHeight - VideoHost.ActualHeight - 4) < 1,
                "two DIP acrylic rim is outside the video clip");
        var recentScroll = FindChild<ScrollViewer>(Recent)!;
        var queueScroll = FindChild<ScrollViewer>(Queue)!;
        queueScroll.ChangeView(null, 0, null, true);
        await UntilAsync(() => Queue.ContainerFromIndex(0) != null && queueScroll.VerticalOffset == 0, "first video queue row realized");
        await Task.Delay(280);
        Root.UpdateLayout();
        var artwork = FindChild<FrameworkElement>((DependencyObject)Queue.ContainerFromIndex(0), "RowArtwork")!;
        Check(artwork.ActualWidth > 0 && Math.Abs(artwork.ActualWidth / artwork.ActualHeight - 16d / 9) < 0.04,
            "video artwork retains landscape ratio");
        Check(FindChild<Controls.ArtworkPlaceholder>(artwork) is { IsVideo: true }, "video row uses video artwork");
        var home = HomeLayout();
        foreach (var corner in Enum.GetValues<MiniVideoCorner>())
        {
            var offsets = (recentScroll.VerticalOffset, queueScroll.VerticalOffset);
            SetMiniVideoCorner(corner);
            await Task.Delay(270);
            Root.UpdateLayout();
            var left = corner is MiniVideoCorner.TopLeft or MiniVideoCorner.BottomLeft;
            var top = corner is MiniVideoCorner.TopLeft or MiniVideoCorner.TopRight;
            var tile = ViewBounds(VideoHost);
            Check((left ? tile.Left < 60 : Root.ActualWidth - tile.Right < 60) &&
                  (top ? tile.Top < 130 : Root.ActualHeight - tile.Bottom < 60), "anchored " + corner);
            var moved = HomeLayout();
            Check(home.SequenceEqual(moved),
                $"floating {corner} keeps home bounds {string.Join(" | ", home)} -> {string.Join(" | ", moved)}");
            var currentOffsets = (recentScroll.VerticalOffset, queueScroll.VerticalOffset);
            Check(offsets == currentOffsets, $"floating {corner} keeps scroll positions {offsets} -> {currentOffsets}");
            if (top)
                Check(tile.Bottom > ViewBounds(ContinueCard).Top && tile.Top < ViewBounds(ContinueCard).Bottom,
                    $"floating {corner} overlays the existing hero");
            await CheckEdgeAsync(left ? Recent : Queue, top);
            if (corner == MiniVideoCorner.TopRight) await CaptureShellAsync("mini-" + corner);
        }
        foreach (var (width, height) in new[] { (480, 520), (760, 620) })
        {
            await SetTestSizeAsync(width, height);
            LibraryTabs.SelectedItem = QueueTab;
            await Task.Delay(180);
            var narrow = HomeLayout();
            foreach (var corner in Enum.GetValues<MiniVideoCorner>())
            {
                SetMiniVideoCorner(corner);
                await Task.Delay(180);
                var top = corner is MiniVideoCorner.TopLeft or MiniVideoCorner.TopRight;
                Check(DropFootnote.Visibility == Visibility.Visible && narrow.SequenceEqual(HomeLayout()),
                    $"floating {corner} keeps tabs and lists fixed at {width}");
                if (corner == MiniVideoCorner.TopRight)
                {
                    var before = ViewBounds(VideoHost);
                    BeginMiniVideoResize(MiniVideoResizeEdges.Left);
                    UpdateMiniVideoResize(-72, 0);
                    await Task.Delay(160);
                    var resized = ViewBounds(VideoHost);
                    Check(resized.Width > before.Width && Math.Abs(resized.Right - before.Right) < 2 &&
                          Math.Abs(resized.Top - before.Top) < 2, $"edge resize stays anchored at {width}");
                    Check(narrow.SequenceEqual(HomeLayout()), $"edge resize leaves tabs and list bounds unchanged at {width}");
                    CompleteMiniVideoResize(canceled: true);
                    await Task.Delay(190);
                    Check(Math.Abs(ViewBounds(VideoHost).Width - before.Width) < 2, $"resize cancels cleanly at {width}");
                }
                var initial = ViewBounds(Queue);
                await CheckEdgeAsync(Queue, top);
                var settled = ViewBounds(Queue);
                Check(Math.Abs(settled.Top - initial.Top) < 2 && Math.Abs(settled.Height - initial.Height) < 2,
                    $"stable viewport at {width} {corner}");
                if (corner is MiniVideoCorner.TopRight or MiniVideoCorner.BottomLeft)
                    await CaptureShellAsync($"mini-{width}-{corner}");
            }
        }
        ShowSettings();
        await Task.Delay(400);
        var page = (Pages.SettingsPage)SettingsFrame.Content;
        await page.VisitAsync("InputPage");
        var end = FindChild<Button>(page, "ShortcutReset")!;
        var scroll = FindChild<ScrollViewer>(page, "SettingsScroll")!;
        scroll.ChangeView(null, scroll.ScrollableHeight, null, true);
        await Task.Delay(250);
        Check(end.Focus(FocusState.Keyboard), "settings final action focus");
        await Task.Delay(150);
        var settings = ViewBounds(SettingsFrame);
        var offset = scroll.VerticalOffset;
        SetMiniVideoCorner(MiniVideoCorner.TopLeft);
        await Task.Delay(180);
        Check(settings.Equals(ViewBounds(MiniVideoLayer)) && settings.Equals(ViewBounds(SettingsFrame)) &&
            offset == scroll.VerticalOffset && end.FocusState == FocusState.Keyboard,
            "settings occupies the whole content layer and keeps scroll and focus beneath the tile");
        await CaptureShellAsync("settings-mini");
        await page.VerifySettingsRecoveryAsync(this);
        ReturnFromSettings();
        await SetTestSizeAsync(1280, 800);
    }

    internal async Task CheckRestoreAsync()
    {
        await Task.Delay(320);
        Check(!_videoMini && _view == ShellView.Home && VideoHost.Visibility == Visibility.Collapsed,
            "returned to home with tile removed");
        var r = ViewBounds(Recent);
        var q = ViewBounds(Queue);
        Check(Math.Abs(r.Top - q.Top) < 2 && Math.Abs(r.Bottom - q.Bottom) < 2 && q.Height > 140 &&
            VideoTileStroke.Visibility == Visibility.Collapsed && Math.Abs(ContinueCard.ActualHeight - _testHeroHeight) < 2,
            "closing the floating layer keeps the hero and aligned home lists");
    }
}

public sealed partial class VideoPlayerView
{
    internal async Task CheckResumeSubtitleAsync(bool select)
    {
        var subtitle = (await _player.GetTracksAsync()).Single(t => t.Type == VideoTrackType.Subtitle);
        if (select)
            await _playbackCoordinator.ChooseTrackAsync(_player.SessionId, VideoTrackType.Subtitle, subtitle, null);
        else
            Check(subtitle.IsSelected, "remembered subtitle selected on reopen");
    }

    internal async Task WinUIRegressionVideoAsync()
    {
        await _player.SetPausedAsync(true);
        ApplyPlaybackState(await _player.GetPlaybackStateAsync());
        await UntilAsync(() => _playbackState.IsPaused && _swapChainReference != null, "paused D3D11 output");
        Check(_swapChainReference is { IsClosed: false, IsInvalid: false }, "D3D11 swap chain acquired");
        if (MotionHelper.AnimationsEnabled)
        {
            Check(PauseOverlayVisual.Visibility == Visibility.Visible, "brief pause badge visible");
            var overlay = (FrameworkElement)PauseOverlayVisual;
            Check(PauseOverlay.Background is null &&
                  (overlay is not Panel panel || panel.Background is null || panel.ActualWidth < RootPanel.ActualWidth),
                "pause does not dim the whole picture");
        }
        await UntilAsync(() => PauseOverlayVisual.Visibility == Visibility.Collapsed, "pause badge hidden", 2200);
        ApplyPlaybackState(await _player.GetPlaybackStateAsync());
        Check(_playbackState.IsPaused && PauseOverlayVisual.Visibility == Visibility.Collapsed, "repeated paused snapshot remains unobstructed");

        var preview = Path.Combine(Environment.GetEnvironmentVariable("KOUKEI_PLAYER_DATA_HOME")!, "preview.png");
        ShowScreenshotSaved(preview);
        Check(ScreenshotFeedbackBar.IsOpen && ScreenshotFeedbackBar.Severity == InfoBarSeverity.Success &&
              ScreenshotFeedbackBar.ActionButton == OpenScreenshotButton && !PlaybackErrorBar.IsOpen &&
              AutomationProperties.GetLiveSetting(ScreenshotFeedbackBar) == AutomationLiveSetting.Polite &&
              !string.IsNullOrWhiteSpace(ScreenshotFeedbackBar.Title), "capture success has its own action and announcement");
        await Task.Delay(200);
        await Host.CaptureShellAsync("video-success", ScreenshotFeedbackBar);
        var savedTitle = ScreenshotFeedbackBar.Title;
        var openButton = ScreenshotFeedbackBar.ActionButton;
        ShowCommandFailure("command test");
        Check(!ScreenshotFeedbackBar.IsOpen && PlaybackErrorBar.IsOpen && PlaybackErrorBar.Severity == InfoBarSeverity.Error &&
              PlaybackErrorBar.Message == "command test" && PlaybackErrorBar.ActionButton == null &&
              PlaybackErrorBar.Title != savedTitle, "command error never inherits capture action");
        ShowPlaybackFailure("playback test");
        Check(PlaybackErrorBar.IsOpen && PlaybackErrorBar.Message == "playback test" &&
              PlaybackErrorBar.ActionButton == RetryPlaybackButton && !ReferenceEquals(openButton, PlaybackErrorBar.ActionButton) &&
              AutomationProperties.GetLiveSetting(PlaybackErrorBar) == AutomationLiveSetting.Assertive,
            "playback error provides retry");
        ShowCommandFailure("second command test");
        Check(PlaybackErrorBar.ActionButton == null, "subsequent command does not inherit retry");
        PlaybackErrorBar.IsOpen = false;

        await VerifyCinemaAsync();
        await VerifyVideoQueueAsync();
        await Task.Delay(300);
        var lease = _swapChainReference!;
        await EnterMiniModeAsync();
        await Task.Delay(360);
        Check(_isMiniMode && ElementCompositionPreview.GetElementChildVisual(MiniVideoSurface) is SpriteVisual
              { Clip: RectangleClip clip, Brush: CompositionSurfaceBrush { Surface: not null } } &&
              clip.TopLeftRadius.X == 12 && clip.BottomRightRadius.X == 12, "rounded mini picture");
        Check(GetMiniResizeEdges(new Point(80, 64)) == MiniVideoResizeEdges.None, "picture body is not a drag handle");
        await VerifyCompactTileAsync();
        await Host.CheckCornersAsync();
        AttachToHost();
        await Task.Delay(260);
        Check(!_isMiniMode && _swapChainReference == lease && !lease.IsClosed, "same lease restored to full player");
        Check(_playerChromeTimer.IsRunning, "hide timer restarts on return from mini mode");
        await VerifyVideoOptionsAsync();
        await EnterMiniModeAsync();
        await Task.Delay(300);
        await CloseWithAnimationAsync();
        Check(lease.IsClosed && _swapChainReference == null && _isClosed, "clean close from mini");
        await Host.CheckRestoreAsync();
    }

    private async Task VerifyVideoOptionsAsync()
    {
        Check(ReferenceEquals(PlayerMoreFlyout, PlayerMoreButton.Flyout) &&
            new[] { MoreTracksGroup, MorePlaybackGroup, MoreWindowGroup }.All(group =>
                PlayerMoreFlyout.Items.Contains(group) && !string.IsNullOrWhiteSpace(group.Text) && group.Items.Count > 0) &&
            MorePlaybackGroup.Items.Contains(MoreSpeedItem),
            "video menu has named tracks, playback and window groups");
        PrepareVideoTools();
        Check(AspectMenu.Items.Count == 5 && !string.IsNullOrEmpty(JumpTimeItem.Text) &&
              FrameForwardItem.IsEnabled == (_playbackState.IsPaused && CanSeekCurrentMedia()),
            "video navigation, frame stepping and aspect choices reflect playback");
        var originalSpeed = _playbackState.Speed;
        foreach (var speed in new[] { 0.75, 1.25 })
        {
            await _player.SetSpeedAsync(speed);
            ApplyPlaybackState(await _player.GetPlaybackStateAsync());
            var expected = $"{speed:0.00}×";
            Check(SpeedText.Text == expected && MoreSpeedItem.Text.Contains(expected),
                $"video toolbar and grouped command agree on {expected}");
            ShowSpeedMenu(PlayerMoreButton);
            await UntilAsync(() => _openPlayerFlyouts.OfType<MenuFlyout>().Any(), "speed menu opened");
            var menu = _openPlayerFlyouts.OfType<MenuFlyout>().Single();
            Check(menu.Items.OfType<ToggleMenuFlyoutItem>().Single(item => item.IsChecked).Text == expected,
                $"speed picker preserves {expected} precision");
            if (speed == 1.25)
            {
                var selected = menu.Items.OfType<ToggleMenuFlyoutItem>().Single(item => item.IsChecked);
                await UntilAsync(() => selected.ActualWidth > 0, "speed menu laid out");
                var presenter = FindPresenter<MenuFlyoutPresenter>(selected);
                CheckFloatingGlass(presenter.Background, presenter.BorderBrush, "video speed menu");
                Check(presenter.ActualTheme == ElementTheme.Dark &&
                      presenter.FontFamily.Source.Contains("HarmonyOS_SansSC_Regular.ttf"), "speed menu uses the dark video style");
            }
            menu.Hide();
            await UntilAsync(() => !HasOpenPlayerFlyout, "speed menu closed");
        }
        await _player.SetSpeedAsync(originalSpeed);
        await Host.SetTestSizeAsync(480, 380);
        NotifyPlayerInteraction();
        Check(PlayerMoreButton.Focus(FocusState.Keyboard), "open video options from keyboard focused menu trigger");
        ShowVideoOptions();
        await UntilAsync(() => _openPlayerFlyouts.Contains(VideoOptionsFlyout) &&
            VideoOptionsScroll.ScrollableHeight > 0 && !ControlBar.IsHitTestVisible, "short video settings flyout loaded");
        await VideoOptions.VerifyContextAsync(active: true);
        Check(VideoOptionsFlyout.Placement == FlyoutPlacementMode.BottomEdgeAlignedRight &&
            VideoOptionsContent.ActualWidth <= RootPanel.ActualWidth && VideoOptionsContent.ActualHeight < RootPanel.ActualHeight * .8 &&
            !string.IsNullOrWhiteSpace(AutomationProperties.GetName(VideoOptionsCloseButton)),
            "edge flyout exposes decoder and synchronization while keeping subtitle space");
        if (MotionHelper.AnimationsEnabled) await Task.Delay(240);
        await Host.CaptureShellAsync("video-sync", VideoOptionsContent);
        VideoOptionsScroll.ChangeView(null, VideoOptionsScroll.ScrollableHeight, null, true);
        await UntilAsync(() => VideoOptionsScroll.VerticalOffset > 0, "video options scroll to decoder");
        await Host.CaptureShellAsync("video-decoder", VideoOptionsContent);
        Check(VideoOptionsCloseButton.Focus(FocusState.Keyboard), "video options close button accepts keyboard focus");
        VideoOptionsCloseButton_Click(VideoOptionsCloseButton, null!);
        await Task.Delay(250);
        var focus = FocusManager.GetFocusedElement(XamlRoot) as FrameworkElement;
        App.WriteStartupDiagnostic($"Video options closed open={HasOpenPlayerFlyout} bar={ControlBar.IsHitTestVisible} focus={focus?.Name} type={focus?.GetType().Name} trigger={PlayerMoreButton.FocusState}");
        await UntilAsync(() => !HasOpenPlayerFlyout && ControlBar.IsHitTestVisible &&
            ReferenceEquals(FocusManager.GetFocusedElement(XamlRoot), PlayerMoreButton), "video options restored focus to more");
        Check(_playbackState.IsPaused && !_isMiniMode && !_isClosed, "leaving video settings preserves the paused session");
        await Host.SetTestSizeAsync(1280, 800);
        ShowVideoOptions();
        await UntilAsync(() => _openPlayerFlyouts.Contains(VideoOptionsFlyout) &&
            VideoOptionsScroll.VerticalOffset < 1 && !ControlBar.IsHitTestVisible, "reopening resets flyout scroll");
        if (MotionHelper.AnimationsEnabled) await Task.Delay(240);
        await Host.CaptureShellAsync("video-options", VideoOptionsContent);
        VideoOptionsFlyout.Hide();
        await UntilAsync(() => !HasOpenPlayerFlyout && ControlBar.IsHitTestVisible &&
            ReferenceEquals(FocusManager.GetFocusedElement(XamlRoot), PlayerMoreButton), "normal video options restore focus");
        Check(_playbackState.IsPaused && !_isMiniMode, "reopened video options return to the same paused session");
    }

    private async Task VerifyCompactTileAsync()
    {
        var original = (Width, Height);
        var paused = _playbackState;
        var failed = paused with { Status = VideoPlaybackStatus.Failed, ErrorMessage = "Mini playback test" };

        void SizeTile(double width, double height, bool strip)
        {
            Width = width;
            Height = height;
            UpdateLayout();
            UpdateMiniLayout(strip);
            UpdateLayout();
        }

        Rect Bounds(FrameworkElement element) => element.TransformToVisual(RootPanel)
            .TransformBounds(new Rect(0, 0, element.ActualWidth, element.ActualHeight));

        bool Fits(Button button)
        {
            var rect = Bounds(button);
            return IsMiniFocusTargetVisible(button) && button.IsEnabled && rect.Width > 0 && rect.Height > 0 &&
                rect.X >= -1 && rect.Y >= -1 && rect.Right <= RootPanel.ActualWidth + 1 &&
                rect.Bottom <= RootPanel.ActualHeight + 1 && !string.IsNullOrWhiteSpace(AutomationProperties.GetName(button));
        }

        try
        {
            SizeTile(352, 198, false);
            var palette = ThemeHelper.Palette(ElementTheme.Dark);
            var playBounds = Bounds(MiniPlayPauseButton);
            var seekBounds = Bounds(MiniSeekBar);
            Check(_miniLayoutMode == MiniLayout.Full && Fits(MiniVolumeButton) &&
                MiniBottomChrome.BorderThickness == new Thickness(0) &&
                MiniBottomChrome.CornerRadius == new CornerRadius(0) &&
                UsesColor(MiniBottomChrome.Background, palette, "KoukeiVideoTitleSurfaceBrush") &&
                MiniBottomFade.Visibility == Visibility.Visible && !MiniBottomFade.IsHitTestVisible &&
                Math.Abs(MiniBottomFade.ActualWidth - RootPanel.ActualWidth) < 1 &&
                Math.Abs(Bounds(MiniBottomFade).Bottom - RootPanel.ActualHeight) < 1 &&
                Bounds(MiniBottomFade).Top > RootPanel.ActualHeight / 2 &&
                playBounds.Y > RootPanel.ActualHeight / 2 && playBounds.Right <= seekBounds.X &&
                Math.Abs(playBounds.Y - seekBounds.Y) < 1 && Math.Abs(playBounds.Y - Bounds(MiniMoreButton).Y) < 1,
                "mini transport spans the bottom edge without an inset frame");
            if (!new Windows.UI.ViewManagement.AccessibilitySettings().HighContrast)
                Check(MiniBottomChrome.Background is SolidColorBrush { Color.A: 0 } &&
                    MiniBottomFade.Background is LinearGradientBrush fade &&
                    fade.GradientStops.First().Color.A > 0 && fade.GradientStops.Last().Color.A == 0,
                    "mini controls float over a local fade with no solid plate");
            // Resizing can place a button under the pointer. Set the state before sampling its face.
            var buttons = new[] { MiniPlayPauseButton, MiniExpandButton, MiniCloseButton, MiniVolumeButton, MiniMoreButton };
            foreach (var button in buttons)
                Check(VisualStateManager.GoToState(button, "Normal", false), $"{button.Name} enters Normal");
            await Task.Delay(160);
            foreach (var button in buttons)
            {
                var face = FindChild<Border>(button, "Face")!;
                Check(Fits(button) && button.ActualWidth == 40 && button.ActualHeight == 40 &&
                    face.Opacity == 1 && (button == MiniPlayPauseButton
                        ? UsesColor(face.Background, palette, "KoukeiPlaybackFillBrush")
                        : face.Background is SolidColorBrush { Color.A: 0 } &&
                          FindChild<Border>(button, "GlassEdge")?.Visibility == Visibility.Collapsed),
                    $"{button.Name} uses the standard video button face and a 40 DIP target");
            }
            CheckAccentButton(MiniPlayPauseButton, palette);
            await Host.CaptureShellAsync("mini-standard", RootPanel);
            var playFace = FindChild<Border>(MiniPlayPauseButton, "Face")!;
            foreach (var (state, key) in new[] { ("PointerOver", "KoukeiPlaybackHoverBrush"), ("Pressed", "KoukeiPlaybackPressedBrush") })
            {
                Check(VisualStateManager.GoToState(MiniPlayPauseButton, state, false), $"mini play enters {state}");
                await Task.Delay(160);
                CheckAccentButton(MiniPlayPauseButton, palette);
                Check(UsesColor(playFace.Background, palette, key) && Bounds(MiniPlayPauseButton).Equals(playBounds),
                    $"mini play keeps its position during {state}");
                await Host.CaptureShellAsync("mini-" + state, RootPanel);
            }
            VisualStateManager.GoToState(MiniPlayPauseButton, "Normal", false);
            var volumeFace = FindChild<Border>(MiniVolumeButton, "Face")!;
            foreach (var (state, key) in new[] { ("PointerOver", "KoukeiControlHoverBrush"), ("Pressed", "KoukeiControlPressedBrush") })
            {
                VisualStateManager.GoToState(MiniVolumeButton, state, false);
                await Task.Delay(160);
                Check(UsesColor(volumeFace.Background, palette, key), $"mini volume uses shared {state} feedback");
            }
            VisualStateManager.GoToState(MiniVolumeButton, "Normal", false);
            await Task.Delay(160);
            Check(volumeFace.Background is SolidColorBrush { Color.A: 0 }, "mini volume returns to transparent");

            // Exercise long media without seeking the short playback fixture.
            var sample = paused with { Duration = 8100, Position = 3056, IsPaused = false, Status = VideoPlaybackStatus.Playing };
            RevealMiniControls();
            ApplyPlaybackState(sample);
            UpdateLayout();
            Check(MiniTimeText.Text == "50:56" && MiniDurationText.Text == "2:15:00" &&
                AutomationProperties.GetName(MiniTimeText) == "50:56 / 2:15:00" && Fits(MiniVolumeButton),
                "mini clocks flank the timeline with one accessible time description");
            await Host.CaptureShellAsync("mini-transport", RootPanel);
            var matte = (Grid)RootPanel.Children[0];
            var normal = matte.Background;
            try
            {
                matte.Background = new SolidColorBrush(Microsoft.UI.Colors.White);
                await Host.CaptureShellAsync("mini-bright", RootPanel);
            }
            finally { matte.Background = normal; }

            UpdateMiniTime(3599, sample.Duration);
            UpdateLayout();
            var beforeHour = Bounds(MiniSeekBar);
            UpdateMiniTime(3600, sample.Duration);
            UpdateLayout();
            Check(MiniTimeText.Text == "1:00:00" && Math.Abs(Bounds(MiniSeekBar).X - beforeHour.X) < 1 &&
                Math.Abs(MiniSeekBar.ActualWidth - beforeHour.Width) < 1, "mini timeline stays fixed across an hour");
            Check(MiniVolumeButton.Focus(FocusState.Keyboard), "focus mini volume before reducing width");
            UpdateMiniTime(3600, 36000);
            SizeTile(280, 180, false);
            Check(MiniVolumeButton.Visibility == Visibility.Collapsed && MiniMoreButton.FocusState == FocusState.Keyboard &&
                MiniSeekBar.ActualWidth >= 40 && Fits(MiniMoreButton), "long clocks move volume focus into More and preserve seek width");

            ApplyPlaybackState(paused);
            Check(MiniPlayPauseButton.Focus(FocusState.Keyboard), "focus mini transport before changing layout");
            SizeTile(120, 90, false);
            Check(Fits(MiniPlayPauseButton) && Fits(MiniMoreButton) && MiniSeekBar.ActualWidth >= 40 &&
                Bounds(MiniTopChrome).Bottom <= Bounds(MiniBottomChrome).Y + 1,
                "minimum picture preserves separate top controls and 40 DIP targets");
            await Host.CaptureShellAsync("mini-minimum", RootPanel);
            SizeTile(160, 48, true);
            Check(_miniLayoutMode == MiniLayout.Strip && MiniBottomFade.Visibility == Visibility.Collapsed &&
                MiniStripBackground.Visibility == Visibility.Visible &&
                MiniStripBackground.BorderThickness == new Thickness(0) &&
                MiniStripBackground.Background is SolidColorBrush { Color.A: 255 } &&
                UsesColor(MiniStripBackground.Background, palette, "KoukeiMiniVideoControlBarBrush") &&
                Fits(MiniPlayPauseButton) && Fits(MiniMoreButton) &&
                MiniSeekBar.ActualWidth >= 40, "mini strip keeps the opaque background and a usable timeline");
            await Host.CaptureShellAsync("mini-strip", RootPanel);
            SizeTile(352, 147, false);
            Check(_miniLayoutMode == MiniLayout.Compact && Math.Abs(RootPanel.ActualWidth - 352) < 1 &&
                Math.Abs(RootPanel.ActualHeight - 147) < 1 && MiniControls.IsHitTestVisible &&
                new[] { MiniPlayPauseButton, MiniExpandButton, MiniCloseButton, MiniMoreButton }.All(Fits),
                "compact 352 x 147 picture keeps four named actions in bounds");
            Check(MiniPlayPauseButton.FocusState == FocusState.Keyboard, "mini transport keeps focus after resizing");
            CheckAccentButton(MiniPlayPauseButton, palette);
            Check(MiniPlayPauseButton.ActualWidth == 40 && MiniPlayPauseButton.ActualHeight == 40 &&
                  MiniTitleText.FontSize == 13 && MiniTitleText.FontFamily.Source.Contains("HarmonyOS_SansSC_Medium.ttf") &&
                  MiniTimeText.FontSize == 12, "mini video keeps its title, clock and standard play button after resizing");
            var play = AutomationProperties.GetName(MiniPlayPauseButton);
            var glyph = MiniPlayPauseIcon.Glyph;
            await Host.CaptureShellAsync("mini-compact", RootPanel);
            ApplyPlaybackState(failed);
            UpdateLayout();
            Check(MiniMenuRetry.Visibility == Visibility.Visible && MiniMenuPlayPause.Visibility == Visibility.Collapsed &&
                Fits(MiniPlayPauseButton) && MiniPlayPauseIcon.Glyph != glyph &&
                AutomationProperties.GetName(MiniPlayPauseButton) == MiniMenuRetry.Text &&
                Equals(ToolTipService.GetToolTip(MiniPlayPauseButton),
                    string.Format(_resourceLoader.GetString("ShortcutHint"), MiniMenuRetry.Text, _shortcuts[ShortcutAction.PlayPause])) &&
                !string.IsNullOrWhiteSpace(MiniStatusText.Text) && MiniStatusText.Visibility == Visibility.Visible &&
                AutomationProperties.GetItemStatus(MiniPlayPauseButton) == MiniStatusText.Text &&
                AutomationProperties.GetLiveSetting(MiniStatusText) == AutomationLiveSetting.Assertive,
                "failed mini playback offers retry on both surfaces with a live failure status");
            await Host.CaptureShellAsync("mini-retry", RootPanel);
            SizeTile(96, 48, true);
            ApplyPlaybackState(failed);
            Check(_miniLayoutMode == MiniLayout.Menu && Fits(MiniMoreButton) &&
                MiniMoreButton.FocusState == FocusState.Keyboard && !IsMiniFocusTargetVisible(MiniPlayPauseButton) &&
                MiniMenuRetry.Visibility == Visibility.Visible && AutomationProperties.GetItemStatus(MiniMoreButton) == MiniStatusText.Text,
                "96 x 48 menu fallback inherits keyboard focus and retains retry");
            Check(Math.Abs(Bounds(MiniMoreButton).X + MiniMoreButton.ActualWidth / 2 - RootPanel.ActualWidth / 2) < 1,
                "mini menu fallback is centered");
            await Host.CaptureShellAsync("mini-menu", RootPanel);
            ApplyPlaybackState(paused);
            SizeTile(352, 147, false);
            Check(MiniMenuRetry.Visibility == Visibility.Collapsed && MiniStatusText.Visibility == Visibility.Collapsed &&
                AutomationProperties.GetName(MiniPlayPauseButton) == play && MiniPlayPauseIcon.Glyph == glyph &&
                MiniMoreButton.FocusState == FocusState.Keyboard, "mini recovery restores transport while keeping focus visible");
        }
        finally
        {
            ApplyPlaybackState(paused);
            SizeTile(original.Width, original.Height, false);
        }
    }

    private async Task VerifyVideoVolumeAsync()
    {
        ShowVolumeFlyout();
        await UntilAsync(() => VolumeFlyout.IsOpen && VolumeSlider.ActualHeight > 0, "video volume opened");
        Check(!_playerChromeTimer.IsRunning, "open volume flyout stops the hide timer");
        var presenter = FindPresenter<FlyoutPresenter>(VolumeSlider);
        var saved = VolumeValueText.Text;
        try
        {
            Check(presenter.ActualTheme == ElementTheme.Dark && VolumeSlider.ActualWidth >= 40 &&
                  VolumeValueText.FontSize == 13, "volume slider and clock match the dark transport");
            await Task.Delay(230);
            await Host.CaptureShellAsync("video-volume", (Grid)VolumeFlyout.Content);
            VolumeValueText.Text = "100%";
            VolumeValueText.FontSize *= 1.5;
            presenter.UpdateLayout();
            Check(!VolumeValueText.IsTextTrimmed && VolumeValueText.ActualWidth > 40 &&
                  VolumeValueText.ActualWidth <= presenter.ActualWidth, "150% volume label fits at 100 percent");
            await Host.CaptureShellAsync("video-volume-150", (Grid)VolumeFlyout.Content);
        }
        finally
        {
            VolumeValueText.ClearValue(TextBlock.FontSizeProperty);
            VolumeValueText.Text = saved;
            VolumeFlyout.Hide();
        }
        await UntilAsync(() => !HasOpenPlayerFlyout, "video volume closed");
    }

    private async Task CheckSkipArcsAsync()
    {
        // Sample the whole strip so shared geometries and transforms render as they do together on screen.
        var bitmap = new RenderTargetBitmap();
        await bitmap.RenderAsync(CenterPlaybackControls);
        var buffer = await bitmap.GetPixelsAsync();
        var pixels = new byte[buffer.Length];
        using (var reader = DataReader.FromBuffer(buffer)) reader.ReadBytes(pixels);
        double scale = bitmap.PixelWidth / CenterPlaybackControls.ActualWidth;
        foreach (var button in new[] { RewindButton, ForwardButton })
        {
            var icon = (Grid)button.Content;
            var x = icon.TransformToVisual(CenterPlaybackControls).TransformPoint(new Point()).X;
            int left = (int)Math.Round(x * scale), width = (int)Math.Round(icon.ActualWidth * scale);
            bool HasStroke(int col)
            {
                for (var y = 0; y < bitmap.PixelHeight; y++)
                    if (pixels[4 * (y * bitmap.PixelWidth + col) + 3] > 60) return true;
                return false;
            }
            int side = width / 5;
            Check(Enumerable.Range(left, side).Any(HasStroke) && Enumerable.Range(left + width - side, side).Any(HasStroke),
                $"{button.Name} draws both sides of its arc around the seconds");
        }
    }

    private async Task VerifyCinemaAsync()
    {
        SetPlayerChromeVisible(true);
        Check(PlaybackSeekBar.Focus(FocusState.Pointer), "pointer focuses the timeline");
        // The pointer leaves after a click, but WinUI keeps focus on the timeline.
        ControlBar_PointerExited(ControlBar, null!);
        Check(_playerChromeTimer.IsRunning, "pointer exit restarts the hide timer");
        await Task.Delay(PlayerChromeAutoHideDelay + TimeSpan.FromMilliseconds(500));
        Check(!_isPlayerChromeVisible && !ControlBar.IsHitTestVisible && !TitleBarChrome.IsHitTestVisible &&
            ControlBar.Opacity == 0 && TitleBarChrome.Opacity == 0, "idle video hides pointer-focused transport and title");
        Check(!IsControlBarInputSource(FocusManager.GetFocusedElement(XamlRoot)), "idle video returns focus to the canvas");
        SetPlayerChromeVisible(true);
        await Task.Delay(240);
        Check(RootPanel.ActualTheme == ElementTheme.Dark && ControlBar.Background is SolidColorBrush,
            "video stage has its own dark controls");
        Check(FindChild<Image>(AudioFallbackPanel) is { Width: 56, Height: 56 } logo && IsBrandIcon(logo.Source, size: 56, dark: true),
            "video fallback uses the full 56 DIP sunset icon");
        var palette = ThemeHelper.Palette(ElementTheme.Dark);
        Check(new[] { ControlBar, PauseOverlayVisual, SeekPreviewPopup }.All(panel =>
              UsesColor(panel.Background, palette, "KoukeiVideoControlBarBrush") && panel.BorderThickness == new Thickness(1)),
            "video dock, pause badge and preview share the tinted surface");
        Check(ControlBar.CornerRadius == (CornerRadius)palette["KoukeiPanelRadius"] &&
              PlayPauseButton.ActualWidth == 48 && PlayPauseButton.ActualHeight == 48 &&
              TitleBarTitleText.FontFamily.Source.Contains("HarmonyOS_SansSC_Medium.ttf") &&
              TitleBarTitleText.FontSize == 15, "video dock shape, title and 48 DIP main action");
        Check(UsesColor(FindChild<Border>(PlaybackSeekBar, "TrackBackground")?.Background, palette, "KoukeiTimelineTrackBrush"),
            "video uses the same neutral track as music");
        Check(UsesColor(PlayPauseButton.Background, palette, "KoukeiPlaybackFillBrush") &&
              UsesColor(PlayPauseButton.Foreground, palette, "KoukeiPlaybackGlyphBrush") &&
              UsesColor(MiniPlayPauseButton.Background, palette, "KoukeiPlaybackFillBrush") &&
              UsesColor(PlaybackSeekBar.ProgressBrush, palette, "KoukeiTimelineProgressBrush") &&
              UsesColor(MiniSeekBar.ProgressBrush, palette, "KoukeiTimelineProgressBrush"),
            "video play action and both timelines use the video palette");
        Check(UsesColor(PlayPauseButton.FocusVisualPrimaryBrush, palette, "KoukeiFocusBrush") &&
              UsesColor(PlaybackSeekBar.FocusVisualPrimaryBrush, palette, "KoukeiFocusBrush"),
            "video play button and timeline share the neutral keyboard focus");
        CheckAccentButton(PlayPauseButton, palette);
        Check(FindChild<Border>(PlayerMoreButton, "GlassEdge")?.Visibility == Visibility.Collapsed,
            "video utility buttons suppress decorative edges");
        Check(PlayPauseButton.Focus(FocusState.Keyboard) && HasPlayerChromeKeyboardFocus(), "video keyboard focus guards chrome");
        await Task.Delay(180);
        Check(!_playerChromeTimer.IsRunning, "keyboard focus stops the hide timer");
        CheckTimeAxis(CurrentTimeText, DurationText, PlaybackSeekBar);
        Check(PlaybackSeekBar.TrackSizeForTest == 4, "timeline rests at four DIP");
        PlaybackSeekBar.CheckHoverState();
        Check(TitleBarTitleText.Text.Length > 0 && CloseVideoButton.ActualWidth >= 40, "back and title present on video");
        var matte = (Grid)RootPanel.Children[0];
        var normal = matte.Background;
        Check(normal is SolidColorBrush { Color: { A: 255, R: 0, G: 0, B: 0 } }, "video canvas remains opaque black");
        await Host.CaptureShellAsync("video-dark", RootPanel);
        try
        {
            matte.Background = new SolidColorBrush(Microsoft.UI.Colors.White);
            await Host.CaptureShellAsync("video-bright", RootPanel);
        }
        finally { matte.Background = normal; }
        await CheckSkipArcsAsync();
        // Exercise the actual controls with an hour field and two-digit skip values without seeking the test clip.
        var paused = _playbackState;
        try
        {
            ApplyPlaybackState(paused with { Duration = 8100, Position = 3056 });
            ControlBar.UpdateLayout();
            Check(RewindStepText.Text == "60" && ForwardStepText.Text == "60" &&
                  AutomationProperties.GetName(RewindButton).Contains("60") && AutomationProperties.GetName(ForwardButton).Contains("60"),
                "both skip icons and accessible names follow long video durations");
            await Host.CaptureShellAsync("video-skip-60", CenterPlaybackControls);
            await Host.CaptureShellAsync("video-transport", ControlBar);
        }
        finally { ApplyPlaybackState(paused); }
        var face = FindChild<Border>(PlayerMoreButton, "Face")!;
        Check(face.Background is SolidColorBrush { Color.A: 0 }, "more has no idle background");
        foreach (var (state, key) in new[] { ("PointerOver", "KoukeiControlHoverBrush"), ("Pressed", "KoukeiControlPressedBrush") })
        {
            VisualStateManager.GoToState(PlayerMoreButton, state, false);
            await Task.Delay(160);
            Check(UsesColor(face.Background, palette, key), $"video tool uses shared {state} feedback");
        }
        VisualStateManager.GoToState(PlayerMoreButton, "Normal", false);
        await VerifyVideoVolumeAsync();
        SetPlayerChromeVisible(false);
        ApplyPlayerPalette();
        if (Microsoft.UI.Windowing.AppWindowTitleBar.IsCustomizationSupported())
            Check(AppWindow.TitleBar.ButtonForegroundColor?.A == 0, "theme refresh keeps hidden captions invisible");
        SetPlayerChromeVisible(true);
        await CheckTimelineFocusAsync();
        Check(PlaylistButton.Focus(FocusState.Keyboard), "focus queue before it folds");
        UpdateControlBarLayout(599 + 48, 520);
        Check(PlayerMoreButton.FocusState == FocusState.Keyboard && HasPlayerChromeKeyboardFocus(),
            "collapsed video tools transfer focus to More");
        foreach (int bar in new[] { 359, 360, 479, 480, 599, 600 })
        {
            UpdateControlBarLayout(bar + (bar >= 576 ? 48 : 24), 520);
            Check((RewindButton.Visibility == Visibility.Visible) == (bar >= 360) &&
                  (FullScreenButton.Visibility == Visibility.Visible) == (bar >= 480) &&
                  (PlaylistButton.Visibility == Visibility.Visible) == (bar >= 600),
                  $"control bar switch at width {bar}");
        }
        await Host.SetTestSizeAsync(480, 520);
        SetPlayerChromeVisible(true);
        await Task.Delay(200);
        Check(PlayPauseButton.ActualWidth > 0 && PlayerMoreButton.ActualWidth > 0 &&
              ControlBar.ActualWidth <= RootPanel.ActualWidth, "compact video main controls fit");
        await Host.CaptureShellAsync("video-compact", RootPanel);
        await Host.SetTestSizeAsync(1280, 800);
        SetPlayerChromeVisible(true);
        await Task.Delay(220);
        var lease = _swapChainReference;
        await SetFullScreenAsync(true);
        try
        {
            await UntilAsync(() => AppWindow.Presenter.Kind == Microsoft.UI.Windowing.AppWindowPresenterKind.FullScreen, "video fullscreen");
            SetPlayerChromeVisible(true);
            await Task.Delay(300);
            Check(ControlBar.ActualWidth <= ControlBar.MaxWidth && _swapChainReference == lease &&
                  FullScreenIcon.Glyph == "\uE73F", "fullscreen keeps the dock, exit icon and swap chain");
            await Host.CaptureShellAsync("video-fullscreen", RootPanel);
        }
        finally { await SetFullScreenAsync(false); }
        await UntilAsync(() => !_isFullScreen && FullScreenIcon.Glyph == "\uE740" &&
            Math.Abs(RootPanel.ActualWidth - 1280) < 2, "fullscreen restores window and icon");
    }

    private async Task VerifyVideoQueueAsync()
    {
        ShowVideoQueueFlyout(PlaylistButton);
        await UntilAsync(() => VideoPlaylistFlyout.IsOpen && VideoPlaylistList.ContainerFromIndex(2) != null,
            "video queue flyout loaded");
        Check(VideoPlaylistList.SelectionMode == ListViewSelectionMode.None && VideoPlaylistList.IsItemClickEnabled &&
              PlaybackQueue.Count > 20 && PlaybackQueue.Count(row => row.IsCurrent) == 1 && PlaybackQueue[0].IsCurrent,
            "video queue single click and exactly one current row");
        Check(ReferenceEquals(VideoQueue, PlaybackQueue) &&
              PlaybackQueue.Select(row => Guid.Parse(row.StableKey)).SequenceEqual(
                  _playbackCoordinator.PlaybackQueue.Select(entry => entry.QueueEntryId)),
            "video shows the coordinator queue in the same order without a second collection");
        var row = (DependencyObject)VideoPlaylistList.ContainerFromIndex(2);
        var menu = FindChild<Button>(row, "VideoQueueMoreButton")!;
        Check(menu != null && !string.IsNullOrWhiteSpace(AutomationProperties.GetName(menu)),
            "video queue row has named menu");
        Check(ReferenceEquals(QueueRowActions.GetPlaybackTarget(row), PlaybackQueue[2]) &&
              QueueRowActions.GetPlaybackTarget(menu!) is null, "Enter distinguishes a queue row from its menu");
        await Task.Delay(280);
        var current = VideoPlaylistList.ContainerFromIndex(0);
        var cover = FindChild<Controls.ArtworkPlaceholder>(row);
        Check(cover is { IsVideo: false } && FindChild<Controls.ArtworkPlaceholder>(current) is { IsVideo: true } &&
              cover.PlaceholderOpacity == (double)ThemeHelper.Palette(ElementTheme.Dark)["KoukeiListPlaceholderOpacity"],
            "video queue shares audio and video artwork fallbacks");
        Check(FindChild<TextBlock>(current, "VideoQueueTitle")?.FontWeight.Weight == 600 &&
              FindChild<TextBlock>(row, "VideoQueueTitle") is { FontSize: 15, FontWeight.Weight: 500, TextWrapping: TextWrapping.NoWrap } &&
              VideoPlaylistCountText.FontSize == 12, "video queue titles and count match the home queue");
        await Host.CaptureShellAsync("video-queue", PlaylistFlyoutContent);
        var initial = PlaybackQueue[0].StableKey;
        var removed = PlaybackQueue[2].StableKey;
        await RemovePlaybackQueueItemAsync(Guid.Parse(removed));
        await UntilAsync(() => PlaybackQueue.All(x => x.StableKey != removed), "removed video queue entry disappeared");
        Check(PlaybackQueue[0].StableKey == initial && PlaybackQueue[0].IsCurrent,
            "removing another queue item preserves playback");
        VideoPlaylistFlyout.Hide();
        await Task.Delay(120);
        foreach (var index in new[] { 1, 0 })
        {
            var target = PlaybackQueue[index];
            await PlaySelectedPlaybackQueueItemAsync(target);
            await _player.SetPausedAsync(true);
            await UntilAsync(() => _swapChainReference != null && _playbackState.IsPaused &&
                _playbackCoordinator.Snapshot.QueueEntryId == Guid.Parse(target.StableKey), "queued test clip starts and pauses");
            Check(!PlaybackErrorBar.IsOpen && _isAttached && !_isMiniMode && _currentMediaPath == target.FilePath,
                $"activation by shared video click/Enter handler {index}");
        }
    }
}
}

namespace Koukei.UI.Pages
{
public sealed partial class SettingsPage
{
    internal async Task CheckPreferencesAsync(MainWindow host)
    {
        await VisitAsync("PlaybackPage");
        var session = _queue.Snapshot.SessionId;
        PrefRememberSpeed.IsOn = true;
        PrefSeekSeconds.SelectedIndex = 3;
        PrefSubtitleMode.SelectedIndex = 1;
        await UntilAsync(() => _store.Current.RememberSpeed && _store.Current.SeekSeconds == 15 &&
            PrefSubtitleLanguage.IsEnabled, "settings changes persist without leaving the page");
        Check(_queue.Snapshot.SessionId == session && PrefSeekSeconds.Items.Count == 6 &&
            !string.IsNullOrWhiteSpace(AutomationProperties.GetName(PrefResumeVideo)), "playback preference names and session continuity");
        PrefResumeVideo.StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = 0 });
        await Task.Delay(420);
        await host.CaptureShellAsync("settings-playback");
        var edge = PrefRememberSpeed.TransformToVisual(this).TransformPoint(new Point(PrefRememberSpeed.ActualWidth, 0)).X;
        Check(PrefRememberSpeed.ActualWidth > 0 && edge <= ActualWidth,
            $"narrow settings leave room for switches (width={PrefRememberSpeed.ActualWidth:F1}, right={edge:F1}, page={ActualWidth:F1})");
        await VisitAsync("MusicPage");
        Check(!PrefFixedExclusiveRate.IsOn && !PrefFixedExclusiveRate.IsEnabled, "exclusive conversion requires explicit gapless opt-in");
        PrefGapless.IsOn = true;
        await UntilAsync(() => PrefFixedExclusiveRate.IsEnabled, "gapless enables exclusive conversion preference");
        PrefFixedExclusiveRate.IsOn = true;
        await UntilAsync(() => _store.Current.FixedExclusiveRate, "exclusive conversion persists");
        PrefFixedExclusiveRate.StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = 0.5 });
        await Task.Delay(320);
        Check(!string.IsNullOrWhiteSpace(AutomationProperties.GetName(PrefFixedExclusiveRate)) &&
            PrefFixedExclusiveRate.TransformToVisual(this).TransformPoint(new Point(PrefFixedExclusiveRate.ActualWidth, 0)).X <= ActualWidth,
            "narrow settings expose named exclusive conversion switch");
        await host.CaptureShellAsync("settings-gapless");
        PrefFixedExclusiveRate.IsOn = false;
        await UntilAsync(() => !_store.Current.FixedExclusiveRate, "restore native rate");
        PrefGapless.IsOn = false;
        await UntilAsync(() => !_store.Current.Gapless, "restore gapless default");
        await VisitAsync("PlaybackPage");
        PrefTimer.SelectedIndex = 1;
        await UntilAsync(() => _queue.SleepMinutes == 15, "start timed pause from settings");
        PrefTimer.SelectedIndex = 4;
        await UntilAsync(() => _queue.SleepMinutes == -1, "change timer to end of this item");
        PrefTimer.SelectedIndex = 0;
        await UntilAsync(() => _queue.SleepMinutes == 0 && _queue.Snapshot.SessionId == session,
            "cancel timer without changing the session");
        await VisitAsync("TracksPage");
        PrefAudioLanguage.StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = 0.19 });
        await Task.Delay(500);
        await host.CaptureShellAsync("settings-tracks");
        await VisitAsync("MusicPage");
        PrefLyricSize.StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = 0.19 });
        await Task.Delay(500);
        await host.CaptureShellAsync("settings-lyrics");
        PrefRememberSpeed.IsOn = false;
        PrefSeekSeconds.SelectedIndex = 0;
        PrefSubtitleMode.SelectedIndex = 0;
        await UntilAsync(() => !_store.Current.RememberSpeed && _store.Current.SeekSeconds == 0 &&
            !PrefSubtitleLanguage.IsEnabled, "playback defaults restored");
        SettingsScroll.ChangeView(null, 0, null, true);
    }

    internal async Task CheckChoicesAsync(MainWindow host)
    {
        await VisitAsync("AboutPage");
        var dark = ActualTheme == ElementTheme.Dark && !new Windows.UI.ViewManagement.AccessibilitySettings().HighContrast;
        Check(AboutCard.HeaderIcon is ImageIcon { ActualWidth: 32, ActualHeight: 32 } icon &&
              IsBrandIcon(icon.Source, size: 32, dark: dark) &&
              FindChild<Border>(AboutCard, "Details") is { ActualWidth: > 0, ActualHeight: > 0 } details &&
              details.TransformToVisual(this).TransformPoint(new Point(0, details.ActualHeight)).Y <= ActualHeight,
            "about card shows the 32 DIP themed icon and keeps the version visible");
        await host.CaptureShellAsync("settings-about");
        await VisitAsync("GeneralPage");
        var choices = new[] { SystemThemeChoice, LightThemeChoice, DarkThemeChoice };
        var palette = ThemeHelper.Palette(ActualTheme);
        Check(UsesColor(AboutCard.Background, palette, "KoukeiFrostedGlassBrush") &&
              choices.All(choice => UsesColor(choice.Background, palette, "KoukeiLightGlassBrush")),
            "settings use light controls on frosted groups");
        Check(choices.All(choice => choice.ActualWidth >= 100 &&
              choice.TransformToVisual(this).TransformPoint(new Point(choice.ActualWidth, 0)).X <= ActualWidth),
              "compact theme previews share the group width");
        var labels = new[] { SystemThemeLabel, LightThemeLabel, DarkThemeLabel };
        Check(AboutCard.Description?.ToString()?.Contains("HarmonyOS Sans SC") == true, "About credits HarmonyOS Sans SC");
        foreach (var label in labels) label.FontSize *= 1.5;
        await Task.Delay(200);
        Check(labels.All(label => label.ActualWidth > 0 && !label.IsTextTrimmed), "theme labels wrap at local 150% size");
        await host.CaptureShellAsync("settings-labels-150");
        foreach (var label in labels) label.ClearValue(TextBlock.FontSizeProperty);
        await Task.Delay(150);
    }

    internal async Task VerifySettingsRecoveryAsync(MainWindow host)
    {
        var attempts = 0;
        var error = string.Join(Environment.NewLine, Enumerable.Repeat("Test details for the unavailable file.", 24));
        await RunAsync(() => ++attempts == 1 ? Task.FromException(new IOException(error)) : Task.CompletedTask);
        await UntilAsync(() => Notice.IsOpen && NoticeViewport.ActualHeight > 0, "settings error became visible");
        var y = NoticeViewport.TransformToVisual(this).TransformPoint(new Point()).Y;
        Check(SettingsScroll.VerticalOffset > 0 && Notice.Severity == InfoBarSeverity.Error &&
            AutomationProperties.GetLiveSetting(Notice) == AutomationLiveSetting.Assertive &&
            !string.IsNullOrWhiteSpace(Notice.Title) && NoticeErrorText.Text == error && !NoticeDetails.IsExpanded &&
            NoticeRetryButton.IsEnabled && NoticeRetryButton.Focus(FocusState.Keyboard),
            "settings error stays above the scrolled body with a keyboard retry and collapsed details");
        await host.CaptureShellAsync("settings-error");
        NoticeDetails.IsExpanded = true;
        SettingsScroll.ChangeView(null, 0, null, true);
        await UntilAsync(() => SettingsScroll.VerticalOffset < 1 && NoticeViewport.ScrollableHeight > 0, "long details scroll independently");
        Check(Math.Abs(NoticeViewport.TransformToVisual(this).TransformPoint(new Point()).Y - y) < 2 &&
              SettingsScroll.ActualHeight > 0 && NoticeViewport.ActualHeight < ActualHeight / 2 + 1,
              "long settings failure stays pinned with room for content");
        NoticeRetry_Click(NoticeRetryButton, null!);
        await UntilAsync(() => attempts == 2 && !Notice.IsOpen && NoticeViewport.Visibility == Visibility.Collapsed,
            "successful settings retry dismisses the fixed error");
        Check(_retry is null, "successful settings retry clears its action");
    }
}

public sealed partial class AudioPlayerPage
{
    internal Task OpenTestAudioInfoAsync() => ShowAudioInfoAsync();

    internal async Task VerifyDsdFlyoutAsync(string conversion)
    {
        OutputFlyout.ShowAt(OutputButton);
        var control = (Controls.AudioOutputControl)((ScrollViewer)OutputFlyout.Content).Content;
        await UntilAsync(() => control.IsLoaded && control.ShowsDsd(conversion), "output flyout identifies DSD conversion");
        if (Environment.GetEnvironmentVariable("KOUKEI_DOP_CHECK") is not { Length: > 0 }) OutputFlyout.Hide();
    }

    internal async Task VerifyDopSelectionAsync(bool supported)
    {
        var control = (Controls.AudioOutputControl)((ScrollViewer)OutputFlyout.Content).Content;
        var active = supported ? string.Format(_resources.GetString("AudioOutput_DopActive"), "DSD256", 705600)
            : string.Format(_resources.GetString("AudioOutput_DsdFallback"), "DSD256", 1411200, 352800);
        await control.SelectDopAsync(active);
        await UntilAsync(() => _session.State.IsDoP == supported && SpeedButton.IsEnabled != supported &&
            VolumeButton.IsEnabled != supported && Equals(SpeedButton.Content, "DoP") == supported,
            "volume and speed controls reflect actual DSD output");
        OutputFlyout.Hide();
    }

    internal async Task VerifyOutputEntryAsync(MainWindow host, OutputFixture fixture)
    {
        await UntilAsync(() => _loaded && ActualWidth > 0, "isolated music page loaded");
        fixture.SetFailure(false);
        await UntilAsync(() => _session.Metadata != null, "simulated music metadata ready");
        fixture.SetFailure(true);
        await UntilAsync(() => PlaybackError.IsOpen && RetryButton.ActualWidth > 0, "music output failure visible");
        Check(_outputRecovery && Scaffold.IsNoticeVisible && string.IsNullOrEmpty(PlaybackError.Message) &&
            Equals(RetryButton.Content, _resources.GetString("AudioOutput_Title/Text")) &&
            RetryButton.Focus(FocusState.Keyboard), "music output failure has a keyboard-accessible device action");
        await host.CaptureShellAsync("music-output-failure", this);
        var body = (ScrollViewer)OutputFlyout.Content;
        var output = (Controls.AudioOutputControl)body.Content;
        for (var pass = 0; pass < 2; pass++)
        {
            Retry_Click(RetryButton, null!);
            await UntilAsync(() => OutputFlyout.IsOpen && !PlaybackError.IsOpen && !Scaffold.IsNoticeVisible &&
                output.IsDeviceChoiceAvailable, "output flyout replaces duplicate notice with device choice");
            Check(_session.State.Status == AudioPlaybackStatus.Failed, "output entry does not replay the failed song");
            if (pass == 0)
            {
                if (MotionHelper.AnimationsEnabled) await Task.Delay(210);
                var presenter = FindPresenter<FlyoutPresenter>(body);
                CheckFloatingGlass(presenter.Background, presenter.BorderBrush, "music output");
                await host.CaptureShellAsync("music-output-flyout", body);
                OutputFlyout.Hide();
                await UntilAsync(() => !OutputFlyout.IsOpen && PlaybackError.IsOpen && RetryButton.FocusState == FocusState.Keyboard,
                    "closing unresolved output failure returns focus to the error action");
                Check(_outputRecovery && Scaffold.IsNoticeVisible, "unresolved output failure remains actionable after close");
            }
            else
            {
                fixture.SetFailure(false);
                await UntilAsync(() => !_outputRecovery && !output.IsOutputFailureVisible && _session.State.Status == AudioPlaybackStatus.Paused,
                    "simulated device recovery clears output failure");
                OutputFlyout.Hide();
                await UntilAsync(() => !OutputFlyout.IsOpen && OutputButton.FocusState == FocusState.Keyboard,
                    "recovered device returns focus to the output button");
                Check(!PlaybackError.IsOpen && !Scaffold.IsNoticeVisible && _session.Error is null,
                    "recovered music session has no stale error or retry");
            }
        }
    }

    private Rect MusicBounds(FrameworkElement element) =>
        element.TransformToVisual(this).TransformBounds(new Rect(0, 0, element.ActualWidth, element.ActualHeight));

    internal void VerifyQuietStatus() => Check(PlaybackStatusPill.Visibility == Visibility.Collapsed &&
        AutomationProperties.GetItemStatus(PlayButton).Length > 0, "playing is quiet and still exposed to assistive technology");

    internal async Task VerifyNoLyricsAsync()
    {
        await UntilAsync(() => LyricsEmpty.Visibility == Visibility.Visible && LyricsEmptyTitle.Text.Length > 0,
            "no lyrics available");
        Check(ChooseLyricsButton.Visibility == Visibility.Visible, "missing lyrics offer a local file action");
    }

    internal async Task VerifyLyricsAsync()
    {
        await UntilAsync(() => LyricsList.Visibility == Visibility.Visible && _activeLine == 0 &&
            LyricsList.ContainerFromIndex(1) != null, "synchronized LRC sidecar on first song");
        var palette = ThemeHelper.Palette(ActualTheme);
        CheckAccentButton(PlayButton, palette);
        // Check theme aliases on realized controls in their own theme.
        var signal = FindChild<Microsoft.UI.Xaml.Shapes.Ellipse>(RepeatButton, "CheckedSignal");
        var indicator = FindChild<Microsoft.UI.Xaml.Shapes.Rectangle>(LyricsTab, "PART_SelectionVisual");
        Check(UsesColor(signal?.Fill, palette, "KoukeiAccentBrush") &&
              UsesColor(indicator?.Fill, palette, "KoukeiAccentBrush"),
            $"{ActualTheme} repeat signal and selected tab use the brand accent");
        Check(UsesColor(PlayButton.Background, palette, "KoukeiPlaybackFillBrush") &&
              UsesColor(PlayButton.Foreground, palette, "KoukeiPlaybackGlyphBrush") &&
              UsesColor(SeekBar.ProgressBrush, palette, "KoukeiTimelineProgressBrush"),
            "music play action and timeline use the current theme");
        Check(Artwork is { PlaceholderOpacity: 1, Opacity: 1 } && FindChild<Image>(Artwork) is { Opacity: 1 },
            "album art and its large placeholder retain full opacity");
        CheckFloatingGlass(DockSurface.Background, DockSurface.BorderBrush, "music transport");
        Check(LyricsList.SelectionMode == ListViewSelectionMode.None && _lines.Count(line => line.IsActive) == 1,
            "lyrics use playback indicator without persistent selection");
        var first = FindChild<TextBlock>((DependencyObject)LyricsList.ContainerFromIndex(0), "LyricText")!;
        var next = FindChild<TextBlock>((DependencyObject)LyricsList.ContainerFromIndex(1), "LyricText")!;
        CheckTimeAxis(PositionText, DurationText, SeekBar);
        Check(first.FontSize == 28 && next.FontSize == 28 &&
              first.FontFamily.Source.Contains("HarmonyOS_SansSC_Semibold.ttf") &&
              next.FontFamily.Source.Contains("HarmonyOS_SansSC_Regular.ttf"),
            $"wide lyrics use 28 DIP and distinct faces, measured {first.FontSize} and {next.FontSize}");
        var origin = MusicBounds(first).Left;
        Check(Math.Abs(MusicBounds(next).Left - origin) < 1, "lyric text starts on one axis");
        await _queue.SeekAbsoluteAsync(9);
        await UntilAsync(() => _activeLine == 1, "second synchronized lyric");
        await Task.Delay(120);
        Check(first.FontFamily.Source.Contains("HarmonyOS_SansSC_Regular.ttf") &&
              next.FontFamily.Source.Contains("HarmonyOS_SansSC_Semibold.ttf"), "lyric faces follow the active line");
        Check(_lines.Count(line => line.IsActive) == 1 && Math.Abs(MusicBounds(next).Left - origin) < 1 &&
              Math.Abs(MusicBounds(first).Left - origin) < 1, "lyric indicator movement does not shift text");
    }

    internal async Task VerifyInlineQueueAsync()
    {
        Queue_Click(QueueButton, null!);
        await UntilAsync(() => SideTabs.SelectedItem == QueueTab && QueueList.ContainerFromIndex(0) != null,
            "in-page audio queue opens");
        Check(QueueList.Items.Count == _queue.PlaybackQueue.Count && QueueList.IsItemClickEnabled &&
              QueueList.Items.Cast<AudioQueueRow>().Single(row => row.IsCurrent).QueueEntryId == _queue.Snapshot.QueueEntryId,
            "music queue covers full playlist with one matching current entry");
        for (var repeat = 0; repeat < 6; repeat++)
        {
            QueueList.ScrollIntoView(QueueList.Items[QueueList.Items.Count - 1]);
            await Task.Delay(220);
            Queue_Click(QueueButton, null!);
            await Task.Delay(180);
            var focused = FocusManager.GetFocusedElement(XamlRoot) as FrameworkElement;
            var first = QueueList.ContainerFromIndex(0) as ListViewItem;
            App.WriteStartupDiagnostic($"Bring back {repeat} focus={focused?.Name} {focused?.GetType().Name} row={first?.FocusState} {(first == null ? "none" : MusicBounds(first))} list={MusicBounds(QueueList)}");
            await UntilAsync(() => QueueList.ContainerFromIndex(0) is ListViewItem item && item.FocusState == FocusState.Keyboard &&
                MusicBounds(item).Top >= MusicBounds(QueueList).Top - 1 &&
                MusicBounds(item).Bottom <= MusicBounds(QueueList).Bottom + 1, "current audio row brought back into view");
        }
        var active = (ListViewItem)QueueList.ContainerFromIndex(0);
        CheckListArtwork(active, new Windows.UI.ViewManagement.AccessibilitySettings().HighContrast);
        var menu = FindChild<Button>(active, "QueueRowMore");
        Check(menu != null && !string.IsNullOrWhiteSpace(AutomationProperties.GetName(menu)),
            "audio queue row has named menu");
        var id = _queue.PlaybackQueue.Last().QueueEntryId;
        Check(QueueList.Items.Count > 100 && QueueList.ContainerFromIndex(QueueList.Items.Count - 1) == null,
              "long music queue keeps offscreen rows virtualized");
        var current = _queue.Snapshot.QueueEntryId;
        await RemoveQueueRowAsync(id);
        await UntilAsync(() => QueueList.Items.Cast<AudioQueueRow>().All(row => row.QueueEntryId != id), "removed music entry disappeared");
        Check(current == _queue.Snapshot.QueueEntryId && QueueList.Items.Count == _queue.PlaybackQueue.Count,
            "music queue removal keeps current song");
        _session.ToggleShuffle();
        await UntilAsync(() => QueueModeText.Visibility == Visibility.Visible && QueueModeText.Text == T("QueueShuffle") &&
            !string.IsNullOrWhiteSpace(QueueModeText.Text),
            "shuffle state described in music queue");
        _session.ToggleShuffle();
        _queue.RepeatMode = AudioRepeatMode.All;
        await UntilAsync(() => QueueModeText.Text == T("QueueRepeatAll") && !string.IsNullOrWhiteSpace(QueueModeText.Text),
            "repeat-all state described in music queue");
        _queue.RepeatMode = AudioRepeatMode.Off;
    }

    internal void ShowTestLyrics() => SideTabs.SelectedItem = LyricsTab;

    internal async Task VerifyCompactLyricsAsync()
    {
        await UntilAsync(() =>
        {
            if (_activeLine < 0 || LyricsList.ContainerFromIndex(_activeLine) is not DependencyObject container ||
                FindChild<TextBlock>(container, "LyricText") is not { } lyric) return false;
            var line = MusicBounds(lyric);
            var view = MusicBounds(LyricsList);
            return line.Height > 0 && line.Top >= view.Top - 2 && line.Bottom <= view.Bottom + 2;
        }, "current lyric is not clipped after narrowing the window", 1800);
        Check(_lines[_activeLine].IsActive, "current compact lyric fully visible and active");
    }

    internal void VerifyWideArtworkAndLyrics()
    {
        var body = MusicBounds(LyricsBody);
        var list = MusicBounds(LyricsList);
        Check(Cover.ActualWidth > 360 && Cover.ActualWidth <= 448 &&
              Math.Abs(Cover.ActualHeight - Cover.ActualWidth) < 1, "wide screen keeps a larger square cover");
        Check(list.Height < body.Height && Math.Abs((list.Top + list.Bottom - body.Top - body.Bottom) / 2) < 2,
            "short synchronized lyrics align to the centre of the available space");
    }

    internal void VerifyAudioLayout(bool wide)
    {
        var lyric = FindChild<TextBlock>((DependencyObject)LyricsList.ContainerFromIndex(_activeLine), "LyricText")!;
        Check(TrackTitle.FontSize == (wide ? 32 : 20) && PageTitle.FontSize == (wide ? 28 : 18)
              && TrackTitle.FontFamily.Source.Contains("Nunito-VF.ttf") && PageTitle.FontFamily.Source.Contains("Inter-VF.ttf")
              && lyric.FontSize == (wide && PageBody.ActualHeight >= 360 ? 28 : 20),
              $"music type responds to available space, title {TrackTitle.FontSize}, lyric {lyric.FontSize}");
        Check(_compact != wide && (Grid.GetColumn(LyricsPanel) == 1) == wide,
            wide ? "short wide music page stays in two columns" : "compact music page stacks its content");
        if (wide) Check(Cover.ActualWidth > 64 && PlaybackModes.Visibility == Visibility.Visible &&
            SpeedButton.Visibility == Visibility.Visible, "short wide music page keeps cover, modes and speed");
        var controls = new FrameworkElement[] { PreviousButton, PlayButton, NextButton, VolumeButton, MoreButton };
        Check(controls.All(control => control.ActualWidth > 0 && control.Visibility == Visibility.Visible &&
              MusicBounds(control).Left >= -1 && MusicBounds(control).Right <= ActualWidth + 1 &&
              MusicBounds(control).Bottom <= ActualHeight + 1), "primary audio controls fit in the window");
        Check(Math.Abs(MusicBounds(PlayButton).Left + PlayButton.ActualWidth / 2 - ActualWidth / 2) < 2,
            "music play button stays centred when the window resizes");
        Check(MusicBounds(NextButton).Right <= MusicBounds(VolumeButton).Left + 1,
            "audio navigation does not overlap volume");
    }
}
}

namespace Koukei.UI.Controls
{
public sealed partial class VideoPlaybackOptionsControl
{
    internal async Task VerifyContextAsync(bool active)
    {
        await UntilAsync(() => Decoder.SelectedIndex >= 0 && !string.IsNullOrWhiteSpace(ActualDecoder.Text),
            "decoder status loaded");
        Check(ShowSynchronization == active && (Synchronization.Visibility == Visibility.Visible) == active &&
            (ActualDecoder.Text == _text.GetString("VideoOptions_NoVideo")) != active,
            active ? "video session exposes timing with actual decoder" : "global settings explain that no video is playing");
        var colors = _options.Current.VideoColor;
        var preset = Array.IndexOf(PresetValues, colors.ToneMapping);
        Check(ColorSection.Visibility == Visibility.Visible && !string.IsNullOrWhiteSpace(ColorStatusText.Text) &&
            new[] { HdrMode, TonePreset, ToneMapping, HdrPeak, SubtitleWhite }.All(c => !string.IsNullOrWhiteSpace(AutomationProperties.GetName(c))) &&
            !string.IsNullOrWhiteSpace(AutomationProperties.GetName(DynamicPeak)) && DynamicPeak.IsOn == (colors.PeakDetection == "yes") &&
            HdrMode.SelectedIndex == (colors.ForceSdr ? 1 : 0) && HdrPeak.IsEnabled == !colors.ForceSdr &&
            SubtitleWhite.IsEnabled == !colors.ForceSdr && SubtitleWhite.Items.Count == SubtitleWhiteValues.Length &&
            SubtitleWhite.SelectedIndex == Array.IndexOf(SubtitleWhiteValues, colors.SubtitleWhiteNits) &&
            TonePreset.Items.Count == PresetValues.Length && TonePreset.SelectedIndex ==
                (preset >= 0 ? preset : PresetValues.Length - 1) &&
            ToneMapping.Items.Count == ToneValues.Length && ToneMapping.SelectedIndex == Math.Max(0, Array.IndexOf(ToneValues, colors.ToneMapping)) &&
            HdrPeak.Items.Count == PeakValues.Length && HdrPeak.SelectedIndex == Array.IndexOf(PeakValues, colors.PeakNits),
            active ? "video color controls reflect saved preferences" : "global HDR controls expose labels, status and preferences");
        if (active && !new Windows.UI.ViewManagement.AccessibilitySettings().HighContrast)
            Check(FindChild<Border>(ResetDelaysButton, "GlassEdge") is
                    { Visibility: Visibility.Visible, BorderBrush: LinearGradientBrush },
                "video settings flyout retains the glass edge outside playback controls");
        if (active)
            Check(AudioDelay.ActualWidth > 0 && SubtitleDelay.ActualWidth > 0 && double.IsFinite(AudioDelay.Value) &&
                double.IsFinite(SubtitleDelay.Value) && ResetDelaysButton.IsEnabled, "audio and subtitle timing fields and reset available");
    }
}

public sealed partial class AudioOutputControl
{
    internal async Task SelectDopAsync(string active)
    {
        await UntilAsync(() => IsLoaded && !_updating && !_busy && DsdSelector.IsEnabled, "exclusive DSD selector");
        DsdSelector.SelectedIndex = (int)DsdOutputMode.Auto;
        await UntilAsync(() => !_busy, "finish changing DSD output", 10000);
        Check(ShowsDsd(active) && !OutputFailure.IsOpen, $"DSD output selected · {active}");
        Check(_store.Load().DsdMode == DsdOutputMode.Auto, "persist DSD preference for selected device");
    }
    internal bool ShowsDsd(string conversion) => OutputDetails.Text.Contains("11289600 Hz") && OutputDetails.Text.Contains(conversion);
    internal bool IsDeviceChoiceAvailable => OutputFailure.IsOpen && _recovery == Recovery.ChooseDevice &&
        OutputRecoveryButton.IsEnabled && OutputRecoveryButton.ActualWidth > 0;
    internal bool IsOutputFailureVisible => OutputFailure.IsOpen;

    internal async Task VerifyRecoveryAsync(MainWindow host)
    {
        await UntilAsync(() => _lifetime != null && !_updating && !_busy, "audio output settings ready");
        var original = _output.Output;
        Check(original.Failure is null, $"active audio output before simulated errors ({original.Status}, {original.Failure?.Code} {original.Failure?.Detail})");
        foreach (var (code, mode, expected) in new[]
        {
            (AudioOutputFailureCode.DeviceUnavailable, AudioOutputMode.Shared, Recovery.ChooseDevice),
            (AudioOutputFailureCode.DoPUnavailable, AudioOutputMode.Exclusive, Recovery.Pcm),
            (AudioOutputFailureCode.SampleRateMismatch, AudioOutputMode.Exclusive, Recovery.Conversion),
            (AudioOutputFailureCode.FormatUnavailable, AudioOutputMode.Exclusive, Recovery.Shared),
            (AudioOutputFailureCode.FormatUnavailable, AudioOutputMode.Shared, Recovery.ChooseDevice),
            (AudioOutputFailureCode.TimedOut, AudioOutputMode.Shared, Recovery.Retry)
        })
        {
            var detail = $"Test output {code} / {mode}";
            Render(original with { Status = AudioOutputStatus.Failed, EffectiveMode = mode, Failure = new(code, detail) });
            OutputActionsMenu_Opening(OutputActionsMenu, null!);
            var primary = OutputRecoveryButton.Content as string;
            var alternatives = OutputActionsMenu.Items.OfType<MenuFlyoutItem>().Select(item => item.Text).ToArray();
            Check(OutputFailure.IsOpen && !string.IsNullOrWhiteSpace(OutputFailure.Title) &&
                OutputErrorText.Text == detail && !OutputFailureDetails.IsExpanded &&
                _recovery == expected && !string.IsNullOrWhiteSpace(primary) && primary == ActionText(expected) &&
                OutputRecoveryButton.IsEnabled && OutputMoreButton.Visibility == Visibility.Visible &&
                alternatives.Length > 0 && !alternatives.Contains(primary) && alternatives.All(text => !string.IsNullOrWhiteSpace(text)),
                $"audio output {code} / {mode} presents {expected} with distinct alternative actions");
            if (expected == Recovery.Conversion)
            {
                Check(alternatives.Contains(ActionText(Recovery.Shared)), "exclusive mismatch offers shared mode");
                UpdateLayout();
                await host.CaptureShellAsync("audio-output-error", this);
            }
        }

        var current = _output.OutputPreferences;
        var unsaved = current with { Mode = current.Mode == AudioOutputMode.Exclusive ? AudioOutputMode.Shared : AudioOutputMode.Exclusive };
        ShowPreferenceError(unsaved, new IOException("Test preferences unavailable"));
        Render(original);
        Check(!OutputFailure.IsOpen && PreferenceFailure.IsOpen && PreferenceRetryButton.IsEnabled,
            "device recovery keeps independent preference retry");
        Check(PreferenceErrorText.Text == "Test preferences unavailable" && !PreferenceFailureDetails.IsExpanded &&
              _unsavedPreferences == unsaved, "preference failure retains pending values and collapsed details");
        Check(ModeSelector.SelectedIndex == (int)current.Mode, "preference save failure restores output mode");
        Check(DeviceSelector.SelectedItem is AudioOutputDevice device && device.Id == current.DeviceId,
            "preference save failure restores output device");
        PreferenceFailure.IsOpen = false;
        await UntilAsync(() => _unsavedPreferences is null, "closing preference failure clears pending values");
        Check(_output.OutputPreferences == current, "output tests did not modify device preferences");
    }
}
}

namespace Koukei.UI.Controls
{
    public sealed partial class PlayerSeekBar
    {
        internal double TrackSizeForTest => TrackBackground.Height;

        internal void PreviewAtFraction(double fraction) =>
            RaisePreviewRequested(_trackStart + fraction * _trackWidth);

        internal void CheckHoverState()
        {
            _isPointerOver = true;
            UpdateEmphasis();
            Check(TrackSizeForTest == 6 && Thumb.Opacity == 1, "pointer-over state emphasizes track and thumb");
            _isPointerOver = false;
            UpdateEmphasis();
            Check(TrackSizeForTest == 4 && Thumb.Opacity == 0, "pointer exit state resets timeline");
        }
    }
}
