using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Koukei.Video;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;
using static Koukei.UI.WinUIRegression;

namespace Koukei.UI
{
    public sealed partial class MainWindow
    {
        // The fixture is a single video-only MP4 with a trailing moov. Both streams can
        // reference the same media ranges, with a distinct track id in the second tkhd.
        private static void MakeDualVideo(string path, string output)
        {
            var data = File.ReadAllBytes(path);
            var movie = data.AsSpan().IndexOf("moov"u8) - 4;
            var track = data.AsSpan().IndexOf("trak"u8) - 4;
            var length = System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(track));
            var copy = data.AsSpan(track, length).ToArray();
            var header = copy.AsSpan().IndexOf("tkhd"u8);
            System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(copy.AsSpan(header + 16), 2);
            System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(movie), data.Length - movie + copy.Length);
            File.WriteAllBytes(output, [.. data, .. copy]);
        }

        internal async Task VerifyVideoAdvancedAsync()
        {
            await UntilAsync(() => Root.ActualWidth > 0, "root ready");
            await SetTestSizeAsync(1280, 800);
            ShowSettings();
            await UntilAsync(() => SettingsFrame.Content is Pages.SettingsPage { IsLoaded: true }, "settings ready");
            var settings = (Pages.SettingsPage)SettingsFrame.Content;
            await settings.CheckAdvancedSettingsAsync(this);
            ReturnFromSettings();
            await SetTestSizeAsync(1280, 800);
            var fixtures = Path.GetDirectoryName(Environment.GetEnvironmentVariable("KOUKEI_SMOKE_VIDEO"))!;
            var folder = Environment.GetEnvironmentVariable("KOUKEI_PLAYER_DATA_HOME")!;
            Directory.CreateDirectory(Path.Combine(folder, "Subs"));
            string Episode(int number)
            {
                var title = $"Sample.S01E{number:00}";
                var file = Path.Combine(folder, title + ".mkv");
                File.Copy(Path.Combine(fixtures, "multitrack.mkv"), file);
                foreach (var tag in new[] { "chs", "chs.eng", "cht" })
                    File.Copy(Path.Combine(fixtures, "captions.srt"), Path.Combine(folder, "Subs", $"{title}.{tag}.srt"));
                return file;
            }
            var first = Episode(1);
            var second = Episode(2);
            try
            {
                await PlayLocalAsync(new[] { first });
                await UntilAsync(() => _videoView != null && _player.Snapshot.Video is { IsPaused: true }, "paused video ready");
                await _videoView!.CheckDesktopAsync(this);
                await _videoView.CheckAdvancedTracksAsync(false);
                await PlayLocalAsync(new[] { second });
                await UntilAsync(() => _videoView != null && _player.Snapshot.Video is { IsPaused: true }, "next episode ready");
                await _videoView!.CheckAdvancedTracksAsync(true);
                await PlayLocalAsync(new[] { Path.Combine(fixtures, "hdr-recovery.mkv") });
                await UntilAsync(() => _videoView != null && _player.Snapshot.Video is { IsSeekable: true, IsPaused: true }, "PQ video ready");
                await _videoView!.CheckTransformAsync();
                await _player.SetPausedAsync(true);
                var dual = Path.Combine(folder, "two-streams.mp4");
                MakeDualVideo(Path.Combine(fixtures, "black-intro.mp4"), dual);
                await PlayLocalAsync(new[] { dual });
                await UntilAsync(() => _videoView != null && _player.Snapshot.Video is { IsSeekable: true, IsPaused: true }, "two-stream MP4 ready");
                await _videoView!.CheckStreamsAsync();
            }
            finally { await VideoPlayerView.CloseCurrentAsync(); }
        }
    }

    public sealed partial class VideoPlayerView
    {
        [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "PostMessageW")]
        private static extern bool PostDesktopMessage(nint handle, uint message, nint wp, nint lp);

        internal async Task CheckDesktopAsync(MainWindow host)
        {
            var id = _player.SessionId;
            var main = (Microsoft.UI.Windowing.OverlappedPresenter)host.AppWindow.Presenter;
            var mainBounds = host.AppWindow.Size;
            await _player.SetAlwaysOnTopAsync(true);
            await UntilAsync(() => _desktopVideo != null && _desktopVideo.AppWindow.IsVisible && IsLoaded &&
                XamlRoot == _desktopVideo.Content.XamlRoot, "separate desktop video HWND");
            Check(host.AppWindow.Size.Width == mainBounds.Width && _player.SessionId == id && _playbackState.IsPaused,
                "desktop handoff retains paused video and main window size");
            main.Minimize();
            await UntilAsync(() => main.State == Microsoft.UI.Windowing.OverlappedPresenterState.Minimized && IsVideoVisible,
                "independent desktop video while main minimized");
            await host.CaptureShellAsync("desktop-video", (FrameworkElement)_desktopVideo!.Content);
            await _player.SetAlwaysOnTopAsync(false);
            await UntilAsync(() => _desktopVideo == null && IsLoaded && XamlRoot == host.Content.XamlRoot && host.IsShowingVideo(this),
                "desktop close returns the existing player");
            await Task.Delay(250);
            Check(_player.SessionId == id && _playbackState.IsPaused, "desktop round trip preserves session");
            await _player.SetAlwaysOnTopAsync(true);
            await UntilAsync(() => _desktopVideo?.AppWindow.IsVisible == true && IsLoaded, "second desktop video");
            var renderer = (MpvVideoPlaybackService)_player;
            main.Minimize();
            await UntilAsync(() => main.State == Microsoft.UI.Windowing.OverlappedPresenterState.Minimized && IsVideoVisible,
                "second desktop video independent");
            var frames = renderer.TestPresentCount;
            await _playbackCoordinator.SetPausedAsync(false, id);
            await UntilAsync(() => renderer.TestPresentCount >= frames + 4 && _playbackState.Position > .15, "live desktop video frames");
            await _playbackCoordinator.SetPausedAsync(true, id);
            await UntilAsync(() => _playbackState.IsPaused, "pause desktop video");
            Check(renderer.TestPresentCount >= frames + 4 && id == renderer.SessionId, "frame submission while main window minimized");
            Check(PostDesktopMessage(_hwnd, 0x10, 0, 0), "send native close to independent video");
            await UntilAsync(() => _desktopVideo == null && IsLoaded && host.IsShowingVideo(this), "system close returns player");
            await Task.Delay(250);
            Check(_player.SessionId == id && _playbackState.IsPaused, "native close keeps session");
        }

        internal async Task CheckStreamsAsync()
        {
            var native = (MpvVideoPlaybackService)_player;
            var id = native.SessionId;
            await PreparePictureStreamsAsync(id);
            Check(PictureStreamsMenu.Items.Count == 2 && PictureStreamsMenu.Visibility == Visibility.Visible, "two video streams available");
            var streams = await native.PictureStreamsAsync(id);
            var other = streams.Single(s => !s.Selected);
            await native.SelectPictureStreamAsync(id, other.Id);
            await Task.Delay(250);
            var selected = (await native.PictureStreamsAsync(id)).Single(s => s.Selected);
            Check(selected.Id == other.Id && id == native.SessionId && _playbackState.IsPaused, "new video stream selected in paused session");
        }

        internal async Task CheckAdvancedTracksAsync(bool next)
        {
            var tracks = await _player.GetTracksAsync();
            foreach (var t in tracks) App.WriteStartupDiagnostic($"Track {t.Type} {t.Id} {t.Language} {t.IsForced} {Path.GetFileName(t.ExternalPath)} selected={t.IsSelected}");
            var embedded = tracks.First(t => t.Type == VideoTrackType.Subtitle && string.IsNullOrEmpty(t.ExternalPath));
            var index = await EmbeddedSubtitleIndex.ReadAsync(_playbackCoordinator.Snapshot.CurrentItem!.FilePath, embedded, default);
            Check(index is { Length: > 0 } && index.All(line => line.End > line.Start), $"full MKV text index {embedded.Codec} id {embedded.SourceId} stream {embedded.FfIndex}");
            Check(tracks.Count(t => t.Type == VideoTrackType.Subtitle && t.ExternalPath != null) == 3,
                "exact match in Subs, no other episode");
            Check(tracks.Any(t => t.Type == VideoTrackType.Subtitle && t.IsForced), "forced disposition read");
            var audio = tracks.Single(t => t.Type == VideoTrackType.Audio && t.IsSelected);
            Check(TrackLanguage.Normalize(audio.Language) == (next ? "en" : "ja"), "selected audio language");
            var sub = tracks.Single(t => t.Type == VideoTrackType.Subtitle && t.IsSelected);
            Check(Path.GetFileName(sub.ExternalPath) == (next ? "Sample.S01E02.cht.srt" : "Sample.S01E01.chs.eng.srt"),
                "automatic bilingual and episode-specific sidecar");
            if (next) return;
            await UntilAsync(() => _reportedDisplay != null, "SDR display ready");
            var video = (MpvVideoPlaybackService)_player;
            var actual = await video.ReadTestRenderAsync();
            App.WriteStartupDiagnostic($"SDR: {actual}");
            Check(!video.ColorStatus.Hdr10 && actual.Contains($"icc={_reportedDisplay!.ProfilePath.Length > 0}"),
                "SDR ICC setting follows the detected display profile");
            var session = _player.SessionId;
            await _playbackCoordinator.ChooseTrackAsync(session, VideoTrackType.Audio,
                tracks.Single(t => t.Type == VideoTrackType.Audio && !t.IsSelected), null);
            await _playbackCoordinator.ChooseTrackAsync(session, VideoTrackType.Subtitle,
                tracks.Single(t => t.ExternalPath?.EndsWith(".cht.srt") == true), null);
        }

        internal async Task CheckTransformAsync()
        {
            var video = (MpvVideoPlaybackService)_player;
            await UntilAsync(() => _reportedDisplay != null && video.ColorStatus.Source == VideoTransfer.Pq && _playbackState.IsPaused,
                "PQ output ready");
            var session = video.SessionId;
            var generation = video.OutputGeneration;
            App.WriteStartupDiagnostic($"Display Hz={_reportedDisplay!.RefreshRate} ICC={_reportedDisplay.ProfilePath.Length > 0}, HDR={video.ColorStatus.Hdr10}");
            var flyout = ShowTransform(video);
            var panel = (StackPanel)((ScrollViewer)flyout.Content).Content;
            await UntilAsync(() => flyout.IsOpen && panel.IsLoaded, "transform panel opened");
            T Element<T>(string id) where T : FrameworkElement => panel.Children.Concat(((Grid)panel.Children[0]).Children)
                .OfType<T>().Single(e => AutomationProperties.GetAutomationId(e) == "Transform" + id);
            void Invoke(string id) => ((IInvokeProvider)new ButtonAutomationPeer(Element<Button>(id)).GetPattern(PatternInterface.Invoke)).Invoke();
            Invoke("RotateRight");
            await UntilAsync(() => video.Transform.Rotation == 90, "clockwise rotation");
            var rotated = await video.CaptureCropSourceAsync(session);
            Check(rotated is { Width: 1920, Height: 1080 } && video.Transform.Rotation == 90,
                $"Bar detection source at 90 degrees: {rotated.Width} x {rotated.Height}");
            Invoke("RotateLeft");
            await UntilAsync(() => video.Transform.Rotation == 0, "reverse rotation");
            Element<Slider>("Zoom").Value = 125;
            Element<Slider>("Horizontal").Value = 10;
            Element<Slider>("Vertical").Value = -15;
            Element<ComboBox>("Crop").SelectedIndex = 4;
            await UntilAsync(() => video.Transform is { Zoom: > .3, PanX: .1, PanY: -.15, Crop: "235:100" }, "pan zoom and crop");
            await Task.Delay(350);
            var cropped = await video.CaptureCropSourceAsync(session);
            Check(cropped is { Width: 1920, Height: 1080 } && video.Transform is { Zoom: > .3, Crop: "235:100" },
                $"Bar detection source at 2.35:1: {cropped.Width} x {cropped.Height}");
            Check(MpvVideoPlaybackService.DetectBars(cropped).Length == 0, "one-sided black patch is not a letterbox");
            await Host.CaptureShellAsync("picture-transform", panel);
            Invoke("Reset");
            await UntilAsync(() => video.Transform == new VideoTransform(), "restore transforms");
            Check(video.SessionId == session && video.OutputGeneration == generation && _playbackState.IsPaused &&
                !PlaybackErrorBar.IsOpen, "transform and reset preserve pause and output");
            var actual = await video.ReadTestRenderAsync();
            App.WriteStartupDiagnostic(actual);
            Check(actual.Contains("scale=ewa_lanczossharp") && (!video.ColorStatus.Hdr10 || actual.Contains("icc=False")),
                "actual mpv scaling preset and HDR ICC bypass");
            flyout.Hide();
            await UntilAsync(() => !flyout.IsOpen, "transform flyout closed");
            await Host.SetTestSizeAsync(480, 520);
            var narrow = ShowTransform(video);
            var scroll = (ScrollViewer)narrow.Content;
            await UntilAsync(() => narrow.IsOpen && scroll.IsLoaded && scroll.ScrollableHeight > 0, "narrow panel scrolls");
            scroll.ChangeView(null, scroll.ScrollableHeight, null, true);
            await Task.Delay(350);
            await Host.CaptureShellAsync("picture-narrow", scroll);
            Check(scroll.ScrollableWidth < 1 && scroll.VerticalOffset > 0, "narrow transform panel fits");
            narrow.Hide();
            await video.SetRenderingAsync(new() { Sync = VideoSyncMode.Interpolate });
            await _playbackCoordinator.SetPausedAsync(false, session);
            await UntilAsync(() => _playbackState.Position > .45, "play with display synchronization");
            App.WriteStartupDiagnostic($"Sync warmup counters={await video.ReadTestFrameCountersAsync()}");
            var count = video.TestPresentCount;
            var started = System.Diagnostics.Stopwatch.StartNew();
            await Task.Delay(1200);
            var rate = (video.TestPresentCount - count) / started.Elapsed.TotalSeconds;
            var sync = await video.ReadTestRenderAsync();
            App.WriteStartupDiagnostic($"presents/s={rate:F1}, {sync}, counters={await video.ReadTestFrameCountersAsync()}");
            Check(_playbackState.Position > 1.4 && rate > 0 && sync.Contains("interpolation=True") &&
                (_reportedDisplay.RefreshRate < 48 || sync.Contains("active=True") && rate > 24),
                "playback continues with interpolation");
            await video.SetRenderingAsync(Host._options.Current.Rendering);
            await _playbackCoordinator.SetPausedAsync(true, session);
            await UntilAsync(() => _playbackState.IsPaused, "pause after sync test");
            await video.SetTransformAsync(session, new(Rotation: 270, Zoom: .25, MirrorY: true, Crop: "4:3"));
            await _playbackCoordinator.SuspendAsync();
            await _playbackCoordinator.ResumeAsync();
            await UntilAsync(() => video.SessionId != session && video.Transform is
                { Rotation: 270, Zoom: .25, MirrorY: true, Crop: "4:3" }, "simulated recovery restores transform");
            Check(_playbackCoordinator.Snapshot.Video?.IsPaused == true, "paused transform survives simulated recovery");
        }
    }
}

