namespace Koukei.Application.Models;

/// <summary>Original database state captured before file probing; preserve this exact confirmation.</summary>
public sealed class ProbeTargetConfirmation
{
    public Guid FileId { get; }
    public Guid? ItemId { get; }
    internal object Payload { get; }
    internal ProbeTargetConfirmation(Guid fileId, Guid? itemId, object payload)
    { FileId = fileId; ItemId = itemId; Payload = payload; }
}

/// <summary>Frozen probe and image resources. Dispose after commit, cancellation or final outer rollback.</summary>
public sealed class ProbePreparedWrite : IDisposable
{
    public Guid FileId { get; }
    internal object Payload { get; }
    internal ProbePreparedWrite(Guid fileId, object payload) { FileId = fileId; Payload = payload; }
    public void Dispose() => ((IDisposable)Payload).Dispose();
}

/// <summary>Frozen technical updates. Keep for retries, then dispose after the owning transaction ends.</summary>
public sealed class FileFactsPreparedWrite : IDisposable
{
    public IReadOnlyList<Guid> FileIds { get; }
    internal object Payload { get; }
    private int _disposed;
    internal bool IsDisposed => Volatile.Read(ref _disposed) != 0;
    internal FileFactsPreparedWrite(IReadOnlyList<Guid> fileIds, object payload)
    { FileIds = Array.AsReadOnly(fileIds.ToArray()); Payload = payload; }
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
            foreach (var prepared in (IEnumerable<IDisposable>)Payload) prepared.Dispose();
    }
}

/// <summary>Path state captured before probing, including an as-yet unregistered path.</summary>
public sealed class FileImportConfirmation
{
    public string Path { get; }
    public Guid? FileId { get; }
    public Guid? ItemId { get; }
    internal object Payload { get; }
    internal FileImportConfirmation(string path, Guid? fileId, Guid? itemId, object payload)
    { Path = path; FileId = fileId; ItemId = itemId; Payload = payload; }
}

public enum FileImportDuplicatePolicy { Reject, Skip, Reuse }

public sealed class ConfirmedFileImport
{
    public required FileImportConfirmation Original { get; init; }
    public required MediaImportRequest Request { get; init; }
    public FileImportDuplicatePolicy DuplicatePolicy { get; init; } = FileImportDuplicatePolicy.Reject;
}

/// <summary>Frozen file imports and image leases. Retain through retries or outer rollback.</summary>
public sealed class FileImportPreparedWrite : IDisposable
{
    public IReadOnlyList<string> Paths { get; }
    internal object Payload { get; }
    private int _disposed;
    internal bool IsDisposed => Volatile.Read(ref _disposed) != 0;
    internal int SkippedInputs { get; }
    internal FileImportPreparedWrite(IReadOnlyList<string> paths, object payload, int skippedInputs = 0)
    { Paths = Array.AsReadOnly(paths.ToArray()); Payload = payload; SkippedInputs = skippedInputs; }
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
            foreach (var prepared in (IEnumerable<IDisposable>)Payload) prepared.Dispose();
    }
}
