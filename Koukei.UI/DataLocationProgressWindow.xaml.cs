using Koukei.UI.Helpers;
using Microsoft.UI.Xaml;
using Microsoft.UI.Windowing;
using Microsoft.Windows.ApplicationModel.Resources;
using System.Threading;
using System;
using Windows.Graphics;

namespace Koukei.UI;

internal sealed partial class DataLocationProgressWindow : Window
{
    private readonly CancellationTokenSource cancellation = new();
    private readonly ResourceLoader resources = new();
    private bool allowClose;
    internal CancellationToken CancellationToken => cancellation.Token;

    public DataLocationProgressWindow()
    {
        InitializeComponent();
        Title = resources.GetString("DataLocationProgressTitle.Text");
        Root.RequestedTheme = ThemeHelper.SavedTheme;
        AppWindow.Resize(new SizeInt32(560, 360));
        Root.Loaded += (_, _) =>
        {
            var scale = Root.XamlRoot?.RasterizationScale ?? 1d;
            AppWindow.Resize(new SizeInt32((int)Math.Ceiling(560 * scale), (int)Math.Ceiling(360 * scale)));
            UpdateMinimumSize();
        };
        Root.SizeChanged += (_, _) => UpdateMinimumSize();
        AppWindow.Closing += (_, args) =>
        {
            args.Cancel = !allowClose;
            if (!allowClose) CancelOperation();
        };
        ShowPhase("DataLocationProgressArchive");
    }

    internal void ShowPhase(string resourceKey) => StatusText.Text = resources.GetString(resourceKey);
    private void UpdateMinimumSize()
    {
        if (AppWindow.Presenter is not OverlappedPresenter presenter) return;
        var scale = Root.XamlRoot?.RasterizationScale ?? 1d;
        presenter.PreferredMinimumWidth = (int)Math.Ceiling(480 * scale);
        presenter.PreferredMinimumHeight = (int)Math.Ceiling(320 * scale);
    }
    private void Cancel_Click(object sender, RoutedEventArgs args) => CancelOperation();
    private void CancelOperation()
    {
        CancelButton.IsEnabled = false;
        ShowPhase("DataLocationProgressCanceling");
        cancellation.Cancel();
    }
    internal void Complete()
    {
        allowClose = true;
        Close();
        cancellation.Dispose();
    }
}
