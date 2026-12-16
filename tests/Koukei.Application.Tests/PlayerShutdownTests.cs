using Koukei.UI.Services;

namespace Koukei.Application.Tests;

public sealed class PlayerShutdownTests
{
    private sealed class Cleanup(Action release) : IDisposable
    {
        public void Dispose() => release();
    }

    [Fact]
    public async Task SuccessfulStopAlreadyFlushesProgress()
    {
        var calls = new List<string>();
        Task Record(string name) { calls.Add(name); return Task.CompletedTask; }
        await PlayerShutdown.RunAsync(() => Record("video"),
            new Cleanup(() => calls.Add("media")), new Cleanup(() => calls.Add("power")),
            new Cleanup(() => calls.Add("audio")), () => Record("stop"),
            () => Record("flush"), () => Record("services"));
        Assert.Equal(["video", "media", "power", "audio", "stop", "services"], calls);
    }

    [Fact]
    public async Task FailuresDoNotSkipLaterStagesOrLoseDiagnostics()
    {
        var calls = new List<string>();
        async Task Fail(string name)
        {
            calls.Add(name);
            await Task.Yield();
            throw new InvalidOperationException(name);
        }

        var error = await Assert.ThrowsAsync<AggregateException>(() => PlayerShutdown.RunAsync(
            () => Fail("video"),
            new Cleanup(() => { calls.Add("media"); throw new InvalidOperationException("media"); }),
            new Cleanup(() => calls.Add("power")), new Cleanup(() => calls.Add("audio")),
            () => Fail("stop"), () => Fail("flush"), () => Fail("services")));
        Assert.Equal(["video", "media", "power", "audio", "stop", "flush", "services"], calls);
        Assert.Equal(["video", "media", "stop", "flush", "services"], error.InnerExceptions.Select(e => e.Message));
    }
}
