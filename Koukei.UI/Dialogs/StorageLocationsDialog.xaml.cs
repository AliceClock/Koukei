using Koukei.Application.Models;
using Koukei.UI.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.ApplicationModel.Resources;

namespace Koukei.UI.Dialogs;

public sealed partial class StorageLocationsDialog : ContentDialog
{
    public StorageLocationEditor Model { get; }
    public string? RequestedScanPath { get; private set; }
    public StorageLocationsDialog(IServiceScopeFactory scopes)
    {
        var resources = new ResourceLoader();
        Model = new(scopes, resources.GetString);
        InitializeComponent();
    }
    private async void Dialog_Opened(ContentDialog sender, ContentDialogOpenedEventArgs args) => await Model.LoadAsync();
    private void Dialog_Closed(ContentDialog sender, ContentDialogClosedEventArgs args) => Model.Dispose();
    private void Root_Selected(object sender, SelectionChangedEventArgs args) => Model.Select(RootsList.SelectedItem as StorageLocation);
    private void Add_Click(object sender, RoutedEventArgs args) { RootsList.SelectedItem = null; Model.Select(null); PathBox.Focus(FocusState.Programmatic); }
    private async void Refresh_Click(object sender, RoutedEventArgs args) => await Model.LoadAsync();
    private async void More_Click(object sender, RoutedEventArgs args) => await Model.LoadAsync(true);
    private void Scan_Click(object sender, RoutedEventArgs args)
    {
        if (Model.ScanPath is not { } path) return;
        RequestedScanPath = path;
        Hide();
    }
    private async void Save_Click(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        var deferral = args.GetDeferral();
        try { args.Cancel = !await Model.SaveAsync(); }
        finally { deferral.Complete(); }
    }
}
