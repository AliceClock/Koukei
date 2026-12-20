using Koukei.Audio;
using Koukei.Mpv;
using LibMpv.Managed.Interop;

namespace Koukei.Application.Tests;

public sealed partial class WasapiPlaybackTests
{
    private sealed record CueProgram(string Album, string Reference, CueTrack[] Tracks, int[] Boundaries);

    [Theory]
    [InlineData("cue-44100.ape", 44100, 2)]
    [InlineData("cue-48000.ape", 48000, 2)]
    [InlineData("tagged-16.flac", 16000, 1)]
    [InlineData("pcm-16.wav", 16000, 1)]
    [Trait("Category", "NativeIntegration")]
    public async Task CueTimelineDecodesExactSourceSamplesAtDifferentOffsets(string file, int rate, int channels)
    {
        using var folder = new TempDirectory("cue-cuts");
        var token = TestContext.Current.CancellationToken;
        var path = Path.Combine(AppContext.BaseDirectory, "Fixtures", file);
        byte[] full = await RenderPcmAsync(folder.Path, path, token);
        int[] cuts = [1, 13, 33, 55, 62, 74, 75, 88, 112, 125, 150, 187, 211, 249, 288];
        foreach (int start in cuts)
        {
            // Derive offsets from the CD clock, including rates not divisible by 75.
            int Offset(int cd) => (int)Math.Round(cd * rate / 75d) * channels * sizeof(short);
            int from = Offset(start), to = Offset(start + 12);
            if (to > full.Length) break;
            var track = new CueTrack("", 1, "", null, null, start, start + 12);
            var timeline = AudioTimeline.Create(new(path) { Cue = track }, token)!;
            var raw = await RenderPcmAsync(folder.Path, path, token, timeline);
            Assert.True(full.AsSpan(from, to - from).SequenceEqual(raw),
                $"{file} at CD frame {start}: expected {to - from} bytes, received {raw.Length}");
        }
    }

    // Build the expected PCM from the original signal, independently of the CUE parser,
    // the APE decoder and the EDL calculation. The two cuts are not codec block boundaries.
    private static CueProgram AuthorProgram(string folder, int rate, string format, string order)
    {
        var left = Signal(4 * rate);
        var right = Signal(4 * rate, 2905);
        var album = format == "wav"
            ? WriteMarker(folder, "disc", rate, left, right, 0, left.Length)
            : Path.Combine(AppContext.BaseDirectory, "Fixtures", $"cue-{rate}.{format}");
        var header = MpvSourceBitDepth.ReadFrames(album, TestContext.Current.CancellationToken);
        Assert.NotNull(header);
        Assert.Equal((rate, 2, 16, (long)left.Length),
            (header.Value.Rate, header.Value.Channels, header.Value.Bits, header.Value.Count));

        var sheet = Path.Combine(folder, "album.cue");
        File.WriteAllText(sheet, $"FILE \"{album}\" WAVE\n" +
            "TRACK 01 AUDIO\nINDEX 01 00:00:00\nTRACK 02 AUDIO\nINDEX 01 00:01:13\nTRACK 03 AUDIO\nINDEX 01 00:02:37\n");
        var parsed = CueSheet.Read(sheet);
        Assert.All(parsed, t => Assert.Equal(album, t.Path));
        int[] offsets = [0, 88 * rate / 75, 187 * rate / 75, left.Length];
        var indices = order.Select(c => c - '1').ToArray();
        var tracks = indices.Select(i => parsed[i].Track).ToArray();
        int[] lengths = indices.Select(i => offsets[i + 1] - offsets[i]).ToArray();
        var boundaries = new int[tracks.Length + 1];
        for (int i = 0; i < tracks.Length; i++) boundaries[i + 1] = boundaries[i] + lengths[i];
        short[] Arrange(short[] original) => indices.SelectMany(i => original[offsets[i]..offsets[i + 1]]).ToArray();
        var reference = WriteMarker(folder, "reference", rate, Arrange(left), Arrange(right), 0, boundaries[^1]);
        return new(album, reference, tracks, boundaries);
    }

