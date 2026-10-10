namespace Koukei.Data.Services;

/// <summary>Publishes and maintains rebuildable cache namespaces, never persistent assets or database files.</summary>
internal sealed class DerivedCacheMaintenanceService
{
    internal const long DefaultMaximumBytes = 2L * 1024 * 1024 * 1024;
    private readonly string _root;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private static readonly string[] Namespaces = ["MediaThumbnails", "SeekPreviews"];

    public DerivedCacheMaintenanceService(string root)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        _root = Path.GetFullPath(root);
    }

    internal string Root => _root;

    internal string GetStem(DerivedCacheKey key) => Path.Combine(_root,
        key.Purpose == "seek-preview" ? "SeekPreviews" : "MediaThumbnails", key.FileStem());

    public async Task<(bool Existed, int Deleted, int InUse)> ClearAsync(CancellationToken token = default)
    {
        await _gate.WaitAsync(token);
        try { return await Task.Run(() => Clear(token), token); }
        finally { _gate.Release(); }
    }

    public async Task<(long RemainingBytes, int Deleted, int InUse)> TrimAsync(
        long maximumBytes = DefaultMaximumBytes, CancellationToken token = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(maximumBytes);
        await _gate.WaitAsync(token);
        try { return await Task.Run(() => Trim(maximumBytes, token), token); }
        finally { _gate.Release(); }
    }

    public async Task RecordAccessAsync(string path, CancellationToken token = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var fullPath = Path.GetFullPath(path);
        await _gate.WaitAsync(token);
        try
        {
            token.ThrowIfCancellationRequested();
            if (!IsManagedFile(fullPath)) return;
            try { File.SetLastAccessTimeUtc(fullPath, DateTime.UtcNow); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        finally { _gate.Release(); }
    }

    public async Task PublishAsync(string path, ReadOnlyMemory<byte> content, CancellationToken token = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var target = Path.GetFullPath(path);
        var extension = Path.GetExtension(target).ToLowerInvariant();
        if (extension is not (".png" or ".jpg" or ".gif" or ".bmp" or ".webp" or ".tiff" or ".none") ||
            (extension == ".none" ? content.Length != 0 : content.Length == 0))
            throw new ArgumentException("A cache entry must be a nonempty image or an empty negative marker.");
        await _gate.WaitAsync(token);
        string? temporary = null;
        try
        {
            ValidatePublicationPath(target);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            temporary = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
            await using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                64 * 1024, FileOptions.Asynchronous))
                await output.WriteAsync(content, token);
            token.ThrowIfCancellationRequested();
            ValidatePublicationPath(target);
            File.Move(temporary, target, overwrite: true);
            temporary = null;
            if (extension != ".none")
            {
                var marker = Path.ChangeExtension(target, ".none");
                if (IsManagedFile(marker)) File.Delete(marker);
            }
        }
        finally
        {
            if (temporary is not null)
            {
                try { File.Delete(temporary); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            _gate.Release();
        }
    }

    public async Task<string?> GenerateAsync(string path,
        Func<string, CancellationToken, Task<string?>> generate, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(generate);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var target = Path.GetFullPath(path);
        if (Path.GetExtension(target).ToLowerInvariant() is not (".png" or ".jpg"))
            throw new ArgumentException("Generated video caches require PNG or JPEG output.");
        string? work = null;
        FileStream? lease = null;
        await _gate.WaitAsync(token);
        try
        {
            ValidatePublicationPath(target);
            if (File.Exists(target) && new FileInfo(target).Length > 0)
            {
                File.SetLastAccessTimeUtc(target, DateTime.UtcNow);
                return target;
            }
            work = Path.Combine(Path.GetDirectoryName(target)!, ".pending-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(work);
            lease = new FileStream(Path.Combine(work, ".lease"), FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
        }
        catch
        {
            lease?.Dispose();
            if (work is not null) RemoveWorkDirectory(work);
            throw;
        }
        finally { _gate.Release(); }

        try
        {
            var output = Path.Combine(work, "frame" + Path.GetExtension(target));
            var result = await generate(output, token);
            token.ThrowIfCancellationRequested();
            if (result is null) return null;
            if (!string.Equals(Path.GetFullPath(result), output, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("The generator returned a file outside its assigned staging output.");
            ValidatePublicationPath(output);
            if (!File.Exists(output)) return null;
            byte[] bytes;
            await using (var input = new FileStream(output, FileMode.Open, FileAccess.Read, FileShare.Read,
                64 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                if (input.Length is <= 0 or > 32 * 1024 * 1024)
                    throw new InvalidDataException("Generated cache image size is invalid.");
                bytes = new byte[(int)input.Length];
                await input.ReadExactlyAsync(bytes, token);
            }
            await PublishAsync(target, bytes, token);
            return target;
        }
        finally
        {
            await _gate.WaitAsync(CancellationToken.None);
            try
            {
                lease?.Dispose();
                if (work is not null) RemoveWorkDirectory(work);
            }
            finally { _gate.Release(); }
        }
    }

    private void RemoveWorkDirectory(string directory)
    {
        try
        {
            ValidatePublicationPath(Path.Combine(directory, "frame.png"));
            foreach (var file in Directory.EnumerateFiles(directory, "*", SearchOption.TopDirectoryOnly))
                if (IsManagedFile(file)) File.Delete(file);
            Directory.Delete(directory, recursive: false);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private static bool IsGenerating(string directory)
    {
        if (!Path.GetFileName(directory).StartsWith(".pending-", StringComparison.Ordinal)) return false;
        var path = Path.Combine(directory, ".lease");
        if (!File.Exists(path)) return false;
        try
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) return true;
            using var lease = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            return false;
        }
        catch (IOException) { return true; }
        catch (UnauthorizedAccessException) { return true; }
    }

    private void ValidatePublicationPath(string path)
    {
        var relative = Path.GetRelativePath(_root, path);
        var segments = relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (Path.IsPathRooted(relative) || segments.Length < 2 ||
            !Namespaces.Contains(segments[0], StringComparer.OrdinalIgnoreCase) ||
            segments.Any(segment => segment is "." or ".." || segment.EndsWith('.') || segment.EndsWith(' ') ||
                segment.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0))
            throw new ArgumentException("Cache publication must stay inside a managed namespace.");
        var current = _root;
        Check(current);
        foreach (var segment in segments) { current = Path.Combine(current, segment); Check(current); }
        static void Check(string path)
        {
            if ((File.Exists(path) || Directory.Exists(path)) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Cache publication cannot follow filesystem links.");
        }
    }

    private bool IsManagedFile(string path)
    {
        var relative = Path.GetRelativePath(_root, path);
        var segments = relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (segments.Length < 2 || !Namespaces.Contains(segments[0], StringComparer.OrdinalIgnoreCase))
            return false;
        var current = _root;
        try
        {
            if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0) return false;
            foreach (var segment in segments)
            {
                if (segment is ".." or ".") return false;
                current = Path.Combine(current, segment);
                if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0) return false;
            }
            return File.Exists(current);
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    private (long RemainingBytes, int Deleted, int InUse) Trim(long maximumBytes, CancellationToken token)
    {
        if (!Directory.Exists(_root)) return (0, 0, 0);
        if ((File.GetAttributes(_root) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("The cache root cannot be a filesystem link.");
        var files = new List<(string Path, long Length, DateTime Accessed, DateTime Modified)>();
        var inUse = 0;
        foreach (var name in Namespaces)
        {
            var pending = new Stack<string>();
            pending.Push(Path.Combine(_root, name));
            while (pending.TryPop(out var folder))
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    if (!Directory.Exists(folder) ||
                        (File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0 || IsGenerating(folder)) continue;
                    foreach (var entry in new DirectoryInfo(folder).EnumerateFileSystemInfos())
                    {
                        token.ThrowIfCancellationRequested();
                        if (entry.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
                        if (entry is DirectoryInfo child) { pending.Push(child.FullName); continue; }
                        var file = (FileInfo)entry;
                        files.Add((file.FullName, file.Length, file.LastAccessTimeUtc, file.LastWriteTimeUtc));
                    }
                }
                catch (IOException) { inUse++; }
                catch (UnauthorizedAccessException) { inUse++; }
            }
        }

        var remaining = files.Sum(file => file.Length);
        var deleted = 0;
        var expiry = DateTime.UtcNow.AddHours(-24);
        foreach (var file in files.OrderBy(file => file.Accessed).ThenBy(file => file.Path, StringComparer.Ordinal))
        {
            token.ThrowIfCancellationRequested();
            var expired = Path.GetExtension(file.Path).Equals(".none", StringComparison.OrdinalIgnoreCase)
                && file.Modified <= expiry;
            if (!expired && remaining <= maximumBytes) continue;
            try
            {
                // Recheck the chain and facts immediately before deletion: a refreshed entry is retained.
                if (!IsManagedFile(file.Path) || IsGenerating(Path.GetDirectoryName(file.Path)!)) continue;
                var current = new FileInfo(file.Path);
                if (current.Length != file.Length || current.LastWriteTimeUtc != file.Modified ||
                    current.LastAccessTimeUtc != file.Accessed) continue;
                current.Delete();
                remaining -= file.Length;
                deleted++;
            }
            catch (IOException) { inUse++; }
            catch (UnauthorizedAccessException) { inUse++; }
        }
        return (remaining, deleted, inUse);
    }

    private (bool Existed, int Deleted, int InUse) Clear(CancellationToken token)
    {
        if (!Directory.Exists(_root)) return (false, 0, 0);
        if ((File.GetAttributes(_root) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("The cache root cannot be a filesystem link.");
        var deleted = 0;
        var inUse = 0;
        var existed = false;
        foreach (var name in Namespaces)
        {
            var directory = new DirectoryInfo(Path.Combine(_root, name));
            if (!directory.Exists || directory.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
            existed = true;
            var pending = new Stack<DirectoryInfo>();
            pending.Push(directory);
            while (pending.TryPop(out var current))
            {
                token.ThrowIfCancellationRequested();
                if (current.Attributes.HasFlag(FileAttributes.ReparsePoint) || IsGenerating(current.FullName)) continue;
                foreach (var entry in current.EnumerateFileSystemInfos())
                {
                    token.ThrowIfCancellationRequested();
                    if (entry.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
                    if (entry is DirectoryInfo child) { pending.Push(child); continue; }
                    try
                    {
                        if (IsGenerating(current.FullName)) continue;
                        entry.Delete(); deleted++;
                    }
                    catch (IOException) { inUse++; }
                    catch (UnauthorizedAccessException) { inUse++; }
                }
            }
        }
        return (existed, deleted, inUse);
    }
}
