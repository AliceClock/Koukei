namespace Koukei.Application;

public sealed record ApplicationOptions(string DatabasePath, string AssetsDirectory, string CacheDirectory)
{
    public static ApplicationOptions ForDirectory(string directory) => new(
        Path.Combine(Path.GetFullPath(directory), KoukeiApplicationDefaults.DefaultDatabaseFileName),
        Path.Combine(Path.GetFullPath(directory), "Assets"),
        Path.Combine(Path.GetFullPath(directory), "Cache"));

    public LibraryContext CreateContext() => new(Guid.NewGuid(),
        Path.GetFullPath(DatabasePath), Path.GetFullPath(AssetsDirectory), Path.GetFullPath(CacheDirectory));
}

public sealed record LibraryContext(Guid Id, string DatabasePath, string AssetsDirectory, string CacheDirectory);
