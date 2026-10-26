namespace Koukei.Video;

public sealed class VideoSwapChainChangedEventArgs : EventArgs
{
    private readonly SwapChainReference _reference;
    public Guid SessionId { get; }
    public long OutputGeneration { get; }
    internal VideoSwapChainChangedEventArgs(SwapChainReference reference, Guid sessionId, long outputGeneration)
    {
        _reference = reference;
        SessionId = sessionId;
        OutputGeneration = outputGeneration;
    }

    // Call during the notification, before dispatching work to another thread.
    public SwapChainReference AcquireReference() => _reference.AcquireLease();
}
