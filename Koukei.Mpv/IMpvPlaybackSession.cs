namespace Koukei.Mpv;

public interface IMpvPlaybackSession : IAsyncDisposable
{
    Guid SessionId { get; }
    event EventHandler<MpvPlaybackEvent>? EventReceived;
    string? Read(string property);
    Task CommandAsync(CancellationToken cancellationToken = default, params string[] arguments);
}
