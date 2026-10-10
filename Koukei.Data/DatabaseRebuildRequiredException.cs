namespace Koukei.Data;

internal sealed class DatabaseRebuildRequiredException(string databasePath)
    : InvalidOperationException("This database requires an archived rebuild before it can be opened by this schema.")
{
    public string DatabasePath { get; } = databasePath;
}
