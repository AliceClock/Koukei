using Koukei.Tests;

namespace Koukei.Application.Tests;

[CollectionDefinition("Audio devices")]
public sealed class AudioDeviceCollection : ICollectionFixture<AudioDeviceFixture>;

public sealed class AudioDeviceFixture : IAsyncLifetime
{
    private FileStream? _lease;

    public async ValueTask InitializeAsync() =>
        _lease = await AudioDeviceLease.AcquireAsync(TestContext.Current.CancellationToken);

    public ValueTask DisposeAsync() => _lease?.DisposeAsync() ?? ValueTask.CompletedTask;
}
