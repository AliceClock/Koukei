using Koukei.Application.Models;
using Koukei.Application.Services;
using Koukei.UI.Services;
using Microsoft.Extensions.DependencyInjection;

namespace Koukei.UI.Tests;

public sealed class StorageLocationEditorTests
{
    [Fact]
    public async Task Failed_refresh_and_save_preserve_displayed_rows_draft_and_expected_revision()
    {
        var saved = new StorageLocation(Guid.NewGuid(), "C:\\Old\\", 3, 20) { Original = new(Guid.Empty, 3, new object()) };
        var bus = new FakeBus { Read = _ => Task.FromResult(new StorageLocationPage([saved], null)) };
        using var services = new ServiceCollection().AddSingleton<IStorageLocationBus>(bus).BuildServiceProvider();
        using var editor = new StorageLocationEditor(services.GetRequiredService<IServiceScopeFactory>(), key => key);
        await editor.LoadAsync(); editor.Select(saved); editor.Path = "D:\\New\\";
        bus.Read = _ => throw new IOException("offline");
        await editor.LoadAsync();
        Assert.Equal(saved, Assert.Single(editor.Items)); Assert.Equal("D:\\New\\", editor.Path);
        Assert.True(editor.HasError);
        bus.Save = (_, revision, _, _) => { Assert.Equal(3, revision); throw new StorageLocationConflictException(); };
        Assert.False(await editor.SaveAsync());
        Assert.Equal("D:\\New\\", editor.Path); Assert.True(editor.CanSave);
        Assert.Equal("StorageLocations_Conflict", editor.Status);
    }

    [Fact]
    public async Task Closing_cancels_pending_reads_and_does_not_publish_stale_rows()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var bus = new FakeBus { Read = async token => { started.SetResult(); await Task.Delay(Timeout.Infinite, token); return new([], null); } };
        using var services = new ServiceCollection().AddSingleton<IStorageLocationBus>(bus).BuildServiceProvider();
        using var editor = new StorageLocationEditor(services.GetRequiredService<IServiceScopeFactory>(), key => key);
        var loading = editor.LoadAsync(); await started.Task; editor.Dispose(); await loading;
        Assert.Empty(editor.Items); Assert.False(editor.HasError); Assert.False(editor.CanEdit);
    }

    [Fact]
    public async Task Scan_requires_a_saved_selection_and_preserves_unsaved_path_edits()
    {
        var root = new StorageLocation(Guid.NewGuid(), "C:\\Media\\", 1, 0) { Original = new(Guid.Empty, 1, new object()) };
        using var services = new ServiceCollection().AddSingleton<IStorageLocationBus>(new FakeBus()).BuildServiceProvider();
        using var editor = new StorageLocationEditor(services.GetRequiredService<IServiceScopeFactory>(), key => key);
        Assert.False(editor.CanScan); editor.Select(root);
        Assert.True(editor.CanScan); Assert.Equal(root.Path, editor.ScanPath);
        editor.Path = "D:\\Other\\"; Assert.False(editor.CanScan); Assert.Null(editor.ScanPath);
        editor.Select(root); editor.Dispose(); Assert.False(editor.CanScan);
        await Task.CompletedTask;
    }

    private sealed class FakeBus : IStorageLocationBus
    {
        public Func<CancellationToken, Task<StorageLocationPage>> Read { get; set; } = _ => Task.FromResult(new StorageLocationPage([], null));
        public Func<Guid, long, string, CancellationToken, Task<StorageLocation>> Save { get; set; } = (_, _, _, _) => throw new NotSupportedException();
        public Task<StorageLocationPage> GetAsync(StorageLocationCursor? cursor = null, CancellationToken cancellationToken = default) => Read(cancellationToken);
        public Task<StorageLocation> RegisterAsync(string path, CancellationToken cancellationToken = default) => Save(Guid.Empty, 0, path, cancellationToken);
        public Task<StorageRelocationConfirmation> ConfirmRelocationAsync(StorageRelocationSource original, string path, CancellationToken cancellationToken = default) => Task.FromResult(new StorageRelocationConfirmation(original.Id, original.Revision, path, new object()));
        public Task<StorageLocation> RelocateAsync(StorageRelocationConfirmation original, CancellationToken cancellationToken = default) => Save(original.Id, original.Revision, original.Path, cancellationToken);
    }
}
