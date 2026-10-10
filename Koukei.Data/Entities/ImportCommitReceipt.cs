namespace Koukei.Data.Entities;

/// <summary>Committed before preview cleanup; survives deletion of the imported item.</summary>
public sealed class ImportCommitReceipt
{
    public string OperationId { get; set; } = string.Empty;
    public Guid ItemId { get; set; }
    public long ItemRevision { get; set; }
    public bool Created { get; set; }
    public bool Undone { get; set; }
    public string RequestsJson { get; set; } = "[]";
}
