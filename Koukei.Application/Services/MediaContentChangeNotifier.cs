namespace Koukei.Application.Services;

/// <summary>Process-wide revision published only after a committed mutation.</summary>
public sealed class MediaContentChangeNotifier
{
    private long _revision;
    private readonly AsyncLocal<NotificationBatch?> _batch = new();
    public event EventHandler? Changed;
    public long Revision => Volatile.Read(ref _revision);
    public long Publish()
    {
        var revision = Interlocked.Increment(ref _revision);
        if (_batch.Value is { } batch) batch.HasChanges = true;
        else Notify();
        return revision;
    }

    /// <summary>Coalesces notifications within this async operation, including partial imports on cancellation.</summary>
    public IDisposable DeferNotifications()
    {
        var batch = new NotificationBatch(this, _batch.Value);
        _batch.Value = batch;
        return batch;
    }

    private void Notify()
    {
        if (Changed is { } changed)
            foreach (EventHandler subscriber in changed.GetInvocationList())
                try { subscriber(this, EventArgs.Empty); }
                catch { /* Committed changes must not be reported as failures because a view failed to refresh. */ }
    }

    private sealed class NotificationBatch(MediaContentChangeNotifier owner, NotificationBatch? parent) : IDisposable
    {
        public bool HasChanges { get; set; }
        private bool _disposed;
        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            owner._batch.Value = parent;
            if (!HasChanges) return;
            if (parent is not null) parent.HasChanges = true;
            else owner.Notify();
        }
    }
}
