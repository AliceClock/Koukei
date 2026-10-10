namespace Koukei.Data;

internal sealed class KoukeiDataOptions
{
    public const string DefaultDatabaseFileName = "koukei.db";

    public string DatabasePath { get; set; } = DefaultDatabaseFileName;

    public bool EnableWriteAheadLog { get; set; } = true;
}
