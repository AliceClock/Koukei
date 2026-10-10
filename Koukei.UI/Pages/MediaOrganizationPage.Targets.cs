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
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;

namespace Koukei.UI.Pages;

public sealed partial class MediaOrganizationPage
{
    private async void ManagementCollectionSearch_Click(object sender, RoutedEventArgs e) => await SearchManagementTargetAsync(false);
    private async void ManagementSeasonSearch_Click(object sender, RoutedEventArgs e) => await SearchManagementTargetAsync(true);

    private async Task SearchManagementTargetAsync(bool season)
    {
        if (ManagementWriteBusy || Services is null || SelectedItems().Count == 0) return;
        var category = GetEffectiveDraft(SelectedItems()[0]).TargetCategory;
        var parent = (CollectionEditor.SelectedItem as OrganizationTargetOption)?.ExistingId;
        var kind = season ? MediaCollectionKind.TvSeason : CollectionKindFor(category);
        if (kind is null || season && parent is null) return;
        var items = new ObservableCollection<MediaOrganizationTarget>();
        var search = new AutoSuggestBox { PlaceholderText = Text("Management_TargetSearch", "Search all targets"),
            QueryIcon = new SymbolIcon(Symbol.Find), Style = (Style)Microsoft.UI.Xaml.Application.Current.Resources["KoukeiSearchBoxStyle"] };
        AutomationProperties.SetName(search, Text("Management_TargetSearch", "Search all targets"));
        var list = new ListView { ItemsSource = items, DisplayMemberPath = nameof(MediaOrganizationTarget.Name), SelectionMode = ListViewSelectionMode.Single,
            MaxHeight = (double)Microsoft.UI.Xaml.Application.Current.Resources["KoukeiMetadataCandidateListMaxHeight"] };
        AutomationProperties.SetAutomationId(list, "ManagementTargetResults");
        var more = new Button { Content = Text("MediaOrganization_LoadMore.Content", "Load more") };
        AutomationProperties.SetAutomationId(more, "ManagementTargetMore");
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap };
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        var layout = new Grid { RowSpacing = (double)Microsoft.UI.Xaml.Application.Current.Resources["KoukeiSpace12"] };
        foreach (var height in new[] { GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto, GridLength.Auto }) layout.RowDefinitions.Add(new() { Height = height });
        layout.Children.Add(search); Grid.SetRow(list, 1); layout.Children.Add(list); Grid.SetRow(status, 2); layout.Children.Add(status); Grid.SetRow(more, 3); layout.Children.Add(more);
        var dialog = new ContentDialog { XamlRoot = XamlRoot, Title = Text("Management_TargetSearch", "Search all targets"), Content = layout,
            PrimaryButtonText = Text("Management_ChooseTarget", "Choose target"), CloseButtonText = Text("Metadata_Common_Cancel", "Cancel"), IsPrimaryButtonEnabled = false };
        using var scope = Services.CreateScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMediaOrganizationBus>();
        CancellationTokenSource? pending = null;
        var generation = 0; var closed = false; string? cursor = null; var retryReset = true;
        more.Visibility = Visibility.Collapsed;
        async Task Load(bool reset, bool delay = false)
        {
            if (!reset && cursor is null) return;
            if (reset) { cursor = null; more.Visibility = Visibility.Collapsed; }
            retryReset = reset;
            pending?.Cancel(); using var request = new CancellationTokenSource(); pending = request;
            var current = ++generation;
            try
            {
                more.IsEnabled = false;
                if (delay) await Task.Delay(300, request.Token);
                var result = await bus.GetTargetsAsync(new() { Kind = kind, ParentCollectionId = season ? parent : null,
                    SearchText = search.Text, Cursor = reset ? null : cursor, Take = PageSize }, request.Token);
                if (closed || request.IsCancellationRequested || current != generation) return;
                if (reset) items.Clear();
                foreach (var target in result.Items)
                    if (!items.Any(item => item.Id == target.Id)) items.Add(target);
                cursor = result.NextCursor;
                more.Visibility = cursor is not null ? Visibility.Visible : Visibility.Collapsed;
                status.Text = string.Format(Text("Management_TargetCount", "{0} of {1} targets"), items.Count, result.TotalCount);
            }
            catch (OperationCanceledException) { }
            catch (Exception error)
            {
                if (!closed && current == generation && !request.IsCancellationRequested)
                { status.Text = error.Message; more.Visibility = Visibility.Visible; }
            }
            finally { if (ReferenceEquals(pending, request)) { pending = null; more.IsEnabled = true; } }
        }
        search.TextChanged += async (_, _) => await Load(true, true);
        more.Click += async (_, _) => await Load(cursor is null && retryReset);
        list.SelectionChanged += (_, _) => dialog.IsPrimaryButtonEnabled = list.SelectedItem is MediaOrganizationTarget;
        dialog.Opened += async (_, _) => { search.Focus(FocusState.Keyboard); await Load(true); };
        var result = await dialog.ShowAsync(); closed = true; pending?.Cancel();
        if (result != ContentDialogResult.Primary || list.SelectedItem is not MediaOrganizationTarget selected) return;
        var editor = season ? SeasonEditor : CollectionEditor;
        var options = editor.Items.Cast<OrganizationTargetOption>().ToList();
        var option = options.FirstOrDefault(item => item.ExistingId == selected.Id) ?? OrganizationTargetOption.Existing(selected);
        if (!options.Contains(option)) options.Insert(Math.Max(0, options.Count - 1), option);
        _isUpdatingControls = true; editor.ItemsSource = options; _isUpdatingControls = false;
        editor.SelectedItem = option;
    }

    private void ManagementClearNumber_Click(object sender, RoutedEventArgs e)
    {
        if (ManagementWriteBusy || sender is not FrameworkElement { Tag: string field }) return;
        foreach (var item in SelectedItems())
        {
            var draft = GetOrCreateDraft(item);
            draft.RawNumbers[field] = string.Empty;
            if (field == "IndexNumber") { draft.IndexNumber = null; draft.IndexNumberTouched = true; }
            else { draft.ParentIndexNumber = null; draft.ParentIndexNumberTouched = true; }
            MarkDraft(item, draft);
        }
        _isUpdatingControls = true;
        (field == "IndexNumber" ? IndexNumberBox : ParentIndexNumberBox).Text = string.Empty;
        _isUpdatingControls = false;
    }
}
