using System.Text.RegularExpressions;
using System.Threading.Channels;
using Koukei.Audio;
using Koukei.Mpv;

namespace Koukei.Application.Tests;

public sealed class DsdStreamTests
{
    [Theory]
    [InlineData(352800, null)]
    [InlineData(705600, 352800)]
    [InlineData(1411200, 352800)]
    [InlineData(384000, null)]
    public void OnlyRawDsdReceivesTheHighRateOverride(int rate, int? expected)
    {
        var raw = new MpvSourceBitDepth.AudioFrames("dsf", rate, 2, 1, 8192);
        Assert.Equal(expected, DsdAudio.TargetRate(raw));
        Assert.Equal(expected, DsdAudio.TargetRate(raw with { Format = "dff" }));
        Assert.Null(DsdAudio.TargetRate(raw with { Format = "pcm", Bits = 24 }));
        Assert.Null(DsdAudio.SourceRate("pcm_s24le", rate));
        Assert.Equal(rate * 8, DsdAudio.SourceRate("dsd_lsbf_planar", rate));
        Assert.Null(DsdAudio.SourceRate("dsd_msbf", int.MaxValue));
    }

    internal static string MakeDsf(TempDirectory temp)
    {
        var file = Path.Combine(temp.Path, "first.DSF");
        using (var stream = new BinaryWriter(File.Create(file)))
        {
            stream.Write("DSD "u8);
            stream.Write(28L);
            stream.Write(92L + 8192);
            stream.Write(0L);
            stream.Write("fmt "u8);
            stream.Write(52L);
            foreach (int value in new[] { 1, 0, 2, 2, 5644800, 1 }) stream.Write(value);
            stream.Write(3L * 8);
            stream.Write(4096);
            stream.Write(0);
            stream.Write("data"u8);
            stream.Write(12L + 8192);
            foreach (byte value in new byte[] { 1, 4 })
            {
                stream.Write(new byte[] { value, 0x69, 0x96 });
                stream.Write(new byte[4093]);
            }
        }
        return file;
    }

    [Fact]
    public void AlbumReadsAreByteAccurateAcrossPaddingSeeksAndContainerChanges()
    {
        using var temp = new TempDirectory("dsd-reader");
        var token = TestContext.Current.CancellationToken;
        var file = MakeDsf(temp);
        Assert.Equal(352800, DsdAudio.ExclusiveRate(file, token));
        var dsf = MpvSourceBitDepth.ReadFrames(file, token)!.Value;
        Assert.Equal(3, dsf.Count);
        var album = new DsdAlbum();
        album.Add(file, dsf, 0, 3);
        var dff = Path.Combine(temp.Path, "second.dff");
        using (var single = new DsdAlbum.Reader(album))
        {
            var bytes = new byte[single.Length];
            Assert.Equal(bytes.Length, single.Read(bytes));
            Assert.Equal(new byte[] { 128, 32, 0x96, 0x96, 0x69, 0x69 }, bytes[^6..]);
            File.WriteAllBytes(dff, bytes);
        }
        var next = MpvSourceBitDepth.ReadFrames(dff, token)!.Value;
        Assert.Equal("dff", next.Format);
        Assert.Equal(3, next.Count);
        Assert.Equal(dsf.Rate, next.Rate);
        album.Add(dff, next, 0, 2);
        using (var joined = new DsdAlbum.Reader(album))
        {
            var part = new byte[7];
            Assert.Equal(-1, joined.Seek(-1));
            Assert.Equal(-1, joined.Seek(joined.Length + 1));
            Assert.Equal(joined.Length - 7, joined.Seek(joined.Length - 7));
            Assert.Equal(7, joined.Read(part));
            Assert.Equal(new byte[] { 0x96, 0x69, 0x69, 128, 32, 0x96, 0x96 }, part);
            Assert.Equal(0, joined.Read(part));
            joined.Seek(joined.Length - 10);
            Assert.Equal(7, joined.Read(part));
            Assert.Equal(128, part[0]);
            Assert.Equal(128, part[6]);
        }
        var packed = new DsdAlbum(packDoP: true);
        packed.Add(file, dsf, 0, 3);
        packed.Add(dff, next, 0, 2);
        using (var carrier = packed.OpenReader())
        {
            byte[] words = [0, 0x96, 128, 5, 0, 0x96, 32, 5,
                0, 128, 0x69, 250, 0, 32, 0x69, 250,
                0, 0x69, 0x96, 5, 0, 0x69, 0x96, 5];
            Assert.Equal(80 + words.Length, carrier.Length);
            var bytes = new byte[words.Length];
            for (int i = 0; i <= words.Length; i++)
            {
                Assert.Equal(80 + i, carrier.Seek(80 + i));
                Assert.Equal(words.Length - i, carrier.Read(bytes));
                Assert.Equal(words[i..], bytes[..(words.Length - i)]);
            }
        }
        using (var output = File.OpenWrite(file)) output.SetLength(95);
        using (var output = File.OpenWrite(dff)) output.SetLength(next.DataOffset);
        Assert.Null(DsdAudio.ExclusiveRate(file, token));
        Assert.Null(MpvSourceBitDepth.ReadFrames(dff, token));
    }
}

