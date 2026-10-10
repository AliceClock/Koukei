using Koukei.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace Koukei.Data;

internal static class FileLocationPreparation
{
    internal static string RootPath(string path)
    {
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        return Path.EndsInDirectorySeparator(full) ? full : full + Path.DirectorySeparatorChar;
    }

    internal static void Apply(KoukeiDbContext context, IReadOnlyList<StorageRoot> storedRoots)
    {
        var roots = storedRoots.Concat(context.ChangeTracker.Entries<StorageRoot>().Select(entry => entry.Entity))
            .DistinctBy(root => root.Id).ToList();
        foreach (var root in roots)
        {
            root.Path = RootPath(root.Path);
            root.NormalizedPath = PathNormalizer.Normalize(root.Path) + (Path.EndsInDirectorySeparator(PathNormalizer.Normalize(root.Path)) ? "" : Path.DirectorySeparatorChar);
        }
        foreach (var entry in context.ChangeTracker.Entries<MediaFile>().ToArray())
        {
            if (entry.State == EntityState.Deleted || entry.Entity.PendingPath is not { } path) continue;
            var root = roots.Where(root => PathNormalizer.TryGetRelativeFilePath(root.Path, path, out _))
                .OrderByDescending(root => root.Path.Length).FirstOrDefault();
            if (root is null)
            {
                root = new StorageRoot { Path = RootPath(Path.GetPathRoot(path)!) };
                root.NormalizedPath = PathNormalizer.Normalize(root.Path);
                if (!Path.EndsInDirectorySeparator(root.NormalizedPath)) root.NormalizedPath += Path.DirectorySeparatorChar;
                context.Add(root); roots.Add(root);
            }
            if (!PathNormalizer.TryGetRelativeFilePath(root.Path, path, out var relative))
                throw new InvalidOperationException("The file must be below its storage root.");
            entry.Entity.SetLocation(root, relative);
        }
    }
}
