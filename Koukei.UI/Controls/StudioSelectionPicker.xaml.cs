using System;
using System.Collections.Generic;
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

public sealed partial class StudioSelectionPicker : UserControl
{
    private readonly ObservableCollection<StudioChoice> _selected = [];
    private readonly ObservableCollection<StudioChoice> _candidates = [];
    private CancellationTokenSource? _searchCancellation;
    private string? _nextCursor;
    private bool _busy;
    private bool _retryAppend;
    public event EventHandler? SelectionChanged;
    public IReadOnlyList<MetadataStudioSelection> Selections => _selected.Select(x => x.Value).ToArray();

    public StudioSelectionPicker()
    {
        InitializeComponent();
        SelectedList.ItemsSource = _selected; CandidatesList.ItemsSource = _candidates;
        Unloaded += (_, _) => CancelSearch();
    }
    public void SetSelections(IReadOnlyList<MetadataStudioSelection> values)
    {
        _selected.Clear(); foreach (var value in values) _selected.Add(new(value));
    }
    private void CancelSearch()
    {
        _searchCancellation?.Cancel(); _searchCancellation?.Dispose(); _searchCancellation = null;
        _busy = false;
    }
    private static string Text(string key) => new ResourceLoader().GetString("StudioPicker_" + key);
    private async Task SearchAsync(bool append, bool debounce = false)
    {
        if (App.Services is null || append && (_busy || _nextCursor is null)) return;
        CancelSearch();
        if (!append) { _nextCursor = null; More.Visibility = Visibility.Collapsed; }
        var cancellation = _searchCancellation = new(); var token = cancellation.Token;
        _busy = true; _retryAppend = append; More.IsEnabled = false; Retry.Visibility = Visibility.Collapsed;
        try
        {
            if (debounce) await Task.Delay(250, token);
            using var scope = App.Services.CreateScope();
            var page = await scope.ServiceProvider.GetRequiredService<IMediaCreditsBus>().SearchStudiosAsync(new()
            { SearchText = Search.Text, IncludeUnlinked = true, Cursor = append ? _nextCursor : null, Take = 60 }, token);
            token.ThrowIfCancellationRequested();
            if (!ReferenceEquals(cancellation, _searchCancellation) || !IsLoaded) return;
            if (!append) _candidates.Clear();
            foreach (var item in page.Items)
                if (!_candidates.Any(choice => choice.Value.StudioId == item.Id))
                    _candidates.Add(new(new(item.Name, StudioId: item.Id, Disambiguation: item.Disambiguation), item.WorkCount));
            _nextCursor = page.NextCursor;
            More.Visibility = _nextCursor is not null ? Visibility.Visible : Visibility.Collapsed;
            Status.Text = page.TotalCount == 0 ? Text("NoResults") : string.Empty;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (ReferenceEquals(cancellation, _searchCancellation)) { Status.Text = error.Message; Retry.Visibility = Visibility.Visible; }
        }
        finally { if (ReferenceEquals(cancellation, _searchCancellation)) { _busy = false; More.IsEnabled = true; } }
    }
    private async void Existing_Expanding(Expander sender, ExpanderExpandingEventArgs args) => await SearchAsync(false);
    private async void Search_Changed(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    { if (args.Reason == AutoSuggestionBoxTextChangeReason.UserInput) await SearchAsync(false, true); }
    private async void Search_Submitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args) => await SearchAsync(false);
    private async void More_Click(object sender, RoutedEventArgs args) => await SearchAsync(true);
    private async void Retry_Click(object sender, RoutedEventArgs args) => await SearchAsync(_retryAppend);
    private void AddSelected_Click(object sender, RoutedEventArgs args)
    {
        if (CandidatesList.SelectedItem is not StudioChoice choice || _selected.Any(x => x.Value.StudioId == choice.Value.StudioId)) return;
        _selected.Add(choice); SelectedList.SelectedItem = choice; SelectionChanged?.Invoke(this, EventArgs.Empty);
    }
    private void Create_Click(object sender, RoutedEventArgs args)
    {
        if (string.IsNullOrWhiteSpace(NewName.Text)) { NewName.Focus(FocusState.Programmatic); return; }
        var choice = new StudioChoice(new(NewName.Text.Trim(), NewDraftId: Guid.NewGuid(),
            Disambiguation: string.IsNullOrWhiteSpace(NewNote.Text) ? null : NewNote.Text.Trim()));
        _selected.Add(choice); SelectedList.SelectedItem = choice;
        NewName.Text = string.Empty; NewNote.Text = string.Empty; SelectionChanged?.Invoke(this, EventArgs.Empty);
    }
    private void Remove_Click(object sender, RoutedEventArgs args)
    {
        if (SelectedList.SelectedItem is not StudioChoice choice) return;
        var index = _selected.IndexOf(choice); _selected.Remove(choice);
        if (_selected.Count > 0) SelectedList.SelectedIndex = Math.Min(index, _selected.Count - 1);
        SelectedList.Focus(FocusState.Programmatic); SelectionChanged?.Invoke(this, EventArgs.Empty);
    }
    private void Move(int direction)
    {
        var index = SelectedList.SelectedIndex; var target = index + direction;
        if (index < 0 || target < 0 || target >= _selected.Count) return;
        _selected.Move(index, target); SelectedList.SelectedIndex = target;
        SelectedList.Focus(FocusState.Programmatic); SelectionChanged?.Invoke(this, EventArgs.Empty);
    }
    private void Up_Click(object sender, RoutedEventArgs args) => Move(-1);
    private void Down_Click(object sender, RoutedEventArgs args) => Move(1);
    private sealed record StudioChoice(MetadataStudioSelection Value, int? WorkCount = null)
    {
        public string Label => string.Join(" · ", new[] { Value.Name, Value.Disambiguation,
            WorkCount is { } count ? string.Format(Text("WorkCount"), count) : null,
            Value.StudioId?.ToString("N")[..8] ?? Text("Draft") }.Where(x => !string.IsNullOrWhiteSpace(x)));
    }
}