public sealed partial class WasapiPlaybackTests
{
    private static string HiResRoot()
    {
        var root = Environment.GetEnvironmentVariable("KOUKEI_HIRES_FIXTURES");
        Assert.SkipUnless(Environment.GetEnvironmentVariable("KOUKEI_EXCLUSIVE_SPLICE") == "1" &&
            !string.IsNullOrWhiteSpace(root), "Opt in to exclusive playback and set KOUKEI_HIRES_FIXTURES.");
        return root!;
    }

    private static AudioOutputPreferences HiResDevice(WindowsAudioOutputDeviceCatalog devices)
    {
        var name = Environment.GetEnvironmentVariable("KOUKEI_HIRES_DEVICE");
        var device = string.IsNullOrEmpty(name) ? devices.Resolve("auto") :
            devices.GetDevices().Single(d => d.Name.Contains(name, StringComparison.OrdinalIgnoreCase));
        TestContext.Current.TestOutputHelper!.WriteLine($"Endpoint={device.Name} default={device.IsDefault}");
        return new(device.Id, AudioOutputMode.Exclusive);
    }

    // A second, independent sink lets us compare every byte after mpv packs
    // planar ALAC or resamples DSD. It cannot capture a physical DAC's output.
    [Theory]
    [InlineData(192000, "wav")]
    [InlineData(192000, "flac")]
    [InlineData(192000, "m4a")]
    [InlineData(384000, "wav")]
    [InlineData(384000, "flac")]
    [InlineData(384000, "m4a")]
    [InlineData(64, "dsf")]
    [InlineData(128, "dsf")]
    [InlineData(256, "dsf")]
    [InlineData(64, "dff")]
    [InlineData(128, "dff")]
    [InlineData(256, "dff")]
    [Trait("Category", "DeviceAcceptance")]
    public async Task HighResolutionFinalPcmBytes(int rate, string ext)
    {
        var root = HiResRoot();
        var token = TestContext.Current.CancellationToken;
        using var folder = new TempDirectory("high-resolution");
        bool dsd = ext is "dsf" or "dff";
        string[] files = dsd
            ? [$"dsd{rate}.{ext}", $"dsd{rate}-next.{ext}"]
            : [$"{rate}-0.{ext}", $"{rate}-1.{ext}", $"{rate}-2.{ext}"];
        var source = Path.Combine(root, files[0]);
        var timeline = AudioTimeline.Create(new(source)
        {
            Following = files.Skip(1).Select(f => new PreparedAudio(Guid.NewGuid(), Path.Combine(root, f))).ToArray()
        }, token);
        Assert.Equal(files.Length - 1, timeline?.Remaining);
        var actual = await RenderPcmAsync(folder.Path, source, token, timeline, "s32", DsdAudio.ExclusiveRate(source, token));
        byte[] expected;
        if (dsd)
        {
            var whole = Path.Combine(root, $"dsd{rate}-whole.dff");
            expected = await RenderPcmAsync(folder.Path, whole, token, null, "s32", 352800);
            Assert.InRange(expected.Length / 8, 700000, 720000);
        }
        else
        {
            var raw = File.ReadAllBytes(Path.Combine(root, $"{rate}.s24"));
            expected = new byte[raw.Length / 3 * 4];
            for (int i = 0; i < raw.Length / 3; i++)
                raw.AsSpan(i * 3, 3).CopyTo(expected.AsSpan(i * 4 + 1));
        }
        var equal = expected.AsSpan().CommonPrefixLength(actual);
        TestContext.Current.TestOutputHelper!.WriteLine($"s32 reference={expected.Length} bytes, rendered={actual.Length} bytes, identical={equal} bytes");
        Assert.Equal(expected.Length, actual.Length);
        Assert.Equal(expected.Length, equal);
    }

