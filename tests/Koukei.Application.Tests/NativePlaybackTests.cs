using Koukei.Audio;
using Koukei.Mpv;
using LibMpv.Managed.Interop;
using Xunit;

namespace Koukei.Application.Tests;

public sealed class NativePlaybackTests
{
    [Fact]
    [Trait("Category", "NativeIntegration")]
    public async Task CommandsUseRepliesAndEofKeepsTheOriginalSessionIdentity()
    {
        var testToken = TestContext.Current.CancellationToken;
        var path = Path.Combine(Path.GetTempPath(), "koukei-native-" + Guid.NewGuid() + ".wav");
        WriteWave(path, 44100);
        var id = Guid.NewGuid();
        try
        {
            await using var session = new MpvPlaybackSession(id, new Dictionary<string,string>
            { ["ao"] = "null", ["vid"] = "no", ["config"] = "no", ["load-scripts"] = "no", ["idle"] = "yes" }, []);
            var ended = new TaskCompletionSource<MpvPlaybackEvent>(TaskCreationOptions.RunContinuationsAsynchronously);
            session.EventReceived += (_, e) => { if (e.Id == MpvEventId.EndFile && e.EndReason == MpvEndFileReason.Eof) ended.TrySetResult(e); };
            using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => session.CommandAsync(cancelled.Token, "quit"));
            await session.CommandAsync(testToken, "loadfile", path, "replace");
            var e = await ended.Task.WaitAsync(TimeSpan.FromSeconds(10), testToken);
            Assert.Equal(id, e.SessionId);
        }
        finally { File.Delete(path); }
    }
    [Fact]
    [Trait("Category", "DeviceIntegration")]
    [Trait("Category", "DeviceAcceptance")]
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public void WindowsDeviceEnumerationUsesStableWasapiEndpointIdentities()
    {
        using var catalog = new WindowsAudioOutputDeviceCatalog();
        var devices = catalog.GetDevices();
        Assert.SkipWhen(devices.Count == 0, "No Windows audio endpoint is available.");
        Assert.All(devices, device => Assert.StartsWith("wasapi/", device.Id));
        Assert.True(devices.Count(device => device.IsDefault) <= 1);
    }
    internal static void WriteWave(string path, int sampleRate, int channels = 1, int seconds = 0)
    {
        using var stream = File.Create(path);
        using var writer = new BinaryWriter(stream);
        var count = (seconds > 0 ? sampleRate * seconds : sampleRate / 4) * channels;
        writer.Write("RIFF"u8); writer.Write(36 + count * 2); writer.Write("WAVEfmt "u8);
        writer.Write(16); writer.Write((short)1); writer.Write((short)channels);
        writer.Write(sampleRate); writer.Write(sampleRate * 2 * channels); writer.Write((short)(2 * channels)); writer.Write((short)16);
        writer.Write("data"u8); writer.Write(count * 2);
        for (var i = 0; i < count; i++) writer.Write((short)0);
    }
}
