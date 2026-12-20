using Koukei.Audio;
using Koukei.Mpv;
using System.Threading.Channels;

namespace Koukei.Application.Tests;

public sealed partial class WasapiPlaybackTests
{
    private static string DopRoot()
    {
        var root = Environment.GetEnvironmentVariable("KOUKEI_DOP_CHECK");
        Assert.SkipUnless(!string.IsNullOrWhiteSpace(root) &&
            !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("KOUKEI_HIRES_DEVICE")),
            "Select a DoP-capable DAC explicitly and isolate its analog outputs first.");
        return root!;
    }

    [Theory]
    [InlineData(64)]
    [InlineData(128)]
    [InlineData(256)]
    [Trait("Category", "DeviceAcceptance")]
    public async Task DoPCarrierBytes(int multiple)
    {
        var root = HiResRoot();
        var token = TestContext.Current.CancellationToken;
        using var temp = new TempDirectory("dop-words");
        var first = Path.Combine(root, $"dsd{multiple}.dsf");
        var next = new PreparedAudio(Guid.NewGuid(), Path.Combine(root, $"dsd{multiple}-next.dff"));
        var timeline = AudioTimeline.Create(new(first) { Following = [next] }, token, transport: DsdTransport.PackedDoP);
        Assert.Equal(1, timeline?.Remaining);
        var bytes = await RenderPcmAsync(temp.Path, first, token, timeline, "s32");
        var whole = Path.Combine(root, $"dsd{multiple}-whole.dff");
        var format = MpvSourceBitDepth.ReadFrames(whole, token)!.Value;
        var raw = File.ReadAllBytes(whole).AsSpan((int)format.DataOffset);
        Assert.Equal((raw.Length + 3) / 4 * 8, bytes.Length);
        for (int j = 0; j < bytes.Length; j += 4)
        {
            int i = (j / 8) * 4 + j / 4 % 2;
            int expected = ((j / 8 % 2 == 0 ? 5 : 250) << 24) | (raw[i] << 16) |
                ((i + 2 < raw.Length ? raw[i + 2] : 0x69) << 8);
            if (BitConverter.ToInt32(bytes, j) != expected)
                Assert.Fail($"Invalid carrier word {j/4} at {multiple}x DSD");
        }
        TestContext.Current.TestOutputHelper!.WriteLine($"{bytes.Length / 8} frames, {raw.Length} DSD bytes verified.");
    }

    [Theory]
    [InlineData(64)]
    [InlineData(128)]
    [InlineData(256)]
    [Trait("Category", "DeviceAcceptance")]
    public async Task DoPAppendHalfFrameBytes(int multiple)
    {
        var root = HiResRoot();
        var token = TestContext.Current.CancellationToken;
        using var temp = new TempDirectory("dop-cut");
        var first = Path.Combine(root, $"dsd{multiple}-next.dff");
        var next = new PreparedAudio(Guid.NewGuid(), Path.Combine(root, $"dsd{multiple}.dsf"));
        var full = AudioTimeline.Create(new(first) { Following = [next] }, token, transport: DsdTransport.PackedDoP)!;
        var expected = await RenderPcmAsync(temp.Path, first, token, full, "s32");
        var one = AudioTimeline.Create(new(first), token, transport: DsdTransport.PackedDoP)!;
        var two = AudioTimeline.Create(new(next.Path), token, transport: DsdTransport.PackedDoP)!;
        two.ContinueMarkers(one);
        Assert.NotNull(two.CarrierCut);
        var output = Path.Combine(temp.Path, "append.pcm");
        var options = new Dictionary<string, string>
        {
            ["ao"] = "pcm", ["ao-pcm-file"] = output, ["ao-pcm-waveheader"] = "no",
            ["vid"] = "no", ["config"] = "no", ["load-scripts"] = "no", ["idle"] = "yes", ["pause"] = "yes"
        };
        DsdAudio.Configure(options, DsdTransport.PackedDoP);
        await using (var session = new MpvPlaybackSession(Guid.NewGuid(), options, []))
        {
            var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            int ends = 0;
            session.EventReceived += (_, e) =>
            {
                if (e.Id == LibMpv.Managed.Interop.MpvEventId.FileLoaded) ready.TrySetResult();
                if (e.Id == LibMpv.Managed.Interop.MpvEventId.EndFile && ++ends == 2) done.TrySetResult();
            };
            await session.CommandAsync(token, AudioTimeline.LoadCommand(first, one, "replace", native: session));
            await ready.Task.WaitAsync(TimeSpan.FromSeconds(6), token);
            await session.CommandAsync(token, AudioTimeline.LoadCommand(next.Path, two, "append", native: session));
            await session.CommandAsync(token, "set", "gapless-audio", "yes");
            await session.CommandAsync(token, "set", "file-local-options/end",
                two.CarrierCut.Value.ToString("R", System.Globalization.CultureInfo.InvariantCulture));
            await session.CommandAsync(token, "set", "pause", "no");
            await done.Task.WaitAsync(TimeSpan.FromSeconds(10), token);
        }
        var actual = File.ReadAllBytes(output);
        int same = expected.AsSpan().CommonPrefixLength(actual);
        TestContext.Current.TestOutputHelper!.WriteLine($"DSD{multiple} reference={expected.Length}, appended={actual.Length}, equal={same}");
        Assert.Equal(expected.Length, actual.Length);
        Assert.Equal(expected.Length, same);
    }

    [Theory]
    [InlineData(64, false)]
    [InlineData(128, false)]
    [InlineData(256, false)]
    [InlineData(64, true)]
    [InlineData(128, true)]
    [InlineData(256, true)]
    [InlineData(512, false)]
    [InlineData(512, true)]
    [Trait("Category", "DeviceAcceptance")]
    public async Task DoPExclusiveAlbum(int multiple, bool append)
    {
        var folder = DopRoot();
        var root = HiResRoot();
        var token = TestContext.Current.CancellationToken;
        using var devices = new WindowsAudioOutputDeviceCatalog();
        var endpointId = HiResDevice(devices);
        bool convert = !DsdAudio.Routes.Any(route => devices.SupportsCarrier(endpointId.DeviceId, multiple * 44100 / 16, DsdAudio.ValidBits(route)));
        var endpoint = endpointId with { DsdMode = convert ? DsdOutputMode.Auto : DsdOutputMode.DoP };
        var monitor = new OutputTraceFactory(folder);
        await using var player = new MpvAudioPlaybackService(new Metadata(), devices, endpoint, monitor);
        var ends = Channel.CreateUnbounded<Guid>();
        player.PlaybackEnded += (_, e) => ends.Writer.TryWrite(e.Request.SessionId);
        var first = Path.Combine(root, $"dsd{multiple}.dsf");
        var next = new PreparedAudio(Guid.NewGuid(), Path.Combine(root, $"dsd{multiple}-next.dff"));
        if (append && !convert)
        {
            // Exercise the harder order on the DAC. The first file now ends
            // with one DSD byte per channel left over for the next word.
            (first, next) = (next.Path, next with { Path = first });
        }
        await player.PlayAsync(new(first) { Gapless = true, Following = append ? [] : [next] }, token);
        var rate = convert ? 352800 : multiple * 44100 / 16;
        var output = player.Output;
        Assert.Equal(!convert, output.IsDoP);
        Assert.Equal(convert, output.DsdFallback);
        Assert.Equal(convert, output.HasSoftwareProcessing);
        Assert.Equal(rate, output.ApiOutput?.SampleRate);
        if (append)
        {
            await Task.Delay(250, token);
            await player.PrepareQueueAsync(output.SessionId, [next], token);
        }
        Assert.Equal(append ? MpvAudioPlaybackService.ContinuityStatus.Queued : MpvAudioPlaybackService.ContinuityStatus.Timeline,
            player.Continuity(output.SessionId));
        Assert.Equal(output.SessionId, await ends.Reader.ReadAsync(token).AsTask().WaitAsync(TimeSpan.FromSeconds(6), token));
        Assert.True(await player.TryContinueAsync(next.EntryId, new(next.Path) { Gapless = true }, token));
        Assert.NotEqual(output.SessionId, player.Output.SessionId);
        Assert.Equal(!convert, player.Output.IsDoP);
        Assert.Equal(player.Output.SessionId, await ends.Reader.ReadAsync(token).AsTask().WaitAsync(TimeSpan.FromSeconds(6), token));
        await player.StopAsync(token);
        var path = Assert.Single(monitor.Logs);
        var lines = File.ReadAllLines(path);
        var accepted = Assert.Single(lines, line => line.Contains("Accepted as") && line.Contains("(exclusive)"));
        TestContext.Current.TestOutputHelper!.WriteLine($"{path} {output.Transport} {accepted}");
        Assert.Contains($"{rate}hz", accepted);
        if (output.Transport == DsdTransport.PackedDoP)
        {
            Assert.Contains("(32/32 bits)", accepted);
            Assert.Contains(lines, s => s.Contains("[convert] (disabled)"));
            Assert.Contains(lines, s => s.Contains("[userspeed] (disabled)"));
        }
        Assert.DoesNotContain(lines, s => s.Contains("underrun", StringComparison.OrdinalIgnoreCase));
    }

    // Run separately, with the DAC isolated and an observer at the front panel.
    [Fact]
    [Trait("Category", "DeviceAcceptance")]
    public async Task DoPIndicatorSequence()
    {
        var folder = DopRoot();
        var root = HiResRoot();
        Assert.SkipUnless(Environment.GetEnvironmentVariable("KOUKEI_DOP_LEDS") == "1", "Requires a human observer.");
        var token = TestContext.Current.CancellationToken;
        bool interactive = Environment.GetEnvironmentVariable("KOUKEI_DOP_PROMPT") == "1";
        var status = Path.Combine(folder, interactive ? "led-observer.txt" : "led-status.txt");
        using var devices = new WindowsAudioOutputDeviceCatalog();
        var monitor = new OutputTraceFactory(folder);
        var endpoint = HiResDevice(devices) with { DsdMode = DsdOutputMode.DoP };
        await using var player = new MpvAudioPlaybackService(new Metadata(), devices, endpoint, monitor);
        var ends = Channel.CreateUnbounded<Guid>();
        player.PlaybackEnded += (_, e) => ends.Writer.TryWrite(e.Request.SessionId);
        File.WriteAllText(status, "Ready\n");
        foreach (int factor in new[] { 64, 128, 256 })
        {
            var first = Path.Combine(root, $"dsd{factor}.dsf");
            var next = Path.Combine(root, $"dsd{factor}-next.dff");
            if (interactive)
            {
                File.AppendAllText(status, $"{DateTimeOffset.Now:O} waiting for DSD{factor}\n");
                string name = devices.Resolve(endpoint.DeviceId).Name;
                int answer = MessageBoxW(0, $"{name}\n\n下一档为 DSD{factor}，约 30 秒。请保持耳机与功放断开，硬件音量最低。\n\n准备看指示灯时点「确定」。请记录稳定时的颜色，以及曲间是否闪回白色。\n点「取消」停止本轮测试。",
                    $"Koukei · DSD{factor} 指示灯测试", 0x10000 | 0x40 | 1);
                Assert.True(answer == 1, "Observer stopped the test before playback.");
            }
            var tracks = Enumerable.Range(1, interactive ? 29 : 19).Select(i => new PreparedAudio(Guid.NewGuid(), i % 2 != 0 ? next : first)).ToArray();
            await player.PlayAsync(new(first) { Gapless = true, Following = tracks }, token);
            Assert.True(player.Output.IsDoP);
            File.AppendAllText(status, $"{DateTimeOffset.Now:O} DSD{factor} {player.Output.Transport} {player.Output.ApiOutput}\n");
            for (int i = 0; i <= tracks.Length; i++)
            {
                Assert.Equal(player.Output.SessionId, await ends.Reader.ReadAsync(token).AsTask().WaitAsync(TimeSpan.FromSeconds(6), token));
                if (i == tracks.Length) break;
                Assert.True(await player.TryContinueAsync(tracks[i].EntryId,
                    new(tracks[i].Path) { Gapless = true, Following = tracks[(i + 1)..] }, token));
                Assert.True(player.Output.IsDoP);
            }
            await player.StopAsync(token);
            File.AppendAllText(status, $"{DateTimeOffset.Now:O} stopped\n");
            await Task.Delay(1800, token);
        }
        Assert.Equal(3, monitor.Logs.Count);
        foreach (var path in monitor.Logs)
        {
            var lines = File.ReadAllLines(path);
            var accepted = Assert.Single(lines, line => line.Contains("Accepted as") && line.Contains("(exclusive)"));
            TestContext.Current.TestOutputHelper!.WriteLine($"{path} {accepted}");
            Assert.DoesNotContain(lines, line => line.Contains("underrun", StringComparison.OrdinalIgnoreCase));
        }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll", ExactSpelling = true, CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern int MessageBoxW(nint parent, string text, string caption, uint flags);

    [Theory]
    [InlineData(64)]
    [InlineData(128)]
    [InlineData(256)]
    [Trait("Category", "DeviceAcceptance")]
    public async Task DoPPausedSeekAndMutedFallback(int multiple)
    {
        var folder = DopRoot();
        var root = HiResRoot();
        var token = TestContext.Current.CancellationToken;
        using var devices = new WindowsAudioOutputDeviceCatalog();
        var endpoint = HiResDevice(devices) with { DsdMode = DsdOutputMode.Auto };
        var capture = new OutputTraceFactory(folder);
        await using var player = new MpvAudioPlaybackService(new Metadata(), devices, endpoint, capture);
        var file = Path.Combine(root, $"dsd{multiple}.dff");
        await player.SetMutedAsync(true, token);
        await player.SetVolumeAsync(27, token);
        await player.PlayAsync(new(file, StartPaused: true), token);
        Assert.True(player.Output.DsdFallback);
        Assert.Equal(352800, player.Output.ApiOutput?.SampleRate);
        Assert.True((await player.GetPlaybackStateAsync(token)).IsMuted);
        await player.SetMutedAsync(false, token);
        await player.SetSpeedAsync(1.25, token);
        await player.ApplyEffectsAsync(new(2, 2, 0, -2), token);
        await player.RetryOutputAsync(null, token);
        Assert.True(player.Output.IsDoP);
        await player.SeekAbsoluteAsync(.37, token);
        await Task.Delay(175, token);
        var state = await player.GetPlaybackStateAsync(token);
        Assert.Equal(AudioPlaybackStatus.Paused, state.Status);
        Assert.True(state.IsDoP && !player.Output.HasSoftwareProcessing);
        Assert.Equal(1, state.Speed);
        Assert.InRange(state.Position, .36, .38);
        await player.SetPausedAsync(false, token);
        await Task.Delay(210, token);
        await player.SetPausedAsync(true, token);
        await Task.Delay(90, token);
        state = await player.GetPlaybackStateAsync(token);
        Assert.InRange(state.Position, .45, .9);
        await player.SetOutputPreferencesAsync(endpoint with { DsdMode = DsdOutputMode.Pcm }, token);
        await Task.Delay(150, token);
        var restored = await player.GetPlaybackStateAsync(token);
        TestContext.Current.TestOutputHelper!.WriteLine($"DSD{multiple} position {state.Position} -> PCM {restored.Position}, volume {restored.Volume}, speed {restored.Speed}");
        Assert.Equal(AudioPlaybackStatus.Paused, restored.Status);
        Assert.InRange(Math.Abs(restored.Position - state.Position), 0, .04);
        Assert.Equal(1.25, restored.Speed);
        Assert.Equal(27, restored.Volume);
        Assert.False(restored.IsDoP || player.Output.DsdFallback);
        Assert.True(player.Output.HasSoftwareProcessing);
    }

    [Fact]
    [Trait("Category", "DeviceAcceptance")]
    public void DoPDeviceFormats()
    {
        DopRoot();
        using var devices = new WindowsAudioOutputDeviceCatalog();
        var endpoint = HiResDevice(devices);
        foreach (var rate in new[] { 176400, 352800, 705600, 1411200 })
        {
            var native = devices.SupportsCarrier(endpoint.DeviceId, rate, 24);
            var full = devices.SupportsCarrier(endpoint.DeviceId, rate, 32);
            TestContext.Current.TestOutputHelper!.WriteLine($"WASAPI exclusive {rate} Hz 32/24={native}, 32/32={full}");
        }
    }

    [Theory]
    [InlineData(64)]
    [InlineData(128)]
    [InlineData(256)]
    [InlineData(512)]
    [Trait("Category", "DeviceAcceptance")]
    public async Task DoPAutomaticWhenUnavailable(int multiple)
    {
        var folder = DopRoot();
        var root = HiResRoot();
        var token = TestContext.Current.CancellationToken;
        using var devices = new WindowsAudioOutputDeviceCatalog();
        var endpoint = HiResDevice(devices) with { DsdMode = DsdOutputMode.Auto };
        var rate = multiple * 44100 / 16;
        var capture = new OutputTraceFactory(folder);
        using var pictures = new MpvThumbnailGenerator();
        using var probe = new MpvMediaProbe(pictures);
        await using var player = new MpvAudioPlaybackService(new MpvAudioMetadataService(probe, false), devices, endpoint, capture);
        var file = Path.Combine(root, $"dsd{multiple}.dsf");
        var ended = new TaskCompletionSource<Guid>(TaskCreationOptions.RunContinuationsAsynchronously);
        player.PlaybackEnded += (_, e) => ended.TrySetResult(e.Request.SessionId);
        await player.PlayAsync(new(file), token);
        var output = player.Output;
        TestContext.Current.TestOutputHelper!.WriteLine($"{multiple} {output.Transport} fallback={output.DsdFallback} {output.ApiOutput}");
        Assert.Equal(AudioOutputMode.Exclusive, output.EffectiveMode);
        Assert.Equal(44100 * multiple, output.DsdRate);
        Assert.Equal(output.IsDoP ? rate : 352800, output.ApiOutput?.SampleRate);
        Assert.Equal(!output.IsDoP, output.DsdFallback);
        Assert.Equal(output.SessionId, await ended.Task.WaitAsync(TimeSpan.FromSeconds(6), token));
        await player.StopAsync(token);
        if (!output.IsDoP)
        {
            await player.SetOutputPreferencesAsync(endpoint with { DsdMode = DsdOutputMode.DoP }, token);
            await Assert.ThrowsAnyAsync<InvalidOperationException>(() => player.PlayAsync(new(file), token));
            Assert.Equal(AudioOutputFailureCode.DoPUnavailable, player.Output.Failure?.Code);
            Assert.False(player.Output.IsDoP);
            await player.RetryOutputAsync(new() { UsePcm = true }, token);
            Assert.True(player.Output.Status == AudioOutputStatus.Ready && !player.Output.IsDoP);
            Assert.Equal(352800, player.Output.ApiOutput?.SampleRate);
            Assert.Equal(DsdOutputMode.DoP, player.OutputPreferences.DsdMode);
        }
    }
}
