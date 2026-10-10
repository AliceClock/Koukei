using Koukei.Application.Services;
using Koukei.UI.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.ApplicationModel.Resources;

namespace Koukei.UI.Dialogs;

public sealed partial class UnassignedFilesDialog : ContentDialog
{
    public UnassignedFilesModel Model { get; }
    public UnassignedFilesDialog(IServiceScopeFactory scopes)
    {
        var resources = new ResourceLoader();
        Model = new(async (query, token) =>
        {
            using var scope = scopes.CreateScope();
            return await scope.ServiceProvider.GetRequiredService<IMediaFileBus>().SearchFilesAsync(query, token);
        }, resources.GetString);
        InitializeComponent();
    }
    private async void Dialog_Opened(ContentDialog sender, ContentDialogOpenedEventArgs args) => await Model.LoadAsync();
    private void Dialog_Closed(ContentDialog sender, ContentDialogClosedEventArgs args) => Model.Dispose();
    private async void Refresh_Click(object sender, RoutedEventArgs args) => await Model.LoadAsync();
    private async void More_Click(object sender, RoutedEventArgs args) => await Model.LoadAsync(true);
    private async void Retry_Click(object sender, RoutedEventArgs args) => await Model.RetryAsync();
}