    [Theory]
    [InlineData(44100, "ape", "123")]
    [InlineData(48000, "ape", "231")]
    [InlineData(44100, "ape", "212")]
    [InlineData(48000, "ape", "2")]
    [InlineData(44100, "ape", "2")]
    [InlineData(44100, "ape", "3")]
    [InlineData(44100, "ape", "231")]
    [InlineData(44100, "wav", "2")]
    [InlineData(44100, "wav", "3")]
    [Trait("Category", "NativeIntegration")]
    public async Task CueTimelineDecodesExactSourceSamples(int rate, string format, string order)
    {
        using var folder = new TempDirectory("cue-pcm");
        var token = TestContext.Current.CancellationToken;
        var program = AuthorProgram(folder.Path, rate, format, order);
        var timeline = AudioTimeline.Create(new(program.Album)
        {
            Cue = program.Tracks[0],
            Following = program.Tracks.Skip(1).Select(cue =>
                new PreparedAudio(Guid.NewGuid(), program.Album) { Cue = cue }).ToArray()
        }, token);
        Assert.NotNull(timeline);
        var actual = await RenderPcmAsync(folder.Path, program.Album, token, timeline);
        // WriteMarker writes a canonical 44-byte stereo PCM WAV header.
        var expected = File.ReadAllBytes(program.Reference).AsSpan(44);
        Assert.Equal(expected.Length, actual.Length);
        Assert.True(expected.SequenceEqual(actual), $"First differing frame: {expected.CommonPrefixLength(actual) / 4}");
    }

    private static async Task<byte[]> RenderPcmAsync(string folder, string source, CancellationToken token,
        AudioTimeline? timeline = null, string format = "s16", int? outputRate = null)
    {
        var output = Path.Combine(folder, "actual.pcm");
        var options = new Dictionary<string, string>
        {
            ["ao"] = "pcm", ["ao-pcm-file"] = output, ["ao-pcm-waveheader"] = "no",
            ["audio-format"] = format, ["vid"] = "no", ["config"] = "no", ["load-scripts"] = "no", ["idle"] = "yes"
        };
        if (outputRate.HasValue) options["audio-samplerate"] = outputRate.Value.ToString(System.Globalization.CultureInfo.InvariantCulture);
        await using (var session = new MpvPlaybackSession(Guid.NewGuid(), options, []))
        {
            var ended = new TaskCompletionSource<MpvPlaybackEvent>(TaskCreationOptions.RunContinuationsAsynchronously);
            session.EventReceived += (_, e) => { if (e.Id == MpvEventId.EndFile) ended.TrySetResult(e); };
            var filter = timeline?.Preroll is { } lead ? new AudioEffects().Filter(false, overlap: lead) : null;
            await session.CommandAsync(token, AudioTimeline.LoadCommand(source, timeline, "replace", filter, session));
            var eof = await ended.Task.WaitAsync(TimeSpan.FromSeconds(10), token);
            Assert.Equal(MpvEndFileReason.Eof, eof.EndReason);
        }
        return File.ReadAllBytes(output);
    }

