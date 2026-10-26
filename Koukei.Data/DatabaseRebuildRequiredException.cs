namespace Koukei.Data;

internal sealed class DatabaseRebuildRequiredException(string databasePath)
    : InvalidOperationException("This library uses an incompatible schema. Select a new data directory or close the application. The existing library has not been changed.")
{
    public string DatabasePath { get; } = databasePath;
}
