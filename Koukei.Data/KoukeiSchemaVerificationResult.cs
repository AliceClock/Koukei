namespace Koukei.Data;

internal sealed class KoukeiSchemaVerificationResult
{
    public required IReadOnlyList<string> MissingTables { get; init; }

    public required IReadOnlyList<string> MissingIndexes { get; init; }

    public IReadOnlyList<string> MissingUniqueIndexes { get; init; } = [];

    public IReadOnlyList<string> InvalidDefinitions { get; init; } = [];

    public bool IsValid =>
        MissingTables.Count == 0 &&
        MissingIndexes.Count == 0 &&
        MissingUniqueIndexes.Count == 0 && InvalidDefinitions.Count == 0;
}

