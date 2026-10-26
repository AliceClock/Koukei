using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Koukei.Application.Models;
using Microsoft.UI.Xaml.Controls;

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

/// <summary>What the media is imported as (导入为), chosen before the first source is analysed.</summary>
internal sealed record MediaPreviewTypeOption(MediaLibraryCategory? Category, string Name, string Description, string? PrimaryCategory = null);

/// <summary>A source registered but not analysed yet (left by an earlier session).</summary>
internal sealed record MediaPreviewPendingSource(string Name, string Path, bool IsFolder, bool IncludeSubfolders, bool CanChangeSubfolders, bool CanRemove);

/// <summary>An unfinished add saved for another entry (another family, category or playlist).</summary>
internal sealed record MediaPreviewDraft(string Title, Action Open);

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

    /// <summary>
    /// Analysed files that could not be read. They are in the preview as unreadable files, so the 文件 view shows
    /// and handles them as media management does.
    /// </summary>
    public Func<int> UnreadableCount { get; init; } = () => 0;

    /// <summary>Reads an unreadable file again; when it can be read now its media appears in the preview.</summary>
    public Func<string, Task> RetryFileAsync { get; init; } = _ => Task.CompletedTask;

    /// <summary>The page excluded a file: the add leaves it out too.</summary>
    public Action<string> ExcludeFile { get; init; } = _ => { };

    /// <summary>The page restored an excluded file: the add takes it again.</summary>
    public Func<string, Task> RestoreFileAsync { get; init; } = _ => Task.CompletedTask;

    /* ---- Before the first source: the start of the add ---- */

    /// <summary>True until anything has been analysed: the page shows how to start instead of an empty list.</summary>
    public Func<bool> IsStarting { get; init; } = () => false;

    /// <summary>Where the media goes besides the library (a playlist, or as related videos), or null.</summary>
    public string? ContextText { get; init; }
    public string? RequiredPrimaryCategory { get; init; }

    public IReadOnlyList<MediaPreviewTypeOption> TypeOptions { get; init; } = [];

    public required Func<MediaPreviewTypeOption?> SelectedType { get; init; }

    /// <summary>Null when the type can still be chosen; otherwise why it is fixed.</summary>
    public required Func<string?> TypeLocked { get; init; }

    public required Action<MediaPreviewTypeOption> SelectType { get; init; }

    public required Func<IReadOnlyList<MediaPreviewPendingSource>> PendingSources { get; init; }

    public required Action<MediaPreviewPendingSource, bool> SetIncludeSubfolders { get; init; }

    public required Action<MediaPreviewPendingSource> RemovePendingSource { get; init; }

    public required Func<Task> AnalyzePendingAsync { get; init; }

    /// <summary>Unfinished adds saved for other entries; opening one closes this window first.</summary>
    public Func<Task<IReadOnlyList<MediaPreviewDraft>>> SavedDraftsAsync { get; init; } = () => Task.FromResult<IReadOnlyList<MediaPreviewDraft>>([]);

    public MediaPreviewActivity? Activity { get; private set; }

    /// <summary>Raised on the UI thread when <see cref="Activity"/> changes.</summary>
    public event EventHandler? ActivityChanged;

    public void SetActivity(MediaPreviewActivity? activity)
    {
        if (Equals(Activity, activity)) return;
        Activity = activity;
        ActivityChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>True while files are dragged over the window; the page lights up its drop zone.</summary>
    public bool IsDropTarget { get; private set; }

    public void SetDropTarget(bool on)
    {
        if (IsDropTarget == on) return;
        IsDropTarget = on;
        NotifyChanged();
    }

    /// <summary>Raised on the UI thread when sources, the type or unreadable files change.</summary>
    public event EventHandler? Changed;

    public void NotifyChanged() => Changed?.Invoke(this, EventArgs.Empty);

    /// <summary>A message from the window's own work (a source that could not be read, a draft that failed to save).</summary>
    public (string Text, InfoBarSeverity Severity)? PendingMessage { get; private set; }

    public event EventHandler? MessageRaised;

    /// <summary>Shown in the page's notice area; kept until the page is there to show it.</summary>
    public void ShowMessage(string text, InfoBarSeverity severity)
    {
        PendingMessage = (text, severity);
        MessageRaised?.Invoke(this, EventArgs.Empty);
    }

    public (string Text, InfoBarSeverity Severity)? TakeMessage()
    {
        var message = PendingMessage;
        PendingMessage = null;
        return message;
    }
}