    [Theory]
    [InlineData(64)]
    [InlineData(128)]
    [InlineData(256)]
    [Trait("Category", "DeviceAcceptance")]
    public async Task HighResolutionDsdAppend(int multiple)
    {
        var root = HiResRoot();
        var token = TestContext.Current.CancellationToken;
        var first = Path.Combine(root, $"dsd{multiple}.dsf");
        var next = new PreparedAudio(Guid.NewGuid(), Path.Combine(root, $"dsd{multiple}-next.dff"));
        var whole = Path.Combine(root, $"dsd{multiple}-whole.dff");
        using var folder = new TempDirectory("dsd-append");
        var audio = MpvSourceBitDepth.ReadFrames(first, token)!.Value;
        var overlap = AudioTimeline.Overlap.Plan(first, null, audio, null, 352800, .25);
        Assert.NotNull(overlap);
        var timeline = AudioTimeline.Create(new(next.Path), token, overlap);
        Assert.NotNull(timeline);
        var expected = await RenderPcmAsync(folder.Path, whole, token, null, "s32", 352800);
        var actual = await RenderPcmAsync(folder.Path, next.Path, token, timeline, "s32", 352800);
        var from = (int)Math.Round(overlap.Cut * 352800) * 8;
        var same = expected.AsSpan(from).CommonPrefixLength(actual);
        TestContext.Current.TestOutputHelper!.WriteLine($"Splice {from / 8}, reference {expected.Length - from} bytes, rendered {actual.Length}, equal {same}");
        Assert.Equal(expected.Length - from, actual.Length);
        Assert.Equal(actual.Length, same);

        using var devices = new WindowsAudioOutputDeviceCatalog();
        var monitor = new OutputTraceFactory(root);
        await using var player = new MpvAudioPlaybackService(new Metadata(), devices, HiResDevice(devices), monitor);
        var ends = Channel.CreateUnbounded<Guid>();
        player.PlaybackEnded += (_, e) => ends.Writer.TryWrite(e.Request.SessionId);
        await player.PlayAsync(new(first) { Gapless = true }, token);
        await Task.Delay(275, token);
        await player.PrepareQueueAsync(player.Output.SessionId, [next], token);
        Assert.Equal(player.Output.SessionId, await ends.Reader.ReadAsync(token).AsTask().WaitAsync(TimeSpan.FromSeconds(6), token));
        Assert.True(await player.TryContinueAsync(next.EntryId, new(next.Path) { Gapless = true }, token));
        Assert.Equal(player.Output.SessionId, await ends.Reader.ReadAsync(token).AsTask().WaitAsync(TimeSpan.FromSeconds(6), token));
        await player.StopAsync(token);
        var lines = File.ReadAllLines(Assert.Single(monitor.Logs));
        Assert.Contains(lines, s => s.Contains("koukei-dsd://"));
        Assert.Single(lines, s => s.Contains("Accepted as") && s.Contains("352800hz (exclusive)"));
        Assert.DoesNotContain(lines, s => s.Contains("underrun", StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData(192000, "wav", false)]
    [InlineData(192000, "flac", false)]
    [InlineData(192000, "m4a", false)]
    [InlineData(384000, "wav", false)]
    [InlineData(384000, "flac", false)]
    [InlineData(384000, "m4a", false)]
    [InlineData(192000, "flac", true)]
    [InlineData(384000, "flac", true)]
    [InlineData(192000, "wav", true)]
    [InlineData(384000, "wav", true)]
    [InlineData(192000, "m4a", true)]
    [InlineData(384000, "m4a", true)]
    [Trait("Category", "DeviceAcceptance")]
    public async Task HighResolutionExclusivePcm(int rate, string ext, bool append)
    {
        var root = HiResRoot();
        var token = TestContext.Current.CancellationToken;
        var log = Path.Combine(root, $"{rate}-{ext}-{append}.log");
        var originals = File.ReadAllBytes(Path.Combine(root, $"{rate}.s24"));
        var files = Enumerable.Range(0, 3).Select(i => Path.Combine(root, $"{rate}-{i}.{ext}")).ToArray();
        var rest = files.Skip(1).Select(path => new PreparedAudio(Guid.NewGuid(), path)).ToArray();
        using var devices = new WindowsAudioOutputDeviceCatalog();
        using var pictures = new MpvThumbnailGenerator();
        using var probe = new MpvMediaProbe(pictures);
        var metadata = new MpvAudioMetadataService(probe, false);
        var source = await metadata.GetMetadataAsync(files[0], token);
        var test = TestContext.Current.TestOutputHelper!;
        test.WriteLine($"Source={source.CodecName} {source.SampleRate} Hz {source.BitsPerSample} bit");
        var monitor = new AppendMonitor(log, "ashowinfo");
        await using (var player = new MpvAudioPlaybackService(metadata, devices, HiResDevice(devices), monitor))
        {
            var ends = Channel.CreateUnbounded<Guid>();
            player.PlaybackEnded += (_, e) => ends.Writer.TryWrite(e.Request.SessionId);
            await player.PlayAsync(new(files[0]) { Gapless = true, Following = append ? [] : rest }, token);
            if (append)
            {
                await Task.Delay(275, token);
                var state = await player.GetPlaybackStateAsync(token);
                test.WriteLine($"Appending at {state.Position:F4}s");
                Assert.InRange(state.Position, .01, .65);
                await player.PrepareQueueAsync(state.SessionId, rest, token);
            }
            var sessions = new HashSet<Guid>();
            for (int i = 0; i < files.Length; i++)
            {
                if (i != 0)
                    Assert.True(await player.TryContinueAsync(rest[i - 1].EntryId,
                        new(files[i]) { Following = rest.Skip(i).ToArray(), Gapless = true }, token));
                var output = player.Output;
                test.WriteLine($"Track {i} decoder={output.Source} API={output.ApiOutput} processing={output.HasSoftwareProcessing}");
                Assert.True(sessions.Add(output.SessionId));
                Assert.Equal(AudioOutputMode.Exclusive, output.EffectiveMode);
                Assert.Equal(rate, output.ApiOutput?.SampleRate);
                Assert.Equal("s32", output.ApiOutput?.SampleFormat);
                Assert.Null(output.DsdRate);
                Assert.Equal(output.SessionId, await ends.Reader.ReadAsync(token).AsTask().WaitAsync(TimeSpan.FromSeconds(6), token));
            }
            Assert.False(player.Output.HasSoftwareProcessing);
        }
        Assert.Equal(1, monitor.Opens);
        Assert.Equal(24, source.BitsPerSample);
        Assert.Equal(rate, source.SampleRate);
        var lines = File.ReadAllLines(log);
        var negotiation = Assert.Single(lines, s => s.Contains("Accepted as") && s.Contains("(exclusive)"));
        test.WriteLine(negotiation);
        Assert.Matches(@"s32 \(32/(24|32) bits\)", negotiation);
        Assert.DoesNotContain(lines, s => s.Contains("underrun", StringComparison.OrdinalIgnoreCase));
        Verify24BitPcm(lines, originals, rate);
    }

    // ashowinfo preserves the filter format. Recreate its per-plane checksums
    // from the authored little-endian 24-bit samples, including every low bit.
    private static void Verify24BitPcm(string[] lines, byte[] raw, int rate)
    {
        var frame = 0;
        var blocks = 0;
        foreach (var line in lines)
        {
            var m = Regex.Match(line, @"fmt:(\w+) .*rate:(\d+) nb_samples:(\d+) checksum:\w+ plane_checksums: \[\s*(\w+)\s*(\w*)");
            if (!m.Success) continue;
            Assert.Equal(rate, int.Parse(m.Groups[2].Value));
            var fmt = m.Groups[1].Value;
            Assert.True(fmt is "s32" or "s32p", line);
            var count = int.Parse(m.Groups[3].Value);
            int planes = fmt == "s32p" ? 2 : 1;
            for (var plane = 0; plane < planes; plane++)
            {
                uint a = 0, b = 0;
                void Add(byte value) { a = (a + value) % 65521; b = (b + a) % 65521; }
                for (var i = 0; i < count; i++)
                    for (int channel = plane; channel < 2; channel += planes)
                    {
                        int index = ((frame + i) * 2 + channel) * 3;
                        Add(0);
                        for (int j = 0; j < 3; j++) Add(index < raw.Length ? raw[index + j] : (byte)0);
                    }
                var expected = (b << 16) | a;
                Assert.True(expected == Convert.ToUInt32(m.Groups[4 + plane].Value, 16),
                    $"Mismatch at frame {frame}, plane {plane}, expected {expected:X8} in {line}");
            }
            blocks++;
            frame += count;
        }
        TestContext.Current.TestOutputHelper!.WriteLine($"PCM blocks={blocks} frames={frame} source={raw.Length/6} tail={frame-raw.Length/6}");
        Assert.Equal(raw.Length / 6 + rate / 10, frame);
    }

    [Theory]
    [InlineData(64, "dsf")]
    [InlineData(64, "dff")]
    [InlineData(128, "dsf")]
    [InlineData(128, "dff")]
    [InlineData(256, "dsf")]
    [InlineData(256, "dff")]
    [Trait("Category", "DeviceAcceptance")]
    public async Task HighResolutionDsd(int multiple, string ext)
    {
        var root = HiResRoot();
        var token = TestContext.Current.CancellationToken;
        var path = Path.Combine(root, $"dsd{multiple}.{ext}");
        using var devices = new WindowsAudioOutputDeviceCatalog();
        using var pictures = new MpvThumbnailGenerator();
        using var probe = new MpvMediaProbe(pictures);
        var metadata = new MpvAudioMetadataService(probe, false);
        var source = await metadata.GetMetadataAsync(path, token);
        var test = TestContext.Current.TestOutputHelper!;
        test.WriteLine($"Source={source.CodecName} {source.SampleRate} Hz {source.BitsPerSample} bit");
        Assert.Equal(44100 * multiple, source.SampleRate);
        Assert.Equal(1, source.BitsPerSample);
        var monitor = new OutputTraceFactory(root);
        await using var player = new MpvAudioPlaybackService(metadata, devices, HiResDevice(devices), monitor);
        var end = new TaskCompletionSource<Guid>(TaskCreationOptions.RunContinuationsAsynchronously);
        player.PlaybackEnded += (_, e) => end.TrySetResult(e.Request.SessionId);
        try { await player.PlayAsync(new(path), token); }
        finally
        {
            test.WriteLine($"Output={player.Output} log={monitor.Logs.FirstOrDefault()}");
        }
        Assert.Equal(AudioOutputMode.Exclusive, player.Output.EffectiveMode);
        Assert.Equal(source.SampleRate, player.Output.DsdRate);
        Assert.True(player.Output.HasSoftwareProcessing);
        Assert.Equal(44100 * multiple / 8, player.Output.Source?.SampleRate);
        Assert.Equal(352800, player.Output.ApiOutput?.SampleRate);
        Assert.Equal(player.Output.SessionId, await end.Task.WaitAsync(TimeSpan.FromSeconds(6), token));
        await player.StopAsync(token);
        var lines = File.ReadAllLines(Assert.Single(monitor.Logs));
        test.WriteLine(Assert.Single(lines, s => s.Contains("Accepted as") && s.Contains("(exclusive)")));
        Assert.DoesNotContain(lines, s => s.Contains("underrun", StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData(64, "dsf")]
    [InlineData(64, "dff")]
    [InlineData(128, "dsf")]
    [InlineData(128, "dff")]
    [InlineData(256, "dsf")]
    [InlineData(256, "dff")]
    [Trait("Category", "DeviceAcceptance")]
    public async Task HighResolutionSpliceDsd(int multiple, string ext)
    {
        var root = HiResRoot();
        var path = Path.Combine(root, $"dsd{multiple}.{ext}");
        var whole = Path.Combine(root, $"dsd{multiple}-whole.dff");
        using var devices = new WindowsAudioOutputDeviceCatalog();
        var endpoint = HiResDevice(devices);
        var next = Path.Combine(root, $"dsd{multiple}-next.{ext}");
        var samples = 2 * (44100 * multiple / 8 / 4096 + 1) * 4096 - 379;
        var expected = await ExclusiveChecksums(whole, 352800, samples, [], endpoint: endpoint);
        var actual = await ExclusiveChecksums(path, 352800, samples, [new(Guid.NewGuid(), next)], endpoint: endpoint);
        Assert.Equal(expected, actual);
    }

    [Fact]
    [Trait("Category", "DeviceAcceptance")]
    public async Task HighResolutionMixedDsdSeekAndReturnToPcm()
    {
        var root = HiResRoot();
        var token = TestContext.Current.CancellationToken;
        using var devices = new WindowsAudioOutputDeviceCatalog();
        var monitor = new OutputTraceFactory(root);
        using var pictures = new MpvThumbnailGenerator();
        using var probe = new MpvMediaProbe(pictures);
        await using var player = new MpvAudioPlaybackService(new MpvAudioMetadataService(probe, false), devices, HiResDevice(devices), monitor);
        var next = new PreparedAudio(Guid.NewGuid(), Path.Combine(root, "dsd128-next.dff"));
        var ends = Channel.CreateUnbounded<Guid>();
        player.PlaybackEnded += (_, e) => ends.Writer.TryWrite(e.Request.SessionId);
        await player.PlayAsync(new(Path.Combine(root, "dsd128.dsf"), StartPaused: true) { Following = [next] }, token);
        Assert.Equal(352800, player.Output.ApiOutput?.SampleRate);
        Assert.Equal(5644800, player.Output.DsdRate);
        await CheckSeek(.45);
        await player.SetPausedAsync(false, token);
        Assert.Equal(player.Output.SessionId, await ends.Reader.ReadAsync(token).AsTask().WaitAsync(TimeSpan.FromSeconds(5), token));
        Assert.True(await player.TryContinueAsync(next.EntryId, new(next.Path), token));
        await player.SetPausedAsync(true, token);
        await CheckSeek(.25);
        await player.SetPausedAsync(false, token);
        Assert.Equal(player.Output.SessionId, await ends.Reader.ReadAsync(token).AsTask().WaitAsync(TimeSpan.FromSeconds(5), token));
        Assert.Single(monitor.Logs);
        await player.PlayAsync(new(Path.Combine(root, "384000-0.flac")), token);
        Assert.Equal(384000, player.Output.ApiOutput?.SampleRate);
        Assert.Null(player.Output.DsdRate);
        Assert.False(player.Output.HasSoftwareProcessing);
        await player.StopAsync(token);

        // The same rates in PCM files must still open natively or be rejected.
        foreach (var rate in new[] { 705600, 1411200 })
        {
            var failure = await Record.ExceptionAsync(() => player.PlayAsync(new(Path.Combine(root, $"strict-{rate}.wav")), token));
            if (failure == null) Assert.Equal(rate, player.Output.ApiOutput?.SampleRate);
            else Assert.Equal(AudioOutputFailureCode.SampleRateMismatch, player.Output.Failure?.Code);
            Assert.Null(player.Output.DsdRate);
            TestContext.Current.TestOutputHelper!.WriteLine($"Strict PCM {rate}: {player.Output}");
        }

        async Task CheckSeek(double position)
        {
            await player.SeekAbsoluteAsync(position, token);
            await Task.Delay(220, token);
            var state = await player.GetPlaybackStateAsync(token);
            TestContext.Current.TestOutputHelper!.WriteLine($"Paused seek {position} -> {state.Position} of {state.Duration}");
            Assert.Equal(AudioPlaybackStatus.Paused, state.Status);
            Assert.InRange(Math.Abs(state.Position - position), 0, .02);
        }
    }
}