namespace Koukei.UI.Pages
{
    public sealed partial class SettingsPage
    {
        internal async Task CheckAdvancedSettingsAsync(MainWindow host)
        {
            await VisitAsync("TracksPage");
            Check(!PrefSecondSubtitle.IsEnabled && !PrefSecondAudio.IsEnabled && PrefPreset.SelectedIndex == 1,
                "language dependencies and balanced preset");
            PrefAudioLanguage.SelectedIndex = 3;
            PrefSubtitleMode.SelectedIndex = 1;
            PrefSubtitleLanguage.SelectedIndex = 8;
            await UntilAsync(() => PrefSecondAudio.IsEnabled && PrefSecondSubtitle.IsEnabled, "fallback languages enabled");
            PrefSecondAudio.SelectedIndex = 2;
            PrefSecondSubtitle.SelectedIndex = 9;
            PrefThirdSubtitle.SelectedIndex = 2;
            PrefSource.SelectedIndex = 1;
            PrefRememberSeries.SelectedIndex = 1;
            PrefPreferBilingual.SelectedIndex = 1;
            PrefStartPaused.SelectedIndex = 1;
            PrefPreset.SelectedIndex = 2;
            PrefDownscale.SelectedIndex = 3;
            PrefDisplayIcc.SelectedIndex = 1;
            await UntilAsync(() => _store.Current is { TrackSelection: { SecondSubtitle: "zh-Hant", ThirdSubtitle: "en",
                PreferBilingual: true, RememberSeries: true }, Rendering: { Preset: RenderPreset.HighQuality, Downscale: "mitchell", DisplayIcc: true } },
                "track rules and rendering stored");
            async Task Capture(Expander section, string name)
            {
                section.IsExpanded = true;
                await Task.Delay(320);
                section.StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = 0 });
                await Task.Delay(430);
                await host.CaptureShellAsync(name, section);
            }
            await Capture(TrackRulesSection, "track-rules");
            TrackRulesSection.IsExpanded = false;
            await VisitAsync("VideoPage");
            await Capture(RenderAdvancedSection, "render-advanced");
            foreach (var (width, height) in new[] { (1920, 1080), (1280, 620), (760, 620), (480, 520) })
            {
                await host.SetTestSizeAsync(width, height);
                Check(PrefUpscale.ActualWidth > 0 &&
                    PrefUpscale.TransformToVisual(this).TransformPoint(new Point(PrefUpscale.ActualWidth, 0)).X <= ActualWidth,
                    $"scaling selector fits {width} x {height}");
            }
            RenderAdvancedSection.IsExpanded = false;
            await VisitAsync("TracksPage");
            PrefSecondSubtitle.FontSize *= 1.5;
            await Capture(TrackRulesSection, "track-rules-narrow");
            Check(PrefSecondSubtitle.ActualWidth > 0 && !string.IsNullOrEmpty(AutomationProperties.GetName(PrefSecondSubtitle)),
                "named subtitle priority control at local 150 percent size");
            PrefSecondSubtitle.ClearValue(Control.FontSizeProperty);
        }
    }
}
