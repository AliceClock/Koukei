using Koukei.Application.Models;
using Koukei.Application.Services;
using Microsoft.Extensions.DependencyInjection;
using System;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Threading;
using System.Threading.Tasks;

namespace Koukei.UI.Services;

public sealed class StorageLocationEditor(IServiceScopeFactory scopes, Func<string, string> text) : INotifyPropertyChanged, IDisposable
{
    private readonly CancellationTokenSource _lifetime = new();
    private StorageLocationCursor? _cursor;
    private StorageLocation? _selected;
    private string _path = string.Empty;
    private bool _disposed;
    public ObservableCollection<StorageLocation> Items { get; } = [];
    public event PropertyChangedEventHandler? PropertyChanged;
    public bool IsBusy { get; private set; }
    public bool CanEdit => !_disposed && !IsBusy;
    public string? ScanPath => CanScan ? _selected?.Path : null;
    public bool CanScan => CanEdit && _selected is not null &&
        string.Equals(Path, _selected.Path, StringComparison.OrdinalIgnoreCase);
    public bool CanSave => CanEdit && !string.IsNullOrWhiteSpace(Path);
    public bool CanLoadMore => CanEdit && _cursor is not null;
    public bool HasError => Status.Length > 0;
    public string Status { get; private set; } = string.Empty;
    public string Mode => text(_selected is null ? "StorageLocations_RegisterHint" : "StorageLocations_RelocateHint");
    public string Path { get => _path; set { _path = value; Notify(); } }

    public void Select(StorageLocation? selected)
    {
        if (IsBusy) return;
        _selected = selected; _path = selected?.Path ?? string.Empty; Status = string.Empty; Notify();
    }

    public async Task LoadAsync(bool more = false)
    {
        if (_disposed || IsBusy || more && _cursor is null) return;
        IsBusy = true; Status = string.Empty; Notify();
        try
        {
            using var scope = scopes.CreateScope();
            var page = await scope.ServiceProvider.GetRequiredService<IStorageLocationBus>().GetAsync(more ? _cursor : null, _lifetime.Token);
            _lifetime.Token.ThrowIfCancellationRequested();
            if (!more) Items.Clear();
            foreach (var item in page.Items) Items.Add(item);
            _cursor = page.NextCursor;
            // A refresh does not silently replace the expected revision of an edited draft.
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch { Status = text("StorageLocations_LoadFailed"); }
        finally { IsBusy = false; Notify(); if (_disposed) _lifetime.Dispose(); }
    }

    public async Task<bool> SaveAsync()
    {
        if (_disposed || !CanSave) return false;
        IsBusy = true; Status = string.Empty; Notify();
        try
        {
            using var scope = scopes.CreateScope();
            var bus = scope.ServiceProvider.GetRequiredService<IStorageLocationBus>();
            if (_selected is { } selected)
            {
                var source = selected.Original ?? throw new StorageLocationConflictException();
                var original = await bus.ConfirmRelocationAsync(source, Path, _lifetime.Token);
                await bus.RelocateAsync(original, _lifetime.Token);
            }
            else await bus.RegisterAsync(Path, _lifetime.Token);
            return true;
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { return false; }
        catch (StorageLocationConflictException) { Status = text("StorageLocations_Conflict"); return false; }
        catch (ArgumentException) { Status = text("StorageLocations_InvalidPath"); return false; }
        catch { Status = text("StorageLocations_SaveFailed"); return false; }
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