    [Theory]
    [InlineData(44100, "ape", "123")]
    [InlineData(48000, "ape", "123")]
    [InlineData(44100, "ape", "231")]
    [InlineData(48000, "ape", "212")]
    [InlineData(44100, "ape", "2")]
    [InlineData(48000, "wav", "231")]
    [Trait("Category", "DeviceAcceptance")]
    [System.Runtime.Versioning.SupportedOSPlatform("windows10.0.20348")]
    public async Task SharedCueMatchesAuthoredPcm(int rate, string format, string order)
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("KOUKEI_GAPLESS_ACCEPTANCE") == "1" &&
            OperatingSystem.IsWindowsVersionAtLeast(10, 0, 20348), "Opt in to quiet process loopback with KOUKEI_GAPLESS_ACCEPTANCE=1.");
        using var folder = new TempDirectory("cue-loopback");
        var token = TestContext.Current.CancellationToken;
        var program = AuthorProgram(folder.Path, rate, format, order);
        var cuts = program.Boundaries;
        var durations = cuts.Zip(cuts.Skip(1), (a, b) => (b - a) / (double)rate).ToArray();
        var reference = await RecordAsync(folder.Path, [program.Reference], true, token);
        var actual = await RecordAsync(folder.Path, Enumerable.Repeat(program.Album, order.Length).ToArray(),
            true, token, expectedDurations: durations, cues: program.Tracks);
        var origin = Array.FindIndex(reference.Left, x => Math.Abs(x) > 1d / 65536);
        Assert.True(origin >= 0);
        var offset = FindLag(reference.Left, actual.Left, origin + 12000, origin + 12000, 48000);
        var checks = new List<Splice>();
        foreach (var cut in cuts[1..^1])
        {
            int frame = origin + (int)Math.Round(cut * 48000d / rate);
            checks.Add(Analyze(reference.Left, actual.Left, frame));
            checks.Add(Analyze(reference.Right, actual.Right, frame));
            TestContext.Current.TestOutputHelper!.WriteLine($"cut={cut} left={checks[^2]} right={checks[^1]}");
        }
        Compare("left", reference.Left, actual.Left);
        Compare("right", reference.Right, actual.Right);
        Assert.All(checks, check => Assert.Equal(0, check.Shift));

        void Compare(string channel, float[] expected, float[] captured)
        {
            static bool Audible(float x) => Math.Abs(x) > 1d / 65536;
            int head = Array.FindIndex(captured, Audible) - Array.FindIndex(expected, Audible) - offset;
            int tail = Array.FindLastIndex(captured, Audible) - Array.FindLastIndex(expected, Audible) - offset;
            double max = 0;
            for (int i = Math.Max(0, -offset); i < Math.Min(expected.Length, captured.Length - offset); i++)
                max = Math.Max(max, Math.Abs(expected[i] - captured[i + offset]));
            TestContext.Current.TestOutputHelper!.WriteLine($"{channel}: head={head} tail={tail} peakError={max:E4}");
            Assert.InRange(head, -1, 1);
            Assert.InRange(tail, -1, 1);
            Assert.InRange(max, 0, 1d / 32768);
        }
    }

    [Theory]
    [InlineData(44100, "ape", "123")]
    [InlineData(48000, "ape", "123")]
    [InlineData(44100, "ape", "231")]
    [InlineData(48000, "ape", "212")]
    [InlineData(44100, "ape", "2")]
    [InlineData(44100, "wav", "123")]
    [InlineData(48000, "wav", "123")]
    [InlineData(48000, "wav", "231")]
    [InlineData(44100, "wav", "212")]
    [Trait("Category", "DeviceAcceptance")]
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public async Task ExclusiveCueMatchesAuthoredPcm(int rate, string format, string order)
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("KOUKEI_EXCLUSIVE_SPLICE") == "1",
            "Opt in with KOUKEI_EXCLUSIVE_SPLICE=1 to open the default device exclusively.");
        using var folder = new TempDirectory("cue-exclusive");
        var program = AuthorProgram(folder.Path, rate, format, order);
        var following = program.Tracks.Skip(1).Select(cue =>
            new PreparedAudio(Guid.NewGuid(), program.Album) { Cue = cue }).ToArray();
        var expected = await ExclusiveChecksums(program.Reference, rate, program.Boundaries[^1], []);
        var actual = await ExclusiveChecksums(program.Album, rate, program.Boundaries[^1], following, program.Tracks[0]);
        Assert.Equal(expected, actual);
    }
}
