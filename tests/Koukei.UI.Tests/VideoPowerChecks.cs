using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Koukei.Application.Models;
using Koukei.Application.Playback;
using Koukei.Audio;
using Koukei.UI.Services;
using Koukei.Video;
using KoukeiSonar.Exchange;
using Microsoft.Extensions.DependencyInjection;
using static Koukei.UI.WinUIRegression;

namespace Koukei.UI;

public sealed partial class MainWindow
{
    // Sleep is passive: an operator must suspend Windows after the READY marker.
    // Recovery is a dry run of the same assertions without touching system power.
    internal async Task VerifyPowerRecoveryAsync(string wav, bool sleep, bool hdr = false)
    {
        await UntilAsync(() => Root.XamlRoot != null && Root.ActualWidth > 0, "shell ready");
        var path = Path.Combine(Path.GetDirectoryName(Environment.GetEnvironmentVariable("KOUKEI_SMOKE_VIDEO"))!,
            hdr ? "hdr-recovery.mkv" : "seek-resume.mkv");
        var folder = Path.GetDirectoryName(wav)!;
        var srt = Path.Combine(folder, "detached.srt");
        await File.WriteAllTextAsync(srt, "1\n00:00:00,000 --> 00:00:40,000\nExternal recovery\n");
        var primary = App.Services.GetRequiredService<IVideoPlaybackService>();
        // A second independent native session exercises paused recovery in the same sleep cycle.
        await using var video = new MpvVideoPlaybackService(HardwareDecodingMode.Software);
        await using var audio = new MpvAudioPlaybackService(_audioMetadata, App.Services.GetRequiredService<IAudioOutputDeviceCatalog>());
        var paused = new PlaybackCoordinator(audio, video, new PlayerHistory(new PlaybackExchange(folder), _options, folder),
            new PowerPresentation(video), new PlaybackPreferences(), _options);
        using var power = new PlaybackPowerSession(DispatcherQueue, paused, _audio);
        using var playingProbe = new PowerProbe(_player, primary, false, this);
        using var pausedProbe = new PowerProbe(paused, video, true);

        try
        {
            await paused.PlayItemAsync(new PlaybackQueueEntry(null, "Paused", path, MediaLibraryItemKind.Video));
            await UntilAsync(() => paused.Snapshot.Video is { IsSeekable: true, Duration: > 40 }, "paused fixture loaded");
            await video.SetPausedAsync(true);
            await video.AddAudioTrackAsync(wav);
            await video.AddSubtitleTrackAsync(srt);
            await video.SeekAbsoluteAsync(16.5);
            await UntilAsync(() => paused.Snapshot.Video is { IsPaused: true, Position: >= 16.49 }, "paused position");
            await PlayLocalAsync(new[] { path });
            await UntilAsync(() => _player.Snapshot.Video is { IsSeekable: true, Duration: > 40 }, "playing fixture loaded");
            var tracks = await primary.GetTracksAsync();
            await primary.SelectAudioTrackAsync(tracks.Single(t => t.Language == "jpn").Id);
            await primary.SelectSubtitleTrackAsync(tracks.Single(t => t.Type == VideoTrackType.Subtitle).Id);
            await primary.SeekAbsoluteAsync(8.5);
            await UntilAsync(() => _player.Snapshot.Video is { IsPaused: false, Position: > 8.6 }, "playing position");

            if (hdr) await _videoView!.VerifyPhysicalOutputAsync(primary.SessionId, false);
            await pausedProbe.ArmAsync();
            await playingProbe.ArmAsync();
            var start = DateTime.UtcNow;
            var active = ActiveTime();
            if (sleep)
            {
                App.WriteStartupDiagnostic("SLEEP READY");
                await UntilAsync(() => (DateTime.UtcNow - start - (ActiveTime() - active)).TotalSeconds > 2,
                    "Windows slept for at least two seconds", 60000);
                App.WriteStartupDiagnostic($"Wall={(DateTime.UtcNow - start).TotalSeconds:F3}s active={(ActiveTime() - active).TotalSeconds:F3}s");
            }
            else
            {
                await Task.WhenAll(_player.SuspendAsync(), paused.SuspendAsync());
                await Task.WhenAll(_player.ResumeAsync(), paused.ResumeAsync());
            }

            if (sleep)
            {
                var locked = Stopwatch.StartNew();
                await UntilAsync(() =>
                {
                    if (PlaybackPowerSession.IsSessionLocked() != true) return true;
                    if (playingProbe.Restarted || pausedProbe.Restarted)
                        throw new InvalidOperationException("Video restarted before desktop unlock.");
                    return false;
                }, "desktop unlocked", hdr ? 180000 : 75000);
                App.WriteStartupDiagnostic($"Desktop ready after {locked.Elapsed.TotalSeconds:F3}s. No premature recovery.");
            }

            async Task CheckFirstOutputAsync()
            {
                if (!hdr) return;
                await UntilAsync(() => playingProbe.Restarted && _videoView != null &&
                    _player.Snapshot.Video is { IsPaused: false, Position: > 5 }, "HDR session resumed", 18000);
                await _videoView!.VerifyPhysicalOutputAsync(primary.SessionId, false);
            }
            await Task.WhenAll(playingProbe.VerifyAsync(), pausedProbe.VerifyAsync(), CheckFirstOutputAsync());
            Check(_view == ShellView.Video && _videoView != null && !Notice.IsOpen, "video view restored without error");
            if (hdr) await _videoView!.VerifyPhysicalOutputAsync(primary.SessionId, false);
        }
        finally
        {
            await VideoPlayerView.CloseCurrentAsync();
            await paused.StopAllAsync();
        }
    }

