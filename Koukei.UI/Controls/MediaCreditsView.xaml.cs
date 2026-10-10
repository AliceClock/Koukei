using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Koukei.Application.Models;
using Koukei.Application.Services;
using Koukei.UI.Dialogs;
using Koukei.UI.Helpers;
using Koukei.UI.Navigation;
using Koukei.UI.Pages;
using Koukei.UI.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Koukei.UI.Controls;

public sealed partial class MediaCreditsView : UserControl
{
    private MediaCreditsViewState? _state;
    private Frame? _frame;
    private CreditTarget _target = new(CreditEntityKind.Person, Guid.Empty);
    private bool _active;
    private bool _applying;
    private bool _loading;
    private bool _resumed;
    private CancellationTokenSource? _queryCts;
    private CancellationTokenSource? _lifetimeCts;
    private MediaContentChangeNotifier? _notifier;
    private readonly DispatcherTimer _searchTimer = new() { Interval = TimeSpan.FromMilliseconds(300) };
    public ObservableCollection<MediaCreditSectionViewModel> Sections { get; } = [];

    public MediaCreditsView()
    {
        InitializeComponent();
        _searchTimer.Tick += SearchTimer_Tick;
        FamilyBox.ItemsSource = new[] { Text("AllTypes"), Text("Family_Audio"), Text("Family_Video"), Text("Family_Images"), Text("Family_Other") };
    }

    internal void Activate(Guid personId, MediaCreditsViewState state, Frame frame) => Activate(new CreditTarget(CreditEntityKind.Person, personId), state, frame);
    internal void Activate(CreditTarget target, MediaCreditsViewState state, Frame frame)
    {
        Deactivate();
        _target = target; _state = state; _frame = frame; _active = true;
        _resumed = false;
        _lifetimeCts = new(); _queryCts = CancellationTokenSource.CreateLinkedTokenSource(_lifetimeCts.Token);
        _applying = true;
        SearchBox.Text = state.SearchText; FamilyBox.SelectedIndex = state.FamilyIndex;
        AutomationProperties.SetAutomationId(this, target.Kind == CreditEntityKind.Person ? "PagePersonDetail" : "PageStudioDetail");
        AutomationProperties.SetName(this, Text(target.Kind == CreditEntityKind.Person ? "PersonTitle" : "StudioTitle"));
        Sections.Clear();
        foreach (var section in state.Sections) { section.IsLoading = false; Sections.Add(section); }
        ApplyIdentity(); _applying = false;
        _notifier = LibraryServices.Get(this).GetService<MediaContentChangeNotifier>();
        if (_notifier is not null) _notifier.Changed += Content_Changed;
        if (IsLoaded) Resume();
    }

    internal void Deactivate()
    {
        if (_active && _state is not null)
        {
            _state.ScrollOffset = MediaCreditShelf.FindScroll(SectionsList)?.VerticalOffset ?? _state.ScrollOffset;
            if (_state.SearchText != SearchBox.Text || _state.FamilyIndex != Math.Max(0, FamilyBox.SelectedIndex))
            {
                _state.SearchText = SearchBox.Text ?? "";
                _state.FamilyIndex = Math.Max(0, FamilyBox.SelectedIndex);
                _state.Revision = -1;
            }
        }
        _active = false; _searchTimer.Stop();
        _queryCts?.Cancel(); _queryCts?.Dispose(); _queryCts = null;
        _lifetimeCts?.Cancel(); _lifetimeCts?.Dispose(); _lifetimeCts = null;
        if (_notifier is not null) _notifier.Changed -= Content_Changed;
        _notifier = null; _loading = false;
    }

