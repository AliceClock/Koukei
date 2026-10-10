using System;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Threading;
using System.Threading.Tasks;
using Koukei.Application.Models;

namespace Koukei.UI.Services;

public sealed record UnassignedFileRow(MediaFileSummary File, string Availability)
{
    public string FileName => File.FileName;
    public string Path => File.Path;
}

public sealed class UnassignedFilesModel(
    Func<MediaFileSearchQuery, CancellationToken, Task<PagedResult<MediaFileSummary>>> search,
    Func<string, string> text) : INotifyPropertyChanged, IDisposable
{
    private readonly CancellationTokenSource _lifetime = new();
    private string? _cursor;
    private bool _disposed;
    private bool _retryMore;
    public ObservableCollection<UnassignedFileRow> Items { get; } = [];
    public event PropertyChangedEventHandler? PropertyChanged;
    public bool IsBusy { get; private set; }
    public bool CanLoad => !_disposed && !IsBusy;
    public bool CanLoadMore => CanLoad && _cursor is not null;
    public bool HasError => Status.Length > 0;
    public string Status { get; private set; } = string.Empty;
    public string Summary { get; private set; } = string.Empty;
    public Task RetryAsync() => LoadAsync(_retryMore);

    public async Task LoadAsync(bool more = false)
    {
        if (!CanLoad || more && _cursor is null) return;
        IsBusy = true; Status = string.Empty; _retryMore = more; Notify();
        try
        {
            var page = await search(new() { OnlyUnassigned = true, Take = 60, Cursor = more ? _cursor : null }, _lifetime.Token);
            _lifetime.Token.ThrowIfCancellationRequested();
            if (!more) Items.Clear();
            foreach (var item in page.Items) Items.Add(new(item, text(item.Availability switch
            {
                MediaAvailability.Available => "UnassignedFiles_Available",
                MediaAvailability.Missing => "UnassignedFiles_Missing",
                MediaAvailability.Excluded => "UnassignedFiles_Excluded",
                MediaAvailability.Unmanaged => "UnassignedFiles_Unmanaged",
                _ => "UnassignedFiles_Unknown"
            })));
            _cursor = page.NextCursor;
            Summary = page.TotalCount == 0 ? text("UnassignedFiles_Empty")
                : string.Format(text("UnassignedFiles_Count"), Items.Count, page.TotalCount);
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch { if (!_disposed) Status = text("UnassignedFiles_LoadFailed"); }
        finally { IsBusy = false; Notify(); if (_disposed) _lifetime.Dispose(); }
    }

    private void Notify() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true; _lifetime.Cancel();
        if (!IsBusy) _lifetime.Dispose();
    }
}