    [DllImport("kernel32.dll")]
    private static extern bool QueryUnbiasedInterruptTime(out ulong ticks);
    private static TimeSpan ActiveTime() => QueryUnbiasedInterruptTime(out var t)
        ? TimeSpan.FromTicks((long)t) : throw new InvalidOperationException("Unbiased clock unavailable");

    private sealed class PowerPresentation(IVideoPlaybackService video) : IPlaybackPresentation
    {
        public Task ShowPlaylistAsync(IReadOnlyList<(string Title, string FilePath)> items, int index,
            PlayerActivationIntent intent, bool defer, CancellationToken token) =>
            video.PlayPlaylistWithD3D11CompositionAsync(items.Select(i => i.FilePath).ToArray(), index, 640, 360, token);
        public Task ClearQueueAsync() => Task.CompletedTask;
        public Task CloseCurrentAsync() => video.CloseAsync();
        public Task RequestCurrentForegroundActivationAsync() => Task.CompletedTask;
        public void ShowAudio() => throw new NotSupportedException();
    }

    private sealed class PowerProbe : IDisposable
    {
        private readonly MainWindow? _window;
        private readonly PlaybackCoordinator _coordinator;
        private readonly IVideoPlaybackService _video;
        private readonly bool _paused;
        private readonly string _name;
        private Guid _session;
        private Guid? _entry;
        private string _tracks = "";
        private volatile VideoPlaybackState? _before;
        private readonly ConcurrentQueue<(long At, double Position)> _samples = new();
        private readonly object _chainLock = new();
        private SwapChainReference? _chain;
        private Guid _chainSession;

        public PowerProbe(PlaybackCoordinator coordinator, IVideoPlaybackService video, bool paused, MainWindow? window = null)
        {
            _window = window;
            _coordinator = coordinator;
            _video = video;
            _paused = paused;
            _name = paused ? "Paused" : "Playing";
            _video.SwapChainChanged += ChainChanged;
        }

        internal bool Restarted => _video.SessionId != Guid.Empty && _video.SessionId != _session;

        private void ChainChanged(object? sender, VideoSwapChainChangedEventArgs e)
        {
            lock (_chainLock)
            {
                _chain?.Dispose();
                _chain = e.AcquireReference();
                _chainSession = e.SessionId;
            }
        }

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int LastPresentCount(IntPtr chain, out uint count);

        private uint Presents()
        {
            lock (_chainLock)
            {
                if (_chain is null || _chainSession != _video.SessionId) return 0;
                var ptr = _chain.DangerousGetHandle();
                // IDXGISwapChain::GetLastPresentCount, as in StandardD3D11RenderingTests.
                var method = Marshal.ReadIntPtr(Marshal.ReadIntPtr(ptr), 17 * IntPtr.Size);
                Marshal.ThrowExceptionForHR(Marshal.GetDelegateForFunctionPointer<LastPresentCount>(method)(ptr, out var count));
                return count;
            }
        }

