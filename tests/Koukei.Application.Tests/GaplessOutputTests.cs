using Koukei.Application.Models;
using Koukei.Application.Playback;
using Koukei.Audio;
using Koukei.Mpv;
using Koukei.UI.Services;
using Koukei.Video;
using KoukeiSonar.Exchange;

namespace Koukei.Application.Tests;

public sealed partial class WasapiPlaybackTests
{
    [Theory]
    [InlineData(48000, true)]
    [InlineData(44100, true)]
    [InlineData(96000, true)]
    [InlineData(48000, false)]
    [InlineData(48000, true, true)]
    [InlineData(44100, true, false, true)]
    [InlineData(48000, true, false, true)]
    [Trait("Category", "DeviceAcceptance")]
    [System.Runtime.Versioning.SupportedOSPlatform("windows10.0.20348")]
    public Task GaplessOutputMatchesUnsplitRecording(int rate, bool gapless, bool stopAfter = false,
        bool cueSheet = false) => CheckSpliceAsync(rate, gapless, stopAfter, cueSheet, 0);

    [Theory]
    [InlineData(44100, 1)]
    [InlineData(96000, 1)]
    [InlineData(48000, 1)]
    [InlineData(48000, 2)]
    [InlineData(44100, 2)]
    [InlineData(44100, 1, "extend")]
    [InlineData(44100, 1, "cancel")]
    [InlineData(44100, 1, "successive")]
    [InlineData(44100, 1, "cue")]
    [Trait("Category", "DeviceAcceptance")]
    [System.Runtime.Versioning.SupportedOSPlatform("windows10.0.20348")]
    public Task DynamicAppendMatchesUnsplitRecording(int rate, int initialTracks, string edit = "append") =>
        CheckSpliceAsync(rate, true, false, edit == "cue", initialTracks, edit);

