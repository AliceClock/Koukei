using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Koukei.Application.Models;
using Koukei.Application.Services;
using Koukei.UI.Controls;
using Koukei.UI.Helpers;
using Koukei.UI.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.ApplicationModel.Resources;

namespace Koukei.UI.Dialogs;

public sealed partial class MediaCreditAssociationDialog : ContentDialog
{
    private readonly Guid _itemId;
    private readonly IServiceProvider _services;
    private readonly Guid? _focusedPerson;
    private readonly CancellationTokenSource _lifetime = new();
    private CancellationTokenSource? _search;
    private readonly ObservableCollection<CreditCandidateViewModel> _candidates = [];
    private MediaCreditAssociationDraft? _draft;
    private int _searchRevision;
    private int _total;
    private string? _nextCursor;
    private bool _saving;
    private bool _searching;
    private bool _saved;
    private static string Text(string key) => new ResourceLoader().GetString("Association_" + key);

    public MediaCreditAssociationDialog(Guid itemId, Guid? focusedPerson = null, IServiceProvider? services = null)
    {
        _services = services ?? App.Services;
        _itemId = itemId; _focusedPerson = focusedPerson;
        InitializeComponent();
        Resources["ContentDialogMaxWidth"] = (double)Microsoft.UI.Xaml.Application.Current.Resources["KoukeiDialogStandardMaxWidth"] + (double)Microsoft.UI.Xaml.Application.Current.Resources["KoukeiAssociationChromeWidth"];
        Title = Text("Title"); PrimaryButtonText = Text("Save"); SecondaryButtonText = Text("Cancel");
        IsPrimaryButtonEnabled = false; AddPerson.IsEnabled = false;
        Candidates.ItemsSource = _candidates;
        Opened += async (_, _) => { ResizeBody(); await LoadAsync(); };
        Closing += (_, args) => args.Cancel = _saving;
        Closed += (_, _) => { _lifetime.Cancel(); CancelSearch(); };
    }

