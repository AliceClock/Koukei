using Koukei.Data.Dtos;

namespace Koukei.Data.Services;

/// <summary>Frozen metadata fields and image leases for a transaction-free preparation.</summary>
internal sealed class PreparedMetadataItemUpdate(string databaseKey, Guid databaseId, string assetRoot,
    MetadataItemUpdate update, IReadOnlyDictionary<MetadataImageSlot, PreparedArtworkAsset> images) : IDisposable
{
    internal string DatabaseKey { get; } = databaseKey;
    internal Guid DatabaseId { get; } = databaseId;
    internal string AssetRoot { get; } = assetRoot;
    internal MetadataItemUpdate Update { get; } = update;
    internal IReadOnlyDictionary<MetadataImageSlot, PreparedArtworkAsset> Images { get; } = images;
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

    private void Close() { foreach (var image in Images.Values) image.Dispose(); }
    private sealed class UseLease(PreparedMetadataItemUpdate owner) : IDisposable
    {
        private PreparedMetadataItemUpdate? _owner = owner;
        public void Dispose() => Interlocked.Exchange(ref _owner, null)?.Release();
    }
}