    [System.Runtime.Versioning.SupportedOSPlatform("windows10.0.20348")]
    private static async Task CheckSpliceAsync(int rate, bool gapless, bool stopAfter, bool cueSheet, int initialTracks, string edit = "append")
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("KOUKEI_GAPLESS_ACCEPTANCE") == "1",
            "Set KOUKEI_GAPLESS_ACCEPTANCE=1 to play a quiet synthetic signal and measure this process's output.");
        Assert.SkipUnless(OperatingSystem.IsWindowsVersionAtLeast(10, 0, 20348), "Process loopback requires build 20348.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(35));
        var token = timeout.Token;
        using var temp = new TempDirectory("splice");
        var samples = Signal(rate * 4);
        var other = Signal(rate * 4, seed: 2905);
        int[] cuts = rate == 44100 && gapless && initialTracks == 0
            ? [0, rate / 2 + 13, rate + 139, rate * 3 / 2 + 53, rate * 2 + 31, rate * 5 / 2 + 257, rate * 3 + 47, rate * 7 / 2 + 7, samples.Length]
            : [0, rate + 139, rate * 5 / 2 + 257, samples.Length];
        var single = Write("reference", 0, samples.Length);
        var tracks = Enumerable.Range(0, cuts.Length - 1).Select(i => Write($"曲目 ;%, {i}", cuts[i], cuts[i + 1])).ToArray();
        CueTrack[]? cues = null;
        if (cueSheet)
        {
            var sheet = Path.Combine(temp.Path, "reference.cue");
            File.WriteAllText(sheet, $"FILE \"{Path.GetFileName(single)}\" WAVE\n" +
                "TRACK 01 AUDIO\nINDEX 01 00:00:00\nTRACK 02 AUDIO\nINDEX 01 00:01:13\nTRACK 03 AUDIO\nINDEX 01 00:02:37\n");
            var album = CueSheet.Read(sheet);
            cues = album.Select(t => t.Track).ToArray();
            tracks = album.Select(t => t.Path).ToArray();
            cuts = [.. cues.Select(c => (int)c.Range(rate, samples.Length).Start), samples.Length];
        }
        var reference = await RecordAsync(temp.Path, [single], gapless, token);
        var split = await RecordAsync(temp.Path, tracks, gapless, token, stopAfter ? single : null,
            cuts.Zip(cuts.Skip(1), (a, b) => (b - a) / (double)rate).ToArray(), cues: cues, initialTracks: initialTracks, edit: edit);
        // Locate the start of the uncut recording using a known signal at the
        // capture rate, independent of the audio device's fixed startup latency.
        var source = Enumerable.Range(0, 48000).Select(i => samples[(int)Math.Round(i * (double)rate / 48000)] / 32768f).ToArray();
        var origin = FindLag(source, reference.Left, 24000, 48000, 24000);
        const int end = 4 * 48000;
        var tailOffset = FindLag(reference.Left, split.Left, origin + end - 12000, origin + end - 12000, 48000);
        CheckTail(reference, origin + end, "reference");
        CheckTail(split, origin + end + tailOffset, "split");

        void CheckTail(ProcessLoopback.Recording recording, int expected, string name)
        {
            // The final filter tap may ring for a few frames after conversion.
            int Tail(float[] data) => expected - 1 - Array.FindLastIndex(data, f => Math.Abs(f) > 1d / 65536);
            int left = Tail(recording.Left), right = Tail(recording.Right);
            TestContext.Current.TestOutputHelper!.WriteLine($"rate={rate} gapless={gapless} tailQuiet {name} L={left} R={right}");
            Assert.InRange(left, -8, 4);
            Assert.InRange(right, -8, 4);
        }

        var measurements = new List<Splice>();
        foreach (var cut in cuts[1..^1])
        {
            var frame = origin + (int)Math.Round(cut * 48000d / rate);
            Measure("L", reference.Left, split.Left);
            Measure("R", reference.Right, split.Right);

            void Measure(string channel, float[] uncut, float[] actual)
            {
                var result = Analyze(uncut, actual, frame);
                TestContext.Current.TestOutputHelper!.WriteLine($"rate={rate} gapless={gapless} cut={cut} {channel} shift={result.Shift} frames, " +
                    $"correlation={result.Correlation:F8}, peakError={result.Peak:E3}, longestQuietRun={result.QuietFrames}, earlyQuiet={result.EarlyQuiet}");
                measurements.Add(result);
            }
        }

        if (gapless)
        {
            int offset = FindLag(reference.Left, split.Left, origin + 12000, origin + 12000, 48000);
            if (initialTracks != 0)
            {
                var errors = Enumerable.Range(0, end).Where(i =>
                    Math.Abs(reference.Left[origin+i] - split.Left[origin+offset+i]) > 1d / 32768 ||
                    Math.Abs(reference.Right[origin+i] - split.Right[origin+offset+i]) > 1d / 32768).ToArray();
                TestContext.Current.TestOutputHelper!.WriteLine($"Mismatches={errors.Length} first={errors.FirstOrDefault()} last={errors.LastOrDefault()}");
                Assert.Empty(errors);
            }
            Assert.Equal(offset, tailOffset);
            Assert.All(measurements, result =>
            {
                Assert.Equal(0, result.Shift);
                Assert.True(result.Correlation > .999 && result.Peak <= 1d / 32768, $"Waveform mismatch: {result}");
            });
        }
        else
            Assert.All(measurements, result =>
            {
                Assert.True(result.Shift > 0, $"Control did not detect a gap: {result}");
                Assert.True(result.EarlyQuiet <= 4, $"Control lost the preceding track's tail: {result}");
            });

        string Write(string name, int start, int end) =>
            WriteMarker(temp.Path, name, rate, samples, other, start, end);
    }

    private static string WriteMarker(string folder, string name, int rate, short[] left, short[] right, int start, int end)
    {
        var path = Path.Combine(folder, name + ".wav");
        using var writer = new BinaryWriter(File.Create(path));
        var bytes = (end - start) * 4;
        writer.Write("RIFF"u8); writer.Write(bytes + 36); writer.Write("WAVEfmt "u8);
        writer.Write(16); writer.Write((short)1); writer.Write((short)2);
        writer.Write(rate); writer.Write(rate * 4); writer.Write((short)4); writer.Write((short)16);
        writer.Write("data"u8); writer.Write(bytes);
        for (int i = start; i < end; i++) { writer.Write(left[i]); writer.Write(right[i]); }
        return path;
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows10.0.20348")]
    private static async Task<ProcessLoopback.Recording> RecordAsync(string folder, string[] paths, bool gapless,
        CancellationToken token, string? stopAfter = null, double[]? expectedDurations = null, int timeoutSeconds = 9,
        CueTrack[]? cues = null, int initialTracks = 0, string edit = "append")
    {
        using var devices = new WindowsAudioOutputDeviceCatalog();
        using var thumbnails = new MpvThumbnailGenerator();
        await using var probe = new MpvMediaProbe(thumbnails);
        var factory = new AlbumFactory();
        await using var music = new MpvAudioPlaybackService(new MpvAudioMetadataService(probe), devices, nativeFactory: factory);
        await using var video = new MpvVideoPlaybackService();
        using var options = new PlayerOptionStore(folder);
        await options.UpdateAsync(o => o with { Gapless = gapless });
        var history = new PlayerHistory(new PlaybackExchange(folder), options, folder);
        var player = new PlaybackCoordinator(music, video, history, new PlaybackCoordinatorTests.Presentation(),
            new PlaybackCoordinatorTests.Preferences(), options);
        bool armTimer = stopAfter is not null;
        string[] queue = armTimer ? [.. paths, stopAfter!] : paths;
        var entries = queue.Select((p, i) => new PlaybackQueueEntry(null, Path.GetFileName(p), p, MediaLibraryItemKind.Audio)
            { Cue = cues?[i] }).ToArray();
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finalTrack = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var ended = new List<Guid>();
        var completedPaths = new List<string>();
        var states = new System.Collections.Concurrent.ConcurrentDictionary<Guid, AudioPlaybackState>();
        music.PlaybackEnded += (_, e) =>
        {
            ended.Add(e.Request.SessionId);
            completedPaths.Add(e.Request.FilePath);
            if (paths.Length > 64 && (ended.Count % 16 == 0 || ended.Count == paths.Length))
                TestContext.Current.TestOutputHelper!.WriteLine($"Finished {ended.Count}/{paths.Length} {Path.GetFileName(e.Request.FilePath)}, handles={factory.Handles.Count}");
            if (ended.Count == paths.Length) finished.TrySetResult();
        };
        music.StateChanged += (_, e) =>
        {
            if (e.State.Status == AudioPlaybackStatus.Playing && e.State.Duration > 0)
            {
                states[e.State.SessionId] = e.State;
                if (armTimer && player.Snapshot.CurrentIndex == paths.Length - 1) finalTrack.TrySetResult();
            }
            if (e.State.Status == AudioPlaybackStatus.Failed)
                finished.TrySetException(new InvalidOperationException(e.State.ErrorMessage));
        };
        var data = await ProcessLoopback.MeasureAsync(async () =>
        {
            await player.PlayPlaylistAsync(initialTracks > 0 ? entries[..initialTracks] : entries, 0, token);
            if (initialTracks > 0)
            {
                var start = music.Output.SessionId;
                await Task.Delay(350, token);
                var before = await music.GetPlaybackStateAsync(token);
                Assert.Equal(AudioPlaybackStatus.Playing, before.Status);
                Assert.InRange(before.Position, .01, .9);
                if (edit is "cancel" or "extend" or "successive")
                {
                    var first = edit == "cancel" ? entries[2] : entries[1];
                    await player.EnqueueItemAsync(first, token);
                    await Task.Delay(90, token);
                    Assert.Equal(MpvAudioPlaybackService.ContinuityStatus.Queued, music.Continuity(start));
                    if (edit == "cancel")
                    {
                        await player.RemoveQueueItemAsync(first.QueueEntryId, token);
                        await Task.Delay(70, token);
                        Assert.Equal(MpvAudioPlaybackService.ContinuityStatus.Idle, music.Continuity(start));
                        await player.EnqueuePlaylistAsync(entries[1..], token);
                    }
                    else
                    {
                        if (edit == "successive")
                        {
                            await Task.Delay(950, token);
                            Assert.Equal(1, player.Snapshot.CurrentIndex);
                        }
                        await player.EnqueueItemAsync(entries[2], token);
                    }
                }
                else await player.EnqueuePlaylistAsync(entries[initialTracks..], token);
                if (edit != "successive") Assert.Equal(start, music.Output.SessionId);
                TestContext.Current.TestOutputHelper!.WriteLine($"Appended {entries.Length - initialTracks} tracks at {before.Position:F3}s.");
            }
            if (armTimer)
            {
                await finalTrack.Task.WaitAsync(TimeSpan.FromSeconds(6), token);
                player.SetSleepTimer(-1);
            }
            try { await finished.Task.WaitAsync(TimeSpan.FromSeconds(timeoutSeconds), token); }
            catch (TimeoutException)
            {
                var state = await music.GetPlaybackStateAsync(token);
                throw new TimeoutException($"Completed {ended.Count}/{paths.Length}, index={player.Snapshot.CurrentIndex}, " +
                    $"handles={factory.Handles.Count}, status={state.Status}, position={state.Position}/{state.Duration}");
            }
        }, token);
        TestContext.Current.TestOutputHelper!.WriteLine($"Source={music.Output.Source?.SampleRate}, WASAPI={music.Output.ApiOutput?.SampleRate}, format={music.Output.ApiOutput?.SampleFormat}.");
        await player.StopAllAsync(token);
        TestContext.Current.TestOutputHelper!.WriteLine($"tracks={paths.Length} handles={factory.Handles.Count} frames={data.Left.Length} peak={data.Left.Max(Math.Abs):E3}");
        Assert.Equal(paths, completedPaths);
        Assert.Distinct(ended);
        Assert.Equal(gapless ? 1 : paths.Length, factory.Handles.Count);
        for (int i = 0; i < ended.Count; i++)
        {
            var state = states[ended[i]];
            if (expectedDurations is not null)
                Assert.InRange(Math.Abs(state.Duration - expectedDurations[i]), 0, 1d / 44100);
            Assert.InRange(state.Position, 0, state.Duration);
        }
        return data;
    }

    [Theory]
    [InlineData("mp3-44100")]
    [InlineData("mp3-48000")]
    [InlineData("aac-44100")]
    [InlineData("aac-48000")]
    [InlineData("mixed")]
    [InlineData("fractional")]
    [InlineData("adts")]
    [InlineData("adts-44100")]
    [InlineData("aac-change")]
    [InlineData("mp3-cbr")]
    [InlineData("mp3-change")]
    [InlineData("codec-change")]
    [Trait("Category", "DeviceAcceptance")]
    [System.Runtime.Versioning.SupportedOSPlatform("windows10.0.20348")]
    public async Task EncodedAndMixedRateSplicesMatchDecodedTracks(string album)
    {
        var fixtures = Environment.GetEnvironmentVariable("KOUKEI_GAPLESS_FIXTURES");
        Assert.SkipUnless(OperatingSystem.IsWindowsVersionAtLeast(10, 0, 20348) &&
            !string.IsNullOrWhiteSpace(fixtures), "Generate the optional splice fixtures and set KOUKEI_GAPLESS_FIXTURES.");
        await CheckAlbumAsync(fixtures!, album);
    }

    [Theory]
    [InlineData("lossless-flac16")]
    [InlineData("lossless-flac24")]
    [InlineData("lossless-alac16")]
    [InlineData("lossless-alac24")]
    [InlineData("lossless-wv24")]
    [InlineData("lossless-aiff24")]
    [InlineData("lossless-mixed")]
    [InlineData("lossless-boundary")]
    [InlineData("lossless-rates")]
    [InlineData("lossless-long-flac")]
    [InlineData("lossless-long-alac")]
    [Trait("Category", "DeviceAcceptance")]
    [System.Runtime.Versioning.SupportedOSPlatform("windows10.0.20348")]
    public async Task LosslessSplicesMatchOriginalPcm(string album)
    {
        var fixtures = Environment.GetEnvironmentVariable("KOUKEI_LOSSLESS_FIXTURES");
        Assert.SkipUnless(OperatingSystem.IsWindowsVersionAtLeast(10, 0, 20348) &&
            !string.IsNullOrWhiteSpace(fixtures), "Generate the optional lossless fixtures and set KOUKEI_LOSSLESS_FIXTURES.");
        await CheckAlbumAsync(fixtures!, album);
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows10.0.20348")]
    [Theory]
    [InlineData("lossless-flac16")]
    [InlineData("lossless-alac24")]
    [InlineData("lossless-flac24")]
    [InlineData("lossless-alac16")]
    [InlineData("mp3-44100")]
    [InlineData("mp3-48000")]
    [InlineData("aac-48000")]
    [InlineData("aac-44100")]
    [Trait("Category", "DeviceAcceptance")]
    public async Task DynamicEncodedAppendMatchesOriginal(string album)
    {
        var variable = album.StartsWith("lossless-", StringComparison.Ordinal) ? "KOUKEI_LOSSLESS_FIXTURES" : "KOUKEI_GAPLESS_FIXTURES";
        var fixtures = Environment.GetEnvironmentVariable(variable);
        Assert.SkipUnless(OperatingSystem.IsWindowsVersionAtLeast(10, 0, 20348) &&
            !string.IsNullOrWhiteSpace(fixtures), $"Set {variable} for optional album fixtures.");
        await CheckAlbumAsync(fixtures!, album, 1);
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows10.0.20348")]
    private static async Task CheckAlbumAsync(string fixtures, string album, int initialTracks = 0)
    {
        using var temp = new TempDirectory("encoded-splice");
        var folder = Path.Combine(fixtures, album);
        var tracks = Directory.GetFiles(folder, "track-*").Order().ToArray();
        var frames = File.ReadAllText(Path.Combine(folder, "frames.txt")).Split(' ').Select(int.Parse).ToArray();
        int rate = frames[0];
        Assert.Equal(tracks.Length + 1, frames.Length);
        var path = Path.Combine(folder, "reference.wav");
        int seconds = frames[^1] / rate + 9;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(2 * seconds + 30));
        var token = timeout.Token;
        var split = await RecordAsync(temp.Path, tracks, true, token, timeoutSeconds: seconds, initialTracks: initialTracks);
        var reference = await RecordAsync(temp.Path, [path], true, token, timeoutSeconds: seconds);
        var bytes = File.ReadAllBytes(path);
        int start = bytes.Length - 8 * frames[^1];
        var marker = Enumerable.Range(0, 32000).Select(i =>
            BitConverter.ToSingle(bytes, start + 8 * (int)Math.Round(i * (double)rate / 48000))).ToArray();
        var origin = FindLag(marker, reference.Left, 24000, 48000, 24000);
        var offset = FindLag(reference.Left, split.Left, origin + 24000, origin + 24000, 48000);
        var splices = new List<Splice>();
        foreach (int cut in frames[1..^1])
        {
            var index = origin + (int)Math.Round(cut * 48000d / rate);
            splices.Add(Analyze(reference.Left, split.Left, index));
            splices.Add(Analyze(reference.Right, split.Right, index));
        }
        for (int i = 0; i < splices.Count; i++)
            TestContext.Current.TestOutputHelper!.WriteLine($"{album} after={i / 2 + 1} channel={(i % 2 == 0 ? "L" : "R")} cut={splices[i]}");
        if (initialTracks != 0)
        {
            var count = (int)Math.Round(frames[^1] * 48000d / rate);
            var errors = Enumerable.Range(origin, count).Where(i =>
                Math.Abs(reference.Left[i] - split.Left[i + offset]) > 1d / 32768 ||
                Math.Abs(reference.Right[i] - split.Right[i + offset]) > 1d / 32768).ToArray();
            TestContext.Current.TestOutputHelper!.WriteLine(errors.Length == 0 ? "Mismatches=0" :
                $"Mismatches={errors.Length} first={errors[0] - origin} last={errors[^1] - origin}");
            Assert.Empty(errors);
        }
        CheckEdges(reference.Left, split.Left);
        CheckEdges(reference.Right, split.Right);

        void CheckEdges(float[] expected, float[] actual)
        {
            static bool Audible(float sample) => Math.Abs(sample) > 1d / 65536;
            int head = Array.FindIndex(actual, Audible) - Array.FindIndex(expected, Audible) - offset;
            int tail = Array.FindLastIndex(actual, Audible) - Array.FindLastIndex(expected, Audible) - offset;
            TestContext.Current.TestOutputHelper!.WriteLine($"{album} head={head} tail={tail}");
            Assert.InRange(head, -8, 8);
            Assert.InRange(tail, -8, 8);
        }

        Assert.All(splices, splice =>
        {
            Assert.Equal(0, splice.Shift);
            Assert.True(splice.Correlation > .999 && splice.Peak <= 1d / 32768, $"Waveform mismatch: {splice}");
        });
    }

    // Quiet, non-periodic, band-limited markers. An integer sample offset is
    // detectable even when the shared mixer applies a gain or a fixed delay.
    private static short[] Signal(int length, int seed = 7862)
    {
        var random = new Random(seed);
        var data = new short[length];
        int previous = 0;
        for (int i = 0; i < length; i++)
        {
            var value = random.Next(-32, 33);
            data[i] = (short)(previous + value);
            previous = value;
        }
        return data;
    }

    private static int FindLag(float[] reference, float[] signal, int frame, int center, int radius)
    {
        double best = 0;
        int position = -1;
        const int length = 1024;
        for (int offset = Math.Max(0, center - radius); offset <= Math.Min(signal.Length - length, center + radius); offset++)
        {
            double dot = 0, power = 0;
            for (int i = 0; i < length; i += 8)
            {
                var sample = signal[offset + i];
                dot += sample * reference[frame + i];
                power += sample * sample;
            }
            if (power == 0 || dot <= 0 || dot * dot <= best * power) continue;
            best = dot * dot / power;
            position = offset;
        }
        double referencePower = 0;
        for (int i = 0; i < length; i += 8) referencePower += reference[frame + i] * reference[frame + i];
        Assert.True(position >= 0 && best > .5 * referencePower, "No reliable match for the process loopback marker.");
        return position - frame;
    }

    private readonly record struct Splice(int Shift, double Correlation, double Peak, int QuietFrames, int EarlyQuiet);

    private static Splice Analyze(float[] reference, float[] split, int cut)
    {
        var left = FindLag(reference, split, cut - 6144, cut - 6144, 24000);
        var right = FindLag(reference, split, cut + 6144, cut + 6144 + left, 24000);
        double xy = 0, xx = 0, yy = 0, peak = 0;
        for (int i = cut - 2400; i < cut + 2400; i++)
        {
            double x = reference[i], y = split[i + left];
            xy += x * y;
            xx += x * x;
            yy += y * y;
            peak = Math.Max(peak, Math.Abs(x - y));
        }
        int run = 0, quiet = 0, earlyQuiet = 0;
        for (int i = cut + left - 6144; i < cut + right + 6144; i++)
        {
            run = Math.Abs(split[i]) < 1d / 65536 ? run + 1 : 0;
            if (run > quiet)
            {
                quiet = run;
                earlyQuiet = cut + left - (i + 1 - run);
            }
        }
        return new(right - left, yy == 0 ? 0 : xy / Math.Sqrt(xx * yy), peak, quiet, quiet > 4 ? earlyQuiet : 0);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(-1)]
    [InlineData(480)]
    public void DetectsInsertedAndDroppedFrames(int change)
    {
        var original = Signal(96000).Select(s => s / 32768f).ToArray();
        const int cut = 48000;
        float[] altered = [.. new float[79], .. original[..cut], .. new float[Math.Max(0, change)],
            .. original[(cut + Math.Max(0, -change))..]];
        Assert.Equal(change, Analyze(original, altered, cut).Shift);
    }
}
