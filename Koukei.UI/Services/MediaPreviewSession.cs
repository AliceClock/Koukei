using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Koukei.UI.Services;

internal enum MediaPreviewActivityKind
{
    Analyzing,
    Adding
}

/// <summary>Work the add window is doing while the preview is shown: what it says, and how far along it is.</summary>
/// <param name="Value">Items done, or null while the amount of work is not known.</param>
internal sealed record MediaPreviewActivity(MediaPreviewActivityKind Kind, string Headline, double? Value = null, double Maximum = 0);

/// <summary>A file or folder the media in the preview came from, as listed under 来源.</summary>
internal sealed record MediaPreviewSource(string Name, string Path, bool IsFolder, string Status, bool CanExpand, bool CanRetry);

/// <summary>
/// Media management running inside the add window: the page reads and writes <see cref="Library"/> and hands
/// the decisions that end the preview, and the work on sources, back to the window.
/// </summary>
internal sealed class MediaPreviewSession(IImportWorkspace library, Microsoft.UI.Xaml.Window host)
{
    public IImportWorkspace Library { get; } = library;

    /// <summary>The add window, which owns pickers and dialogs the page shows.</summary>
    public Microsoft.UI.Xaml.Window Host { get; } = host;

    /// <summary>
    /// Adds the given preview items to the library, reporting each one done. Versions of media already in the
    /// library go with them when <c>addPendingVersions</c> is set.
    /// </summary>
    public required Func<IReadOnlyCollection<Guid>, bool, IProgress<int>?, CancellationToken, Task<MediaPreviewCommitResult?>> CommitAsync { get; init; }

    /// <summary>Takes items just added back out of the library into the preview; returns how many came back.</summary>
    public required Func<IReadOnlyCollection<Guid>, Task<int>> UndoAddAsync { get; init; }

    /// <summary>Opens media management on the given library items.</summary>
    public required Action<IReadOnlyCollection<Guid>> ShowInLibrary { get; init; }

    /// <summary>Asks to throw the preview away; false when the person keeps it.</summary>
    public required Func<Task<bool>> DiscardAsync { get; init; }

    /// <summary>Closes the add window.</summary>
    public required Action Finish { get; init; }

    /// <summary>The sources analysed so far.</summary>
    public required Func<IReadOnlyList<MediaPreviewSource>> Sources { get; init; }

    /// <summary>Picks more files (false) or a folder (true); they are analysed straight away.</summary>
    public required Func<bool, Task> AddSourcesAsync { get; init; }

    /// <summary>Scans a folder source's subfolders too.</summary>
    public required Func<MediaPreviewSource, Task> ExpandSourceAsync { get; init; }

    /// <summary>Analyses a source that could not be read again.</summary>
    public required Func<MediaPreviewSource, Task> RetrySourceAsync { get; init; }

    /// <summary>Stops the analysis; what has been analysed stays.</summary>
    public required Action StopAnalysis { get; init; }

    /// <summary>Analysed media that could not be written to the preview (a failed read, for example).</summary>
    public Func<int> HeldBackCount { get; init; } = () => 0;

    /// <summary>Shows the analysed files that could not be read, where they can be retried or removed.</summary>
    public Action? ShowHeldBack { get; init; }

    public MediaPreviewActivity? Activity { get; private set; }

    /// <summary>Raised on the UI thread when <see cref="Activity"/> changes.</summary>
    public event EventHandler? ActivityChanged;

    public void SetActivity(MediaPreviewActivity? activity)
    {
        if (Equals(Activity, activity)) return;
        Activity = activity;
        ActivityChanged?.Invoke(this, EventArgs.Empty);
    }
}
