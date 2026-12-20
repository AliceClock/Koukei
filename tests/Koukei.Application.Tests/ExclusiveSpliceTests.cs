using Koukei.Application.Models;
using Koukei.Application.Playback;
using Koukei.Audio;
using Koukei.UI.Services;
using Koukei.Video;
using KoukeiSonar.Exchange;
using Koukei.Mpv;
using System.Text.RegularExpressions;
using System.Threading.Channels;

namespace Koukei.Application.Tests;

public sealed partial class WasapiPlaybackTests
{
    [Theory]
    [InlineData(44100)]
    [InlineData(48000)]
    [InlineData(96000)]
    [InlineData(192000)]
    [Trait("Category", "DeviceAcceptance")]
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public async Task ExclusiveSpliceChecksumsMatchWholeFile(int rate)
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("KOUKEI_EXCLUSIVE_SPLICE") == "1",
            "Opt in with KOUKEI_EXCLUSIVE_SPLICE=1 to open the default device exclusively.");
        using var folder = new TempDirectory("exclusive-splice");
        var left = Signal(2 * rate);
        var right = Signal(2 * rate, seed: 221);
        var cut = rate + 137;
        var whole = Write("reference", 0, left.Length);
        var a = Write("a", 0, cut);
        var b = Write("b", cut, left.Length);
        var expected = await ExclusiveChecksums(whole, rate, left.Length, []);
        var actual = await ExclusiveChecksums(a, rate, left.Length, [new(Guid.NewGuid(), b)]);
        Assert.Equal(expected, actual);

        string Write(string name, int start, int end) =>
            WriteMarker(folder.Path, name, rate, left, right, start, end);
    }

    [Theory]
    [InlineData("mp3-44100")]
    [InlineData("aac-48000")]
    [InlineData("lossless-flac16")]
    [InlineData("lossless-flac24")]
    [InlineData("lossless-alac16")]
    [InlineData("lossless-alac24")]
    [InlineData("lossless-wv24")]
    [InlineData("lossless-aiff24")]
    [InlineData("lossless-mixed")]
    [InlineData("lossless-long-alac")]
    [Trait("Category", "DeviceAcceptance")]
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public async Task ExclusiveEncodedChecksumsMatchDecodedTracks(string album)
    {
        var variable = album.StartsWith("lossless-", StringComparison.Ordinal)
            ? "KOUKEI_LOSSLESS_FIXTURES" : "KOUKEI_GAPLESS_FIXTURES";
        var fixtures = Environment.GetEnvironmentVariable(variable);
        Assert.SkipUnless(Environment.GetEnvironmentVariable("KOUKEI_EXCLUSIVE_SPLICE") == "1" &&
            !string.IsNullOrWhiteSpace(fixtures), $"Set KOUKEI_EXCLUSIVE_SPLICE=1 and {variable}.");
        var folder = Path.Combine(fixtures!, album);
        var tracks = Directory.GetFiles(folder, "track-*").Order().ToArray();
        var frames = File.ReadAllText(Path.Combine(folder, "frames.txt")).Split(' ').Select(int.Parse).ToArray();
        Assert.Equal(tracks.Length + 1, frames.Length);
        var expected = await ExclusiveChecksums(Path.Combine(folder, "reference.wav"), frames[0], frames[^1], []);
        var actual = await ExclusiveChecksums(tracks[0], frames[0], frames[^1],
            tracks.Skip(1).Select(path => new PreparedAudio(Guid.NewGuid(), path)).ToArray());
        Assert.Equal(expected, actual);
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static async Task<string[]> ExclusiveChecksums(string path, int rate, int samples,
        PreparedAudio[] following, CueTrack? firstCue = null, AudioOutputPreferences? endpoint = null)
    {
        var token = TestContext.Current.CancellationToken;
        using var folder = new TempDirectory("exclusive-checksums");
        using var devices = new WindowsAudioOutputDeviceCatalog();
        var log = Path.Combine(folder.Path, "pcm.log");
        var monitor = new ChecksumFactory(log);
        await using (var service = new MpvAudioPlaybackService(new Metadata(), devices, endpoint ?? new(Mode: AudioOutputMode.Exclusive), monitor))
        {
            var ends = Channel.CreateUnbounded<Guid>();
            service.PlaybackEnded += (_, args) => ends.Writer.TryWrite(args.Request.SessionId);
            await service.PlayAsync(new(path) { Cue = firstCue, Following = following }, token);
            var first = service.Output;
            TestContext.Current.TestOutputHelper!.WriteLine($"exclusive {rate} {first.ApiOutput} {first.Status}");
            Assert.Equal(AudioOutputMode.Exclusive, first.EffectiveMode);
            Assert.Equal(rate, first.ApiOutput?.SampleRate);
            var firstTimeout = TimeSpan.FromSeconds(6 + (following.Length == 0 ? samples / rate : 0));
            Assert.Equal(first.SessionId, await ends.Reader.ReadAsync(token).AsTask().WaitAsync(firstTimeout, token));
            var sessions = new HashSet<Guid> { first.SessionId };
            foreach (var next in following)
            {
                Assert.True(await service.TryContinueAsync(next.EntryId, new(next.Path) { Cue = next.Cue }, token));
                Assert.True(sessions.Add(service.Output.SessionId));
                Assert.Equal(service.Output.SessionId, await ends.Reader.ReadAsync(token).AsTask().WaitAsync(TimeSpan.FromSeconds(6), token));
            }
            Assert.Equal(AudioOutputMode.Exclusive, service.Output.EffectiveMode);
            Assert.Equal(AudioOutputStatus.Ready, service.Output.Status);
        }
        var lines = File.ReadAllLines(log);
        // Observe the last filter's PCM before WASAPI. Windows does not
        // expose exclusive audio through the shared loopback endpoint.
        var checksums = lines.Select(line => Regex.Match(line, @"nb_samples:(\d+) checksum:([0-9A-Fa-f]+)"))
            .Where(match => match.Success).ToArray();
        TestContext.Current.TestOutputHelper!.WriteLine($"exclusive {rate}: {checksums.Length} PCM blocks");
        Assert.DoesNotContain(lines, line => line.Contains("underrun", StringComparison.OrdinalIgnoreCase));
        Assert.Single(lines, line => line.Contains("Accepted as") && line.Contains("(exclusive)"));
        var frames = checksums.Sum(m => int.Parse(m.Groups[1].Value));
        TestContext.Current.TestOutputHelper!.WriteLine($"PCM frames={frames}, source={samples}, padding={frames - samples}");
        Assert.True(frames >= samples);
        return checksums.Select(m => m.Value).ToArray();
    }

    [Theory]
    [InlineData(44100, false, 1)]
    [InlineData(48000, false, 2)]
    [InlineData(96000, true, 1)]
    [Trait("Category", "DeviceAcceptance")]
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public async Task ExclusiveAppendKeepsAllSamples(int rate, bool fixedRate, int initial)
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("KOUKEI_EXCLUSIVE_SPLICE") == "1",
            "Opt in with KOUKEI_EXCLUSIVE_SPLICE=1.");
        var token = TestContext.Current.CancellationToken;
        using var temp = new TempDirectory("exclusive-append");
        var left = Signal(rate * 3);
        var right = Signal(left.Length, 128);
        int[] cuts = [0, rate + 139, rate * 2 + 89, left.Length];
        var queue = cuts.Zip(cuts.Skip(1), (a, b) => new PlaybackQueueEntry(null, a.ToString(),
            WriteMarker(temp.Path, a.ToString(), rate, left, right, a, b), MediaLibraryItemKind.Audio)).ToArray();
        using var devices = new WindowsAudioOutputDeviceCatalog();
        var log = Path.Combine(temp.Path, "append.log");
        var monitor = new AppendMonitor(log);
        await using var player = new MpvAudioPlaybackService(new Metadata(), devices, new(Mode: AudioOutputMode.Exclusive), monitor);
        await using var video = new MpvVideoPlaybackService();
        using var options = new PlayerOptionStore(temp.Path);
        await options.UpdateAsync(o => o with { Gapless = true, FixedExclusiveRate = fixedRate });
        var history = new PlayerHistory(new PlaybackExchange(temp.Path), options, temp.Path);
        var coordinator = new PlaybackCoordinator(player, video, history, new PlaybackCoordinatorTests.Presentation(),
            new PlaybackCoordinatorTests.Preferences(), options);
        var ended = Channel.CreateUnbounded<(string Path, AudioOutputSnapshot Output)>();
        player.PlaybackEnded += (_, args) => ended.Writer.TryWrite((args.Request.FilePath, player.Output));
        await coordinator.PlayPlaylistAsync(queue[..initial], 0, token);
        await Task.Delay(350, token);
        var before = await player.GetPlaybackStateAsync(token);
        Assert.InRange(before.Position, .01, .9);
        await coordinator.EnqueuePlaylistAsync(queue[initial..], token);
        Assert.Equal(before.SessionId, player.Output.SessionId);
        foreach (var item in queue)
        {
            var result = await ended.Reader.ReadAsync(token).AsTask().WaitAsync(TimeSpan.FromSeconds(6), token);
            Assert.Equal(item.FilePath, result.Path);
            Assert.Equal(AudioOutputMode.Exclusive, result.Output.EffectiveMode);
            Assert.Equal(AudioOutputStatus.Ready, result.Output.Status);
            Assert.Equal(rate, result.Output.ApiOutput?.SampleRate);
        }
        await coordinator.StopAllAsync(token);
        Assert.Equal(1, monitor.Opens);
        var lines = File.ReadAllLines(log);
        Assert.DoesNotContain(lines, line => line.Contains("underrun", StringComparison.OrdinalIgnoreCase));
        Assert.Single(lines, line => line.Contains("Accepted as") && line.Contains("(exclusive)"));
        var blocks = lines.Select(line => Regex.Match(line, @"nb_samples:(\d+) checksum:([0-9A-Fa-f]+)"))
            .Where(match => match.Success).ToArray();
        int frames = 0;
        foreach (var block in blocks)
        {
            // ashowinfo's packed S16 checksum uses Adler-32 with initial value zero.
            // Compare each variable-sized block to the independent source, including
            // the exact point where a filter change could drop or repeat samples.
            uint a = 0, b = 0;
            void Byte(byte value) { a = (a + value) % 65521; b = (b + a) % 65521; }
            void Sample(short value) { Byte((byte)value); Byte((byte)(value >> 8)); }
            var count = int.Parse(block.Groups[1].Value);
            for (int i = 0; i < count; i++, frames++)
            {
                Sample(frames < left.Length ? left[frames] : (short)0);
                Sample(frames < right.Length ? right[frames] : (short)0);
            }
            var expected = (b << 16) | a;
            Assert.True(expected == Convert.ToUInt32(block.Groups[2].Value, 16),
                $"PCM divergence at block [{frames-count},{frames}): {block.Value}, expected={expected:X8}");
        }
        TestContext.Current.TestOutputHelper!.WriteLine($"Exclusive {rate} initial={initial} fixed={fixedRate} " +
            $"appendAt={before.Position:F3} source={left.Length} padding={frames-left.Length} blocks={blocks.Length} opens=1");
        Assert.Equal(left.Length + rate / 10, frames);
    }

    private sealed class AppendMonitor(string log, string probe = "aformat=sample_fmts=s16,ashowinfo") : IAudioNativeSessionFactory
    {
        public int Opens { get; private set; }
        public IMpvPlaybackSession Create(Guid id, IReadOnlyDictionary<string, string> options, IEnumerable<string> properties)
        {
            Opens++;
            var settings = new Dictionary<string, string>(options)
            {
                ["log-file"] = log, ["msg-level"] = "ffmpeg=info", ["af"] = Tap(options["af"])
            };
            return new MonitoredSession(new MpvPlaybackSession(id, settings, properties), Tap);
        }

        private string Tap(string filters) => (filters.Length == 0 ? "" : filters + ",") +
            $"lavfi=[{probe}]";

        private sealed class MonitoredSession(IMpvPlaybackSession inner, Func<string, string> tap) : IMpvPlaybackSession
        {
            public Guid SessionId => inner.SessionId;
            public event EventHandler<MpvPlaybackEvent>? EventReceived
            {
                add => inner.EventReceived += value;
                remove => inner.EventReceived -= value;
            }
            public string? Read(string property) => inner.Read(property);
            public Task CommandAsync(CancellationToken cancellationToken = default, params string[] arguments) =>
                inner.CommandAsync(cancellationToken, arguments is ["set", "af", var filters]
                    ? ["set", "af", tap(filters)] : arguments);
            public ValueTask DisposeAsync() => inner.DisposeAsync();
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [Trait("Category", "DeviceAcceptance")]
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public async Task ExclusiveRateChangesRespectConversionPreference(bool convert, bool append = false)
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("KOUKEI_EXCLUSIVE_SPLICE") == "1",
            "Opt in with KOUKEI_EXCLUSIVE_SPLICE=1 to open the default device exclusively.");
        var token = TestContext.Current.CancellationToken;
        using var folder = new TempDirectory("exclusive-switch");
        int[] rates = [44100, 48000, 96000, 44100];
        var entries = rates.Select((rate, i) =>
        {
            var file = Path.Combine(folder.Path, $"source-{i}.wav");
            NativePlaybackTests.WriteWave(file, rate, 2, i == 1 ? 4 : 1);
            return new PlaybackQueueEntry(null, Path.GetFileName(file), file, MediaLibraryItemKind.Audio);
        }).ToArray();
        using var devices = new WindowsAudioOutputDeviceCatalog();
        var monitor = new OutputTraceFactory(folder.Path);
        await using var player = new MpvAudioPlaybackService(new Metadata(), devices, new(Mode: AudioOutputMode.Exclusive), monitor);
        await using var video = new MpvVideoPlaybackService();
        using var options = new PlayerOptionStore(folder.Path);
        await options.UpdateAsync(o => o with { Gapless = true, FixedExclusiveRate = convert });
        var history = new PlayerHistory(new PlaybackExchange(folder.Path), options, folder.Path);
        var coordinator = new PlaybackCoordinator(player, video, history, new PlaybackCoordinatorTests.Presentation(),
            new PlaybackCoordinatorTests.Preferences(), options);
        var ended = Channel.CreateUnbounded<(AudioOutputSnapshot Output, long Time)>();
        var ready = new System.Collections.Concurrent.ConcurrentDictionary<Guid, long>();
        player.OutputChanged += (_, _) =>
        {
            var output = player.Output;
            if (output.Status == AudioOutputStatus.Ready) ready.TryAdd(output.SessionId, Environment.TickCount64);
            if (output.Status == AudioOutputStatus.Failed) ended.Writer.TryComplete(new InvalidOperationException(output.Failure?.Detail));
        };
        player.PlaybackEnded += (_, _) => ended.Writer.TryWrite((player.Output, Environment.TickCount64));
        await coordinator.PlayPlaylistAsync(append ? entries[..1] : entries, 0, token);
        if (append)
        {
            await Task.Delay(300, token);
            var before = await player.GetPlaybackStateAsync(token);
            Assert.InRange(before.Position, .01, .9);
            await coordinator.EnqueuePlaylistAsync(entries[1..], token);
            Assert.Equal(before.SessionId, player.Output.SessionId);
        }
        long? previous = null;
        foreach (var rate in rates)
        {
            var (output, time) = await ended.Reader.ReadAsync(token).AsTask().WaitAsync(TimeSpan.FromSeconds(6), token);
            Assert.Equal(AudioOutputMode.Exclusive, output.EffectiveMode);
            TestContext.Current.TestOutputHelper!.WriteLine($"exclusive conversion={convert} source={output.Source?.SampleRate} output={output.ApiOutput?.SampleRate}");
            Assert.Equal(convert ? rates[0] : rate, output.ApiOutput?.SampleRate);
            Assert.Equal(rate, output.Source?.SampleRate);
            if (convert && rate != rates[0]) Assert.True(output.HasSoftwareProcessing);

            if (!convert && previous is { } last)
                TestContext.Current.TestOutputHelper!.WriteLine($"exclusive {rate} prior EOF to ready: {ready[output.SessionId] - last} ms");
            previous = time;
        }
        await coordinator.StopAllAsync(token);
        Assert.Equal(convert ? 1 : entries.Length, monitor.Logs.Count);
        foreach (var log in monitor.Logs)
        {
            var lines = File.ReadAllLines(log);
            Assert.Single(lines, line => line.Contains("Accepted as") && line.Contains("(exclusive)"));
            Assert.DoesNotContain(lines, line => line.Contains("underrun", StringComparison.OrdinalIgnoreCase));
        }
    }

    private sealed class OutputTraceFactory(string folder) : IAudioNativeSessionFactory
    {
        public List<string> Logs { get; } = [];
        public IMpvPlaybackSession Create(Guid id, IReadOnlyDictionary<string, string> options, IEnumerable<string> properties)
        {
            var log = Path.Combine(folder, $"{id}.log");
            Logs.Add(log);
            return new MpvPlaybackSession(id, new Dictionary<string, string>(options) { ["log-file"] = log }, properties);
        }
    }

    private sealed class ChecksumFactory(string log) : IAudioNativeSessionFactory
    {
        public IMpvPlaybackSession Create(Guid id, IReadOnlyDictionary<string, string> options, IEnumerable<string> properties)
        {
            var settings = new Dictionary<string, string>(options)
            {
                ["log-file"] = log,
                ["msg-level"] = "ffmpeg=info",
                ["af"] = options["af"] + ",lavfi=[aformat=sample_fmts=flt,asetnsamples=n=512:p=0,ashowinfo]"
            };
            return new MpvPlaybackSession(id, settings, properties);
        }
    }
}