        private async Task<string> ReadTracksAsync()
        {
            var selected = (await _video.GetTracksAsync()).Where(t => t.IsSelected).OrderBy(t => t.Type).ToArray();
            Check(selected.Length == 2 && selected.Any(t => t.Type == VideoTrackType.Subtitle) &&
                selected.Any(t => t.Type == VideoTrackType.Audio) && (_paused
                    ? selected.All(t => !string.IsNullOrEmpty(t.ExternalPath))
                    : selected.Any(t => t.Type == VideoTrackType.Audio && t.Language == "jpn")),
                _name + " non-default tracks");
            return string.Join(" ", selected.Select(t => $"{t.Type}={t.FfIndex}/{t.Language}/{t.Codec}/{t.ExternalPath}"));
        }

        public async Task ArmAsync()
        {
            _tracks = await ReadTracksAsync();
            var snapshot = _coordinator.Snapshot;
            _session = snapshot.SessionId;
            _entry = snapshot.QueueEntryId;
            _before = snapshot.Video!;
            _coordinator.SnapshotChanged += Remember;
            Check(_before.IsPaused == _paused && Presents() > 0, _name + " native video ready");
            App.WriteStartupDiagnostic($"{_name} initial={_session} at {_before.Position:F3} decoder={_before.ActiveHardwareDecoder} {_tracks}");
        }

        private void Remember(object? sender, PlaybackSnapshotChangedEventArgs args)
        {
            if (args.Snapshot.Video is { } current && current.SessionId == _session)
                _before = current;
            else if (!_paused && args.Snapshot.Video is { Position: > 5 } next)
                _samples.Enqueue((Stopwatch.GetTimestamp(), next.Position));
        }

        public async Task VerifyAsync()
        {
            await UntilAsync(() => _coordinator.Snapshot.Video is { Duration: > 40 } state && state.SessionId != _session &&
                state.Position > 5 && state.IsPaused == _paused && Presents() > 0, _name + " new video session", 18000);
            var before = _before!;
            var restored = _coordinator.Snapshot;
            var tracks = await ReadTracksAsync();
            var frames = Presents();
            // A locked desktop can deliver several positions in one refresh. Check the
            // initial landing separately, then measure clock drift across steady playback.
            if (_window != null && Environment.GetEnvironmentVariable("KOUKEI_FRAME_TRACE") is "Watch" or "Hide")
            {
                SwapChainReference lease;
                lock (_chainLock) lease = _chain!.AcquireLease();
                using (lease)
                    await VideoFrameTrace.RunAsync(_window, (MpvVideoPlaybackService)_video, lease);
            }
            else await Task.Delay(8000);
            var final = await _video.GetPlaybackStateAsync();
            var count = Presents();
            App.WriteStartupDiagnostic($"{_name} new={final.SessionId} before={before.Position:F3} restored={restored.Video!.Position:F3} final={final.Position:F3} paused={final.IsPaused} presents={frames}->{count} decoder={final.ActiveHardwareDecoder} {tracks}");
            Check(restored.QueueEntryId == _entry && final.SessionId == restored.SessionId &&
                tracks == _tracks && await ReadTracksAsync() == _tracks,
                _name + " same queue entry and selected audio/subtitles");
            Check(Math.Abs(restored.Video.Position - before.Position) <= (_paused ? .04 : .18), _name + " position restored");
            Check(final.IsPaused == _paused && final.Status == (_paused ? VideoPlaybackStatus.Paused : VideoPlaybackStatus.Playing),
                _name + " transport restored");
            if (_paused)
            {
                Check(Math.Abs(final.Position - before.Position) <= .04, "paused position stays fixed");
                return;
            }
            var samples = _samples.ToArray();
            Check(count > frames && samples.Length > 1, "D3D11 presents and position updates continue");
            var timed = samples.Select(s => (Time: Stopwatch.GetElapsedTime(samples[0].At, s.At).TotalSeconds, s.Position)).ToArray();
            var gap = timed.Zip(timed.Skip(1), (a, b) => b.Time - a.Time).Max();
            Check(gap < 1 && timed[^1].Time >= 7, "position updates span the observation period without stalls");
            // Average over complete time windows so one stale cached event cannot skew the result.
            double Offset(int from) => timed.Where(s => s.Time >= from && s.Time < from + 2)
                .Average(s => s.Position - s.Time);
            var drift = Offset(5) - Offset(2);
            App.WriteStartupDiagnostic($"Clock samples={timed.Length}, max gap={gap:F3}s, drift={drift:F3}s");
            Check(Math.Abs(drift) <= .1, "playback clock advances continuously at normal speed");
        }

        public void Dispose()
        {
            _video.SwapChainChanged -= ChainChanged;
            _coordinator.SnapshotChanged -= Remember;
            lock (_chainLock) _chain?.Dispose();
        }
    }
}
