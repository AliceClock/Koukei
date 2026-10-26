using Koukei.Application.Models;
using Koukei.Application.Services;
using Koukei.UI.Helpers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using System;
using System.Linq;

namespace Koukei.UI.Pages;

public sealed partial class MediaOrganizationPage
{
    private bool _initializingPrimaryFilter;
    private void PrimaryCategoryFilter_Loaded(object sender, RoutedEventArgs e)
    {
        if (PrimaryCategoryFilter.ItemsSource is not null) return;
        _initializingPrimaryFilter = true;
        var choices = new[] { new WorkspaceOption(null, MediaWorkspaceCatalog.Text("all")) }.Concat(MediaWorkspaceCatalog.Categories()).ToArray();
        PrimaryCategoryFilter.ItemsSource = choices;
        PrimaryCategoryFilter.SelectedItem = choices.FirstOrDefault(c => c.Key == _route.PrimaryCategory) ?? choices[0];
        AutomationProperties.SetName(PrimaryCategoryFilter, MediaWorkspaceCatalog.Text("classify"));
        _initializingPrimaryFilter = false;
    }
    private async void PrimaryCategoryFilter_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_initializingPrimaryFilter && _managementReady && IsLoaded) await LoadPageAsync(true);
    }
    private async void OnlyPrimaryPending_Click(object sender, RoutedEventArgs e) => await LoadPageAsync(true);

    private async void EditPrimaryCategory_Click(object sender, RoutedEventArgs e)
    {
        var selected = SelectedItems();
        if (selected.Count == 0 || Services is null || ManagementWriteBusy) return;
        try
        {
            using var scope = Services.CreateScope();
            var bus = scope.ServiceProvider.GetRequiredService<IMediaLibraryBus>();
            var ids = selected.Select(i => i.ItemId).ToArray();
            var revisions = await bus.ReadReclassificationRevisionsAsync(ids);
            var current = await bus.GetDetailAsync(ids[0]);
            var categories = MediaWorkspaceCatalog.Categories(true);
            var category = new ComboBox { ItemsSource = categories, DisplayMemberPath = "Name", HorizontalAlignment = HorizontalAlignment.Stretch };
            category.SelectedItem = categories.First(o => o.Key == (Preview?.RequiredPrimaryCategory ?? current?.PrimaryCategory));
            category.IsEnabled = Preview?.RequiredPrimaryCategory is null;
            // Only the chosen category's forms are offered; anything else lands in its "Other" tab.
            static WorkspaceOption[] FormsFor(string? key) => new[] { new WorkspaceOption(null, MediaWorkspaceCatalog.Text("unspecified")) }
                .Concat(key is null ? [] : MediaWorkspaceCatalog.Forms(key).Where(o => o.Key is not null)).ToArray();
            var form = new ComboBox { DisplayMemberPath = "Name", HorizontalAlignment = HorizontalAlignment.Stretch };
            void ShowForms(string? key, string? selected)
            {
                var forms = FormsFor(key);
                form.ItemsSource = forms;
                form.SelectedItem = forms.FirstOrDefault(o => o.Key == selected) ?? forms[0];
            }
            ShowForms((category.SelectedItem as WorkspaceOption)?.Key, current?.ContentForm);
            var formChanged = false;
            form.SelectionChanged += (_, _) => formChanged = true;
            category.SelectionChanged += (_, _) => ShowForms((category.SelectedItem as WorkspaceOption)?.Key, (form.SelectedItem as WorkspaceOption)?.Key);
            AutomationProperties.SetName(category, MediaWorkspaceCatalog.Text("classify"));
            AutomationProperties.SetName(form, MediaWorkspaceCatalog.Text("form"));
            var panel = new StackPanel { Spacing = (double)Microsoft.UI.Xaml.Application.Current.Resources["KoukeiSpace12"] };
            panel.Children.Add(category); panel.Children.Add(form);
            var dialog = new ContentDialog { XamlRoot = XamlRoot, Title = MediaWorkspaceCatalog.Text("classify"), Content = panel,
                PrimaryButtonText = MediaWorkspaceCatalog.Text("save"), CloseButtonText = MediaWorkspaceCatalog.Text("cancel") };
            if (await dialog.ShowAsync() != ContentDialogResult.Primary || category.SelectedItem is not WorkspaceOption choice) return;
            // A series' seasons and episodes move with it.
            await bus.AssignPrimaryCategoriesAsync(ids.Select(id => new PrimaryCategoryAssignment(id, choice.Key,
                (form.SelectedItem as WorkspaceOption)?.Key, formChanged, IncludeDescendants: true)).ToArray(), revisions);
            await LoadPageAsync(true);
        }
        catch (Exception error)
        {
            StatusInfoBar.Message = error.Message; StatusInfoBar.Severity = InfoBarSeverity.Error; StatusInfoBar.IsOpen = true;
        }
    }
}
