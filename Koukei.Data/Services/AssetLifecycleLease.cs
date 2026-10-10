namespace Koukei.Data.Services;

/// <summary>Coordinates asset collection and database archives across service instances and processes.</summary>
internal static class AssetLifecycleLease
{
    internal const string FileName = ".koukei-asset-lifecycle.lock";

    public static async Task<FileStream> AcquireAsync(string dataDirectory, CancellationToken token = default)
    {
        var root = Path.GetFullPath(dataDirectory);
        var path = Path.Combine(root, FileName);
        while (true)
        {
            token.ThrowIfCancellationRequested();
            if ((File.GetAttributes(root) & FileAttributes.ReparsePoint) != 0 ||
                (File.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0))
                throw new IOException("Asset coordination cannot follow filesystem links.");
            try
            {
                // Keep the lock file after release: deleting it can let another process lock a
                // different filesystem object at the same name while an earlier handle is live.
                return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None,
                    1, FileOptions.Asynchronous);
            }
            catch (IOException error) when ((error.HResult & 0xffff) is 32 or 33)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(50), token);
            }
        }
    }
}
