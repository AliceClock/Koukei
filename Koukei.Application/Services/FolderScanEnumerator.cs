using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;

namespace Koukei.Application.Services;

/// <summary>
/// Enumerates local media for a one-shot import. Callers own the import job;
/// this helper does not watch folders or retain source state.
/// </summary>
internal sealed class FolderScanEnumerator
{
    public async IAsyncEnumerable<string> EnumerateAsync(
        string rootPath,
        bool includeSubdirectories,
        IReadOnlySet<string> supportedExtensions,
        Action<FolderScanIssue>? reportIssue = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rootPath);
        ArgumentNullException.ThrowIfNull(supportedExtensions);

        var fullRootPath = Path.GetFullPath(rootPath);
        var ignoreMatcher = new JellyfinIgnoreMatcher(fullRootPath);
        var directories = new Stack<string>();
        directories.Push(fullRootPath);

        while (directories.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var directory = directories.Pop();
            if (ignoreMatcher.ShouldIgnoreEntireDirectory(directory, out var ignoreError))
            {
                continue;
            }

            if (!string.IsNullOrWhiteSpace(ignoreError))
            {
                reportIssue?.Invoke(new FolderScanIssue(
                    directory,
                    "IgnoreFileUnavailable",
                    ignoreError));
                continue;
            }

            IEnumerable<string> entries;
            try
            {
                entries = Directory.EnumerateFileSystemEntries(directory);
            }
            catch (Exception exception) when (exception is UnauthorizedAccessException or IOException)
            {
                reportIssue?.Invoke(new FolderScanIssue(
                    directory,
                    exception is UnauthorizedAccessException ? "AccessDenied" : "EnumerationFailed",
                    exception.Message));
                continue;
            }

            using var enumerator = entries.GetEnumerator();
            while (true)
            {
                string entry;
                try
                {
                    if (!enumerator.MoveNext())
                    {
                        break;
                    }

                    entry = enumerator.Current;
                }
                catch (Exception exception) when (
                    exception is UnauthorizedAccessException or IOException)
                {
                    reportIssue?.Invoke(new FolderScanIssue(
                        directory,
                        exception is UnauthorizedAccessException ? "AccessDenied" : "EnumerationFailed",
                        exception.Message));
                    break;
                }

                cancellationToken.ThrowIfCancellationRequested();
                FileAttributes attributes;
                try
                {
                    attributes = File.GetAttributes(entry);
                }
                catch (Exception exception) when (
                    exception is UnauthorizedAccessException or IOException)
                {
                    reportIssue?.Invoke(new FolderScanIssue(
                        entry,
                        "AttributesUnavailable",
                        exception.Message));
                    continue;
                }

                var isDirectory = attributes.HasFlag(FileAttributes.Directory);
                if (ignoreMatcher.IsIgnored(entry, isDirectory))
                {
                    continue;
                }

                if (isDirectory)
                {
                    if (!includeSubdirectories)
                    {
                        continue;
                    }

                    if (attributes.HasFlag(FileAttributes.ReparsePoint))
                    {
                        reportIssue?.Invoke(new FolderScanIssue(
                            entry,
                            "ReparsePointSkipped",
                            "The directory is a reparse point and was skipped to avoid traversal cycles."));
                        continue;
                    }

                    if (attributes.HasFlag(FileAttributes.Hidden) || attributes.HasFlag(FileAttributes.System))
                    {
                        reportIssue?.Invoke(new FolderScanIssue(
                            entry,
                            "HiddenDirectorySkipped",
                            "The hidden or system directory was skipped."));
                        continue;
                    }

                    directories.Push(entry);
                    continue;
                }

                if (string.Equals(Path.GetFileName(entry), ".ignore", StringComparison.OrdinalIgnoreCase))
                {
                    ignoreMatcher.Invalidate(directory);
                    continue;
                }

                if (!supportedExtensions.Contains(Path.GetExtension(entry)))
                {
                    continue;
                }

                yield return Path.GetFullPath(entry);
                await Task.Yield();
            }
        }
    }
}

public sealed record FolderScanIssue(
    string Path,
    string Code,
    string Message);