    private void View_Loaded(object sender, RoutedEventArgs e) => Resume();
    private void SectionsList_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        // ActualWidth is not a change-notifying binding source. Bound the header explicitly
        // so its toolbar and identity remeasure when the native window narrows.
        Header.Width = Math.Max(0, e.NewSize.Width);
    }
    private void Resume()
    {
        if (!_active || _state is null || _loading) return;
        if (!_state.Initialized || _state.Revision != (_notifier?.Revision ?? 0)) _ = LoadAsync(true);
        else { UpdateState(); RestorePosition(); }
        _resumed = true;
    }
    private void Content_Changed(object? sender, EventArgs e) => DispatcherQueue.TryEnqueue(() => { if (_active) _ = LoadAsync(true); });

    private async Task LoadAsync(bool restore)
    {
        if (!_active || _state is null || _lifetimeCts is null) return;
        if (restore && _state.Initialized && _resumed) _state.ScrollOffset = MediaCreditShelf.FindScroll(SectionsList)?.VerticalOffset ?? _state.ScrollOffset;
        _queryCts?.Cancel(); _queryCts?.Dispose();
        var cts = _queryCts = CancellationTokenSource.CreateLinkedTokenSource(_lifetimeCts.Token);
        var token = cts.Token;
        var state = _state;
        var revision = _notifier?.Revision ?? 0;
        var countsLoaded = false;
        _loading = true;
        foreach (var section in Sections) { section.IsLoading = false; section.Notify(); }
        InfoBarFeedback.SetConditionOpen(Feedback, false);
        StatePresenter.State = state.Initialized ? PageViewState.Refreshing : PageViewState.InitialLoading;
        StatePresenter.Title = Text("Loading");
        RefreshButton.IsEnabled = false;
        try
        {
            using var scope = LibraryServices.Get(this).CreateScope();
            var bus = scope.ServiceProvider.GetRequiredService<IMediaCreditsBus>();
            var identity = _target.Kind == CreditEntityKind.Person ? await bus.GetPersonAsync(_target.EntityId, token) : await bus.GetStudioAsync(_target.EntityId, token);
            token.ThrowIfCancellationRequested();
            if (identity is null)
            {
                state.Identity = null; state.Sections.Clear(); Sections.Clear(); state.Initialized = false;
                StatePresenter.State = PageViewState.Error; StatePresenter.Title = Text("NotFound");
                StatePresenter.Description = Text("NotFoundDescription"); StatePresenter.RetryText = Text("Retry"); return;
            }
            var counts = await bus.GetSectionsAsync(_target, Query(), token);
            token.ThrowIfCancellationRequested();
            var previous = restore ? Sections.ToDictionary(x => x.Section) : new Dictionary<MediaCreditSection, MediaCreditSectionViewModel>();
            var rows = counts.Select(count => previous.TryGetValue(count.Section, out var old) ? old : new(count.Section, count.Count)).ToList();
            foreach (var row in rows)
            {
                row.Total = counts.Single(x => x.Section == row.Section).Count;
                row.NeedsRefresh = true; row.IsLoading = false; row.Error = null;
            }
            state.Identity = identity; state.Total = counts.Sum(x => x.Count); state.Revision = revision; state.Initialized = true;
            // Preserve retained section objects and their native horizontal scroll containers.
            for (var index = 0; index < rows.Count; index++)
            {
                var row = rows[index];
                if (!Sections.Contains(row)) Sections.Insert(index, row);
                else if (!ReferenceEquals(Sections[index], row)) Sections.Move(Sections.IndexOf(row), index);
            }
            while (Sections.Count > rows.Count) Sections.RemoveAt(Sections.Count - 1);
            state.Sections = rows;
            countsLoaded = true;
            ApplyIdentity(); UpdateState();
            foreach (var row in rows) row.Notify();
            if (restore) RestorePosition();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (token.IsCancellationRequested) return;
            if (state.Initialized) { UpdateState(); ShowError(ex); }
            else { StatePresenter.State = PageViewState.Error; StatePresenter.Title = Text("LoadFailed"); StatePresenter.Description = ex.Message; StatePresenter.RetryText = Text("Retry"); }
        }
        finally
        {
            if (ReferenceEquals(_queryCts, cts))
            {
                _loading = false; RefreshButton.IsEnabled = true;
                if (countsLoaded) foreach (var section in Sections) section.Notify();
            }
        }
    }

    private async void Shelf_LoadRequested(object? sender, EventArgs e)
    {
        if (!_active || _loading || _queryCts is null || sender is not MediaCreditShelf { Section: { } section } shelf || section.IsLoading) return;
        var token = _queryCts.Token;
        var refresh = section.NeedsRefresh;
        if (!refresh && section.NextCursor is null) return;
        section.IsLoading = true; section.Error = null; section.Notify();
        try
        {
            using var scope = LibraryServices.Get(this).CreateScope();
            var bus = scope.ServiceProvider.GetRequiredService<IMediaCreditsBus>();
            var rows = new List<MediaCreditCardViewModel>();
            var cursor = refresh ? null : section.NextCursor;
            var targetCount = refresh ? Math.Max(60, section.Items.Count) : 60;
            var total = section.Total;
            do
            {
                var query = Query(section.Section, cursor);
                var page = _target.Kind == CreditEntityKind.Person ? await bus.GetPersonWorksAsync(_target.EntityId, query, token)
                    : await bus.GetStudioWorksAsync(_target.EntityId, query, token);
                token.ThrowIfCancellationRequested();
                rows.AddRange(page.Items.Select(x => new MediaCreditCardViewModel(x)));
                total = page.TotalCount;
                cursor = page.NextCursor;
            } while (rows.Count < targetCount && cursor is not null);
            token.ThrowIfCancellationRequested();
            foreach (var row in rows) row.SetWidth((double)Microsoft.UI.Xaml.Application.Current.Resources["KoukeiCreditCardPreferredWidth"]);
            if (refresh)
            {
                var retained = section.Items.ToDictionary(x => x.Id);
                for (var i = 0; i < rows.Count; i++)
                {
                    var row = rows[i];
                    if (retained.TryGetValue(row.Id, out var old))
                    {
                        old.UpdateFrom(row);
                        if (!ReferenceEquals(section.Items[i], old)) section.Items.Move(section.Items.IndexOf(old), i);
                    }
                    else section.Items.Insert(i, row);
                }
                while (section.Items.Count > rows.Count) section.Items.RemoveAt(section.Items.Count - 1);
            }
            else foreach (var row in rows) section.Items.Add(row);
            section.Total = total; section.NextCursor = cursor; section.NeedsRefresh = false;
            UpdateState();
            if (refresh) shelf.RestorePosition();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) { if (!token.IsCancellationRequested) section.Error = ex.Message; }
        finally { if (!token.IsCancellationRequested) { section.IsLoading = false; section.Notify(); } }
    }
    private MediaCreditWorksQuery Query(MediaCreditSection? section = null, string? cursor = null) => new()
    { SearchText = _state?.SearchText, Family = _state?.FamilyIndex > 0 ? (MediaCreditWorkFamily)(_state.FamilyIndex - 1) : null, Section = section, Cursor = cursor, Take = 60 };

    private void ApplyIdentity()
    {
        var identity = _state?.Identity;
        IdentityName.Text = identity?.Name ?? "";
        ToolTipService.SetToolTip(IdentityName, identity?.Name ?? "");
        IdentityRoles.Text = identity is null ? "" : MediaCreditsText.Roles(identity.Roles);
        IdentityRoles.Visibility = string.IsNullOrEmpty(IdentityRoles.Text) ? Visibility.Collapsed : Visibility.Visible;
        IdentityCount.Text = identity is null ? "" : MediaCreditsText.Count(identity.WorkCount);
        IdentityArtwork.ImagePath = identity?.ImagePath;
        IdentityArtwork.Stretch = _target.Kind == CreditEntityKind.Studio ? Stretch.Uniform : Stretch.UniformToFill;
        BackgroundArtwork.ImagePath = identity?.BackgroundPath;
        AutomationProperties.SetName(IdentityArtwork, identity?.Name ?? "");
        Overview.Text = identity?.Overview ?? "";
        Overview.MaxLines = _state?.OverviewExpanded == true ? 0 : 4;
        ExpandButton.Content = Text(_state?.OverviewExpanded == true ? "Collapse" : "Expand");
        ExpandButton.Visibility = string.IsNullOrEmpty(Overview.Text) ? Visibility.Collapsed : Visibility.Visible;
        AddInfoButton.Visibility = string.IsNullOrEmpty(identity?.Overview) && identity?.Links.Count is not > 0 ? Visibility.Visible : Visibility.Collapsed;
        ExternalLinks.ItemsSource = identity?.Links;
    }
    private void UpdateState()
    {
        if (_state is null) return;
        StatePresenter.State = PageViewState.Content; StatePresenter.Title = ""; StatePresenter.Description = "";
        InlineEmpty.Visibility = Sections.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        var filtered = !string.IsNullOrWhiteSpace(_state.SearchText) || _state.FamilyIndex != 0;
        InlineEmptyText.Text = Text(filtered ? "NoResultsDescription" : "NoWorks");
        InlineEmptyAction.Content = Text(filtered ? "Clear" : "GoToLibrary");
        StatusText.Text = string.Format(Text("Status"), Sections.Sum(x => x.Items.Count), _state.Total);
    }
    private void RestorePosition()
    {
        var state = _state; var offset = state?.ScrollOffset ?? 0;
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            if (!_active || state != _state || state is null) return;
            SectionsList.UpdateLayout(); MediaCreditShelf.FindScroll(SectionsList)?.ChangeView(null, offset, null, true);
        });
    }
    private void QueryChanged()
    {
        if (_applying || !_active || _state is null) return;
        _state.SearchText = SearchBox.Text ?? ""; _state.FamilyIndex = Math.Max(0, FamilyBox.SelectedIndex);
        _state.ScrollOffset = 0; _state.FocusedId = null;
        _ = LoadAsync(false);
    }
    private void Search_TextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs e)
    {
        if (_applying || !_active || e.Reason != AutoSuggestionBoxTextChangeReason.UserInput) return;
        _queryCts?.Cancel(); _searchTimer.Stop(); _searchTimer.Start();
    }
    private void Search_QuerySubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs e) { _searchTimer.Stop(); QueryChanged(); }
    private void SearchTimer_Tick(object? sender, object e) { _searchTimer.Stop(); QueryChanged(); }
    private void Options_Changed(object sender, SelectionChangedEventArgs e) => QueryChanged();
    private void Refresh_Click(object sender, RoutedEventArgs e) => _ = LoadAsync(true);
    private void Retry_Requested(object? sender, EventArgs e) => _ = LoadAsync(true);
    private void Expand_Click(object sender, RoutedEventArgs e) { if (_state is not null) { _state.OverviewExpanded = !_state.OverviewExpanded; ApplyIdentity(); } }
    private async void ExternalLink_Click(object sender, RoutedEventArgs e)
    {
        try { if (sender is HyperlinkButton { Tag: string url } && Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https") await Windows.System.Launcher.LaunchUriAsync(uri); }
        catch (Exception ex) { ShowError(ex); }
    }
    private void EmptyAction_Click(object sender, RoutedEventArgs e)
    {
        if (_state is null) return;
        if (!string.IsNullOrWhiteSpace(_state.SearchText) || _state.FamilyIndex != 0)
        { _applying = true; SearchBox.Text = ""; FamilyBox.SelectedIndex = 0; _applying = false; QueryChanged(); SearchBox.Focus(FocusState.Programmatic); }
        else _frame?.Navigate(typeof(MediaCategoryPage), new MediaLibraryNavigationRoute(MediaLibraryItemKind.Video));
    }
    private void Shelf_WorkInvoked(object? sender, MediaCreditCardViewModel item)
    {
        if (!item.CanOpen || item.Work is null || _state is null) return;
        _state.FocusedId = item.Id;
        foreach (var section in Sections) if (section.Items.All(x => x.Id != item.Id)) section.FocusedId = null;
        if (MediaCreditNavigation.Resolve(item.Work) is { } destination) _frame?.Navigate(destination.PageType, destination.Route);
    }
    private async void Shelf_EditPeopleRequested(object? sender, MediaCreditCardViewModel item)
    {
        if (!_active || _state is null || _target.Kind != CreditEntityKind.Person) return;
        _state.FocusedId = item.Id;
        await MediaCreditAssociationDialog.EditAsync(this, item.Id, _target.EntityId, LibraryServices.Get(this));
    }
    private async void Edit_Click(object sender, RoutedEventArgs e) => await MetadataAsync(false);
    private async void Identify_Click(object sender, RoutedEventArgs e) => await MetadataAsync(true);
    private async Task MetadataAsync(bool identify)
    {
        if (!_active || _lifetimeCts is null) return;
        var token = _lifetimeCts.Token;
        EditButton.IsEnabled = false; IdentifyButton.IsEnabled = false;
        try
        {
            _ = identify ? await CreditMetadataDialogs.IdentifyAsync(XamlRoot, _target, token, LibraryServices.Get(this))
                : await CreditMetadataDialogs.EditAsync(XamlRoot, _target, token, LibraryServices.Get(this));
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) { if (!token.IsCancellationRequested) ShowError(ex); }
        finally { if (_active) { EditButton.IsEnabled = true; IdentifyButton.IsEnabled = true; } }
    }
    private void ShowError(Exception error) { Feedback.Title = Text("RefreshFailed"); Feedback.Message = error.Message; InfoBarFeedback.SetConditionOpen(Feedback, true); }
    private static string Text(string key) => MediaCreditsText.Get(key);
}
