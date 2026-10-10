using Koukei.Data.Dtos;

namespace Koukei.Data.Services;

/// <summary>Frozen request and live image read leases, prepared before a write transaction.</summary>
internal sealed class PreparedCreditProfileWrite(bool person, Guid entityId, string assetRoot, Guid databaseId, string databaseKey, CreditProfileWrite request,
    PreparedArtworkAsset? portrait, PreparedArtworkAsset? background) : IDisposable
{
    internal bool Person { get; } = person;
    internal Guid EntityId { get; } = entityId;
    internal string AssetRoot { get; } = assetRoot;
    internal Guid DatabaseId { get; } = databaseId;
    internal string DatabaseKey { get; } = databaseKey;
    internal CreditProfileWrite Request { get; } = request;
    internal PreparedArtworkAsset? Portrait { get; } = portrait;
    internal PreparedArtworkAsset? Background { get; } = background;
    private readonly object _gate = new();
    private int _users;
    private bool _disposed;

    internal IDisposable Acquire()
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _users++;
            return new UseLease(this);
        }
    }

    private void Release()
    {
        lock (_gate)
        {
            _users--;
            if (_disposed && _users == 0) Close();
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            if (_users == 0) Close();
        }
    }

    private void Close() { Portrait?.Dispose(); Background?.Dispose(); }
    private sealed class UseLease(PreparedCreditProfileWrite owner) : IDisposable
    {
        private PreparedCreditProfileWrite? _owner = owner;
        public void Dispose() => Interlocked.Exchange(ref _owner, null)?.Release();
    }
}