    public static async Task<bool> EditAsync(FrameworkElement owner, Guid itemId, Guid? focusedPerson = null, IServiceProvider? services = null)
    {
        if (App.Services is null || owner.XamlRoot is null) return false;
        var dialog = new MediaCreditAssociationDialog(itemId, focusedPerson, services) { XamlRoot = owner.XamlRoot, RequestedTheme = owner.ActualTheme };
        void Leaving(object sender, RoutedEventArgs args) { dialog._lifetime.Cancel(); dialog.Hide(); }
        void Resized(XamlRoot sender, XamlRootChangedEventArgs args) => dialog.ResizeBody();
        var root = owner.XamlRoot;
        owner.Unloaded += Leaving; root.Changed += Resized;
        try
        {
            await dialog.ShowAsync();
            return dialog._saved;
        }
        finally
        {
            owner.Unloaded -= Leaving; root.Changed -= Resized;
            dialog._lifetime.Cancel(); dialog.CancelSearch(); dialog._lifetime.Dispose();
        }
    }
    private void ResizeBody()
    {
        if (XamlRoot is null) return;
        Body.Height = Math.Max((double)Microsoft.UI.Xaml.Application.Current.Resources["KoukeiAssociationBodyMinimumHeight"],
            Math.Min((double)Microsoft.UI.Xaml.Application.Current.Resources["KoukeiAssociationBodyHeight"], XamlRoot.Size.Height - (double)Microsoft.UI.Xaml.Application.Current.Resources["KoukeiAssociationChromeHeight"]));
        Body.Width = Math.Max(0, Math.Min((double)Microsoft.UI.Xaml.Application.Current.Resources["KoukeiDialogStandardMaxWidth"], XamlRoot.Size.Width - (double)Microsoft.UI.Xaml.Application.Current.Resources["KoukeiAssociationChromeWidth"]));
    }
    private async Task LoadAsync()
    {
        Progress.Visibility = Visibility.Visible; IsPrimaryButtonEnabled = false; EditorScaffold.IsEnabled = false;
        try
        {
            using var scope = _services.CreateScope();
            var editor = await scope.ServiceProvider.GetRequiredService<IMediaCreditAssociationBus>().GetEditorAsync(_itemId, _lifetime.Token);
            _lifetime.Token.ThrowIfCancellationRequested();
            Title = MediaCreditsText.Manage(editor.PresentationKind);
            _draft = new(editor, role => MediaCreditsText.Role(role, editor.PresentationKind)); People.ItemsSource = _draft.People; ItemName.Text = editor.Name;
            void UpdateEmpty() => EmptyPeople.Visibility = _draft.People.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            _draft.People.CollectionChanged += (_, _) => UpdateEmpty(); UpdateEmpty();
            AddPerson.IsEnabled = true; IsPrimaryButtonEnabled = true;
            InfoBarFeedback.SetConditionOpen(Feedback, false);
            if (_focusedPerson is { } id && _draft.People.FirstOrDefault(x => x.Id == id) is { } person) FocusPerson(person);
        }
        catch (OperationCanceledException) { }
        catch (Exception e) { ShowError(e); }
        finally { EditorScaffold.IsEnabled = true; Progress.Visibility = Visibility.Collapsed; }
    }
    private async void Reload_Click(object sender, RoutedEventArgs args) => await LoadAsync();
    private async void Save_Click(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        args.Cancel = true;
        if (_draft is null || Picker.Visibility == Visibility.Visible || NewPerson.Visibility == Visibility.Visible) return;
        var deferral = args.GetDeferral(); _saving = true; EditorScaffold.IsEnabled = false; IsPrimaryButtonEnabled = false; IsSecondaryButtonEnabled = false;
        Progress.Visibility = Visibility.Visible;
        try
        {
            var request = _draft.SaveRequest();
            using var scope = _services.CreateScope();
            await scope.ServiceProvider.GetRequiredService<IMediaCreditAssociationBus>().SaveAsync(request, _lifetime.Token);
            _saved = true; args.Cancel = false;
        }
        catch (OperationCanceledException) { }
        catch (Exception e) { ShowError(e); }
        finally
        {
            _saving = false; EditorScaffold.IsEnabled = true; IsPrimaryButtonEnabled = true; IsSecondaryButtonEnabled = true;
            Progress.Visibility = Visibility.Collapsed; deferral.Complete();
            if (_lifetime.IsCancellationRequested) Hide();
        }
    }
    private void ShowError(Exception e)
    {
        var code = e is MediaCreditAssociationException problem ? problem.Code : "Failed";
        Feedback.Message = Text(code); Retry.Visibility = code is "Conflict" or "Deleted" || _draft is null ? Visibility.Visible : Visibility.Collapsed;
        InfoBarFeedback.SetConditionOpen(Feedback, true);
    }
    private async void AddPerson_Click(object sender, RoutedEventArgs args)
    {
        Picker.Visibility = Visibility.Visible; IsPrimaryButtonEnabled = false; await SearchAsync(false); Search.Focus(FocusState.Programmatic);
    }
    private void PickerBack_Click(object sender, RoutedEventArgs args) => ClosePicker();
    private void ClosePicker()
    {
        CancelSearch(); Picker.Visibility = NewPerson.Visibility = Visibility.Collapsed; IsPrimaryButtonEnabled = _draft is not null;
        AddPerson.Focus(FocusState.Programmatic);
    }
    private void NewPerson_Click(object sender, RoutedEventArgs args)
    { CancelSearch(); NewName.Text = Search.Text; NewPerson.Visibility = Visibility.Visible; NewName.Focus(FocusState.Programmatic); }
    private void NewBack_Click(object sender, RoutedEventArgs args) => NewPerson.Visibility = Visibility.Collapsed;
    private void CreateDraft_Click(object sender, RoutedEventArgs args)
    {
        if (_draft is null) return;
        if (string.IsNullOrWhiteSpace(NewName.Text)) { ShowError(new MediaCreditAssociationException("Invalid")); return; }
        var person = _draft.Add(Guid.NewGuid(), NewName.Text.Trim(), null, true); ClosePicker(); FocusPerson(person);
    }
    private void Select_Click(object sender, RoutedEventArgs args)
    {
        if (_draft is null || Candidates.SelectedItem is not CreditCandidateViewModel selected) return;
        var value = selected.Candidate; var person = _draft.Add(value.Id, value.Name, value.ImagePath, false); ClosePicker(); FocusPerson(person);
    }
    private void CancelSearch() { _searchRevision++; _search?.Cancel(); _search?.Dispose(); _search = null; _searching = false; }
    private async void Search_TextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    { if (args.Reason == AutoSuggestionBoxTextChangeReason.UserInput) await SearchAsync(false, true); }
    private async void Search_QuerySubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args) => await SearchAsync(false);
    private async void More_Click(object sender, RoutedEventArgs args) => await SearchAsync(true);
    private async Task SearchAsync(bool append, bool debounce = false)
    {
        if (append && _searching) return;
        CancelSearch(); _search = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        var token = _search.Token; var revision = _searchRevision; var text = Search.Text;
        if (!append) { _candidates.Clear(); _total = 0; _nextCursor = null; }
        _searching = true; More.IsEnabled = false;
        try
        {
            if (debounce) await Task.Delay(300, token);
            using var scope = _services.CreateScope();
            var page = await scope.ServiceProvider.GetRequiredService<IMediaCreditAssociationBus>().SearchPeopleAsync(text, _nextCursor, 60, token);
            if (revision != _searchRevision || token.IsCancellationRequested) return;
            foreach (var candidate in page.Items) _candidates.Add(new(candidate));
            _total = page.TotalCount;
            _nextCursor = page.NextCursor;
            SearchStatus.Text = _total == 0 ? Text("NoCandidates") : string.Format(Text("CandidateCount"), _candidates.Count, _total);
        }
        catch (OperationCanceledException) { }
        catch (Exception) { if (revision == _searchRevision) { SearchStatus.Text = Text("SearchFailed"); _total = Math.Max(_total, _candidates.Count + 1); } }
        finally { if (revision == _searchRevision) { _searching = false; More.IsEnabled = _nextCursor is not null || _candidates.Count == 0 && _total > 0; } }
    }
    private void FocusPerson(CreditPersonDraft person)
    {
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            if (_lifetime.IsCancellationRequested) return;
            // Realize newly inserted rows after the picker has left the layout.
            People.UpdateLayout();
            People.ScrollIntoView(person, ScrollIntoViewAlignment.Leading);
            People.UpdateLayout();
            if (People.ContainerFromItem(person) is Control container) container.Focus(FocusState.Programmatic);
        });
    }
    private void People_ContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (!args.InRecycleQueue && args.Item is CreditPersonDraft person)
        { AutomationProperties.SetName(args.ItemContainer, person.Name); AutomationProperties.SetAutomationId(args.ItemContainer, "AssociationPerson_" + person.Id.ToString("N")); }
    }
    private void PersonUp_Click(object sender, RoutedEventArgs args) => MovePerson(sender, -1);
    private void PersonDown_Click(object sender, RoutedEventArgs args) => MovePerson(sender, 1);
    private void MovePerson(object sender, int direction)
    { if (_draft is not null && sender is Button { Tag: CreditPersonDraft person }) { MediaCreditAssociationDraft.Move(_draft.People, person, direction); FocusPerson(person); } }
    private void RemovePerson_Click(object sender, RoutedEventArgs args)
    { if (_draft is not null && sender is Button { Tag: CreditPersonDraft person }) { _draft.People.Remove(person); AddPerson.Focus(FocusState.Programmatic); } }
    private void AddRole_Click(object sender, RoutedEventArgs args)
    {
        if (_draft is null || sender is not Button { Tag: CreditPersonDraft person }) return;
        var role = new CreditParticipationDraft(_draft.Choices, _draft.Choices[0].Value, null);
        person.Roles.Add(role); FocusRole(role);
    }
    private void RoleUp_Click(object sender, RoutedEventArgs args) => MoveRole(sender, -1);
    private void RoleDown_Click(object sender, RoutedEventArgs args) => MoveRole(sender, 1);
    private void MoveRole(object sender, int direction)
    {
        if (_draft is null || sender is not Button { Tag: CreditParticipationDraft role }) return;
        if (_draft.People.FirstOrDefault(x => x.Roles.Contains(role)) is { } person)
        { MediaCreditAssociationDraft.Move(person.Roles, role, direction); FocusRole(role); }
    }
    private void FocusRole(CreditParticipationDraft role) => DispatcherQueue.TryEnqueue(() =>
    {
        if (_lifetime.IsCancellationRequested) return;
        People.UpdateLayout();
        ComboBox? Find(DependencyObject node)
        {
            if (node is ComboBox { DataContext: CreditParticipationDraft value } box && ReferenceEquals(value, role)) return box;
            for (var i = 0; i < Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(node); i++)
                if (Find(Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(node, i)) is { } found) return found;
            return null;
        }
        if (Find(People) is { } target) { target.StartBringIntoView(); target.Focus(FocusState.Programmatic); }
    });
    private void RemoveRole_Click(object sender, RoutedEventArgs args)
    {
        if (_draft is null || sender is not Button { Tag: CreditParticipationDraft role }) return;
        if (_draft.People.FirstOrDefault(x => x.Roles.Contains(role)) is not { } person) return;
        person.Roles.Remove(role); if (person.Roles.Count == 0) _draft.People.Remove(person);
        AddPerson.Focus(FocusState.Programmatic);
    }
}
