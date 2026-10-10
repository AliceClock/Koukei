namespace Koukei.Metadata.Tests;

internal sealed class TemporaryDirectory : IDisposable
{
    public TemporaryDirectory(string scenario)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(scenario);
        Path = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(),
            $"koukei-metadata-{scenario}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(Path);
    }

    public string Path { get; }

    public void Dispose()
    {
        if (Directory.Exists(Path))
        {
            Directory.Delete(Path, recursive: true);
        }
    }
}
