using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Koukei.Application.Models;
using Koukei.Application.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.ApplicationModel.Resources;

namespace Koukei.UI.Controls;

public sealed partial class MediaCollectionTargetPicker : UserControl
{
    public MediaCollectionKind Kind { get; set; } = MediaCollectionKind.MusicAlbum;
    public bool AllowNone { get; set; }
    private bool _loading;
    private bool _busy;
    private bool _retryAppend;
    private string? _nextCursor;
    private int _revision;
    private CancellationTokenSource? _searchCts;
    private readonly ObservableCollection<CollectionOption> _candidates = [];
    private Guid? _draftId;
    private Guid? _existingId;
    private long _existingRevision;
    private string? _selectedName;
    public event EventHandler? TargetChanged;
    public long ExistingRevision => _existingRevision;
    public Guid? ExistingId => Mode.SelectedIndex == 0 ? _existingId : null;
    public Guid? DraftId => Mode.SelectedIndex == 1 ? _draftId : null;
    public string? DraftName => Mode.SelectedIndex == 1 ? NewName.Text.Trim() : null;
    public string? SelectedName => Mode.SelectedIndex == 0 ? _selectedName : DraftName;
    public bool IsValid => AllowNone && Mode.SelectedIndex == 2 || ExistingId is not null || DraftId is not null && !string.IsNullOrWhiteSpace(DraftName);

    public MediaCollectionTargetPicker()
    {
        InitializeComponent();
        Candidates.ItemsSource = _candidates;
        Mode.SelectedIndex = 0;
        Unloaded += (_, _) => CancelSearch();
        Loaded += async (_, _) => { UpdateMode(); if (Mode.SelectedIndex == 0) await SearchAsync(false); };
    }
    private void CancelSearch()
    {
        _revision++;
        _searchCts?.Cancel();
        _searchCts?.Dispose();
        _searchCts = null;
        _busy = false;
    }

    public void SetTarget(Guid? existingId, Guid? draftId, string? name, long expectedRevision = 0)
    {
        _loading = true;
        CancelSearch();
        _candidates.Clear();
        More.Visibility = Retry.Visibility = Visibility.Collapsed;
        _existingId = existingId;
        _existingRevision = expectedRevision;
        _selectedName = existingId is null ? null : name;
        _draftId = draftId;
        Mode.SelectedIndex = draftId is not null ? 1 : existingId is not null ? 0 : AllowNone ? 2 : 0;
        Search.Text = draftId is null ? name ?? string.Empty : string.Empty;
        NewName.Text = existingId is null ? name ?? string.Empty : string.Empty;
        _loading = false;
        UpdateMode();
    }
    private async void ModeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (Search is null) return;
        CancelSearch();
        if (!_loading && Mode.SelectedIndex == 1) _draftId ??= Guid.NewGuid();
        UpdateMode();
        if (!_loading)
        {
            TargetChanged?.Invoke(this, EventArgs.Empty);
            if (Mode.SelectedIndex == 0 && IsLoaded) await SearchAsync(false);
        }
    }
    private void UpdateMode()
    {
        NoneOption.Visibility = AllowNone ? Visibility.Visible : Visibility.Collapsed;
        ExistingPanel.Visibility = Mode.SelectedIndex == 0 ? Visibility.Visible : Visibility.Collapsed;
        NewName.Visibility = Mode.SelectedIndex == 1 ? Visibility.Visible : Visibility.Collapsed;
        Status.Text = IsValid ? string.Empty : new ResourceLoader().GetString("CollectionTarget_Required");
    }
    private void NameChanged(object sender, TextChangedEventArgs e)
    {
        if (_loading || Status is null) return;
        if (Mode.SelectedIndex == 1) _draftId ??= Guid.NewGuid();
        UpdateMode(); TargetChanged?.Invoke(this, EventArgs.Empty);
    }
    private async void SearchChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs e)
    {
        if (_loading || e.Reason != AutoSuggestionBoxTextChangeReason.UserInput) return;
        _existingId = null; _selectedName = null;
        UpdateMode(); TargetChanged?.Invoke(this, EventArgs.Empty);
        await SearchAsync(false, true);
    }
    private async Task SearchAsync(bool append, bool debounce = false)
    {
        if (Koukei.UI.Helpers.LibraryServices.Get(this) is null || Mode.SelectedIndex != 0 || append && _busy) return;
        CancelSearch();
        _searchCts = new CancellationTokenSource();
        var token = _searchCts.Token;
        var revision = _revision;
        _busy = true;
        _retryAppend = append;
        More.IsEnabled = false;
        Retry.Visibility = Visibility.Collapsed;
        if (!append) { _candidates.Clear(); _nextCursor = null; }
        try
        {
            if (debounce) await Task.Delay(250, token);
            using var scope = Koukei.UI.Helpers.LibraryServices.Get(this).CreateScope();
            var page = await scope.ServiceProvider.GetRequiredService<IMediaCollectionBus>().SearchAsync(
                new MediaCollectionQuery { Kind = Kind, SearchText = Search.Text, Cursor = _nextCursor, Take = 60 }, token);
            if (revision != _revision || !IsLoaded) return;
            foreach (var item in page.Items)
                _candidates.Add(new CollectionOption(item.Id, item.Name, item.Revision,
                    string.Join(" · ", new[] { item.Name, string.Join(", ", item.Artists), item.ProductionYear?.ToString(), item.Id.ToString("N")[..8] }
                        .Where(text => !string.IsNullOrWhiteSpace(text)))));
            _nextCursor = page.NextCursor;
            More.Visibility = _nextCursor is not null ? Visibility.Visible : Visibility.Collapsed;
            UpdateMode();
            if (_candidates.Count == 0) Status.Text = new ResourceLoader().GetString("CollectionTarget_Empty");
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception exception)
        {
            if (revision == _revision) { Status.Text = exception.Message; Retry.Visibility = Visibility.Visible; }
        }
        finally
        {
            if (revision == _revision) { _busy = false; More.IsEnabled = true; }
        }
    }
    private async void SearchSubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs e) => await SearchAsync(false);
    private async void MoreClicked(object sender, RoutedEventArgs e) => await SearchAsync(true);
    private async void RetryClicked(object sender, RoutedEventArgs e) => await SearchAsync(_retryAppend);
    private void CandidateChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || Candidates.SelectedItem is not CollectionOption item) return;
        _existingId = item.Id; _existingRevision = item.Revision; _selectedName = item.Name;
        UpdateMode(); TargetChanged?.Invoke(this, EventArgs.Empty);
    }
    private sealed record CollectionOption(Guid Id, string Name, long Revision, string Label);
}
