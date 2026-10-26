using System;
using System.Globalization;
using System.Linq;
using Koukei.UI.Controls;
using Koukei.UI.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Koukei.UI.Pages;

/// <summary>
/// The add window shows this page from the moment it opens. Before anything is analysed the workspace shows how
/// to start (导入为, the drop zone and sources left from an earlier session). From then on the preview library is
/// media management in every view; files that could not be read are in the 文件 view, as in the library.
/// </summary>
public sealed partial class MediaOrganizationPage
{
    private enum PreviewPanel { None, Start }

    private bool _syncingPreviewType;
    private string _pendingSourcesKey = string.Empty;

    private PreviewPanel CurrentPreviewPanel() =>
        Preview is { } preview && _reviewKind == ManagementReviewKind.None && preview.IsStarting() ? PreviewPanel.Start : PreviewPanel.None;

    private void OnPreviewAttached(MediaPreviewSession preview)
    {
        preview.Changed += (_, _) => DispatcherQueue.TryEnqueue(() => { if (!_detached) UpdateManagementUi(); });
        preview.MessageRaised += (_, _) => DispatcherQueue.TryEnqueue(ShowPreviewMessage);
        ShowPreviewMessage();
    }

    private void ShowPreviewMessage()
    {
        if (_detached || Preview?.TakeMessage() is not { } message) return;
        ShowStatus(message.Text, null, message.Severity);
    }

    /// <summary>Shows the panel the add window needs, and keeps the header and footer to what applies there.</summary>
    private void UpdatePreviewPanels()
    {
        var panel = CurrentPreviewPanel();
        PreviewStartPanel.Visibility = panel == PreviewPanel.Start ? Visibility.Visible : Visibility.Collapsed;
        ManagementReviewPanel.Visibility = _reviewKind != ManagementReviewKind.None ? Visibility.Visible : Visibility.Collapsed;
        if (panel == PreviewPanel.Start && Preview is { } preview) UpdatePreviewStart(preview);
    }

    private void UpdatePreviewStart(MediaPreviewSession preview)
    {
        var busy = preview.Activity is not null;
        if (PreviewTypeChoices.ItemsSource is null) PreviewTypeChoices.ItemsSource = preview.TypeOptions;
        var locked = preview.TypeLocked();
        var selected = preview.SelectedType();
        _syncingPreviewType = true;
        try { PreviewTypeChoices.SelectedItem = selected; }
        finally { _syncingPreviewType = false; }
        PreviewTypeChoices.Visibility = locked is null ? Visibility.Visible : Visibility.Collapsed;
        PreviewTypeChoices.IsEnabled = !busy;
        PreviewTypeDescription.Text = locked ?? selected?.Description ?? string.Empty;

        var accent = preview.IsDropTarget;
        PreviewDropOutline.Stroke = (Brush)Microsoft.UI.Xaml.Application.Current.Resources[accent ? "KoukeiAccentBrush" : "KoukeiStrokeStrongBrush"];
        PreviewDropOutline.Fill = (Brush)Microsoft.UI.Xaml.Application.Current.Resources[accent ? "KoukeiAccentSoftBrush" : "KoukeiSurfaceBrush"];

        var pending = preview.PendingSources();
        // With sources waiting, analysing them is the one primary command; otherwise choosing a folder is.
        PreviewStartFolderButton.Style = pending.Count == 0 ? (Style)Microsoft.UI.Xaml.Application.Current.Resources["KoukeiPrimaryButtonStyle"] : null;
        PreviewStartFolderButton.IsEnabled = PreviewStartFilesButton.IsEnabled = !busy;
        PreviewPendingSection.Visibility = pending.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        PreviewPendingCount.Text = pending.Count.ToString(CultureInfo.CurrentCulture);
        PreviewAnalyzePendingButton.Content = string.Format(CultureInfo.CurrentCulture, Text("MediaImport_AnalyzeSources", "Start analysing {0} sources"), pending.Count);
        PreviewAnalyzePendingButton.IsEnabled = !busy;
        var key = string.Join("|", pending.Select(source => $"{source.Path}:{source.IncludeSubfolders}")) + busy;
        if (key != _pendingSourcesKey)
        {
            _pendingSourcesKey = key;
            PreviewPendingList.Children.Clear();
            foreach (var source in pending) PreviewPendingList.Children.Add(CreatePendingSourceRow(preview, source, busy));
        }

        // Nothing is in the preview yet: the list, its views and the add commands have nothing to act on.
        PreviewBanner.Visibility = ManagementAreaSwitch.Visibility = Visibility.Collapsed;
        SummaryTextBlock.Text = pending.Count > 0
            ? string.Format(CultureInfo.CurrentCulture, Text(locked is null ? "MediaImport_HeadlinePendingTypeFormat" : "MediaImport_HeadlinePendingFormat", "{0} sources waiting for analysis"), pending.Count)
            : Text("MediaImport_HeadlineEmpty", "Drop files or folders here, or choose sources");
        ManagementHeadlineWarning.Visibility = Visibility.Collapsed;
        ManagementHeadlineGlyph.Visibility = Visibility.Visible;
        if (preview.ContextText is { } context) ManagementContextText.Text = context;
        PreviewFooterCommitButton.Visibility = ManagementBatchButton.Visibility = Visibility.Collapsed;
        if (!busy)
            ManagementScopeText.Text = IsCompactLayout ? string.Empty : Text(pending.Count > 0 ? "MediaImport_ScopeBeforeAnalysis" : "MediaImport_ScopeNoSources",
                "Analysis only reads file information; it writes nothing to the library and does not change files.");
    }

    private FrameworkElement CreatePendingSourceRow(MediaPreviewSession preview, MediaPreviewPendingSource source, bool busy)
    {
        var row = new ResponsiveGrid
        {
            Padding = (Thickness)Microsoft.UI.Xaml.Application.Current.Resources["KoukeiCardPadding"],
            ColumnSpacing = (double)Microsoft.UI.Xaml.Application.Current.Resources["KoukeiSpace12"],
            RowSpacing = (double)Microsoft.UI.Xaml.Application.Current.Resources["KoukeiSpace8"],
            Background = (Brush)Microsoft.UI.Xaml.Application.Current.Resources["KoukeiSurfaceBrush"],
            BorderBrush = (Brush)Microsoft.UI.Xaml.Application.Current.Resources["KoukeiStrokeBrush"],
            BorderThickness = new Thickness(1),
            CornerRadius = (CornerRadius)Microsoft.UI.Xaml.Application.Current.Resources["KoukeiRadiusControl"]
        };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        row.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var glyph = new FontIcon { Glyph = source.IsFolder ? "" : "", VerticalAlignment = VerticalAlignment.Top };
        AutomationProperties.SetAccessibilityView(glyph, Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Raw);
        row.Children.Add(glyph);
        var text = new StackPanel { Spacing = (double)Microsoft.UI.Xaml.Application.Current.Resources["KoukeiSpace4"] };
        var name = new TextBlock { Text = source.Name, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
        ToolTipService.SetToolTip(name, source.Path);
        AutomationProperties.SetName(name, source.Path);
        text.Children.Add(name);
        text.Children.Add(new TextBlock { Text = System.IO.Path.GetDirectoryName(source.Path) ?? string.Empty, Style = (Style)Microsoft.UI.Xaml.Application.Current.Resources["KoukeiCaptionTextStyle"], TextTrimming = TextTrimming.CharacterEllipsis });
        if (source.CanChangeSubfolders)
        {
            var subfolders = new CheckBox { Content = Text("MediaImport_IncludeSubdirectories/Content", "Include subfolders"), IsChecked = source.IncludeSubfolders, IsEnabled = !busy };
            subfolders.Click += (_, _) => preview.SetIncludeSubfolders(source, subfolders.IsChecked == true);
            text.Children.Add(subfolders);
        }
        Grid.SetColumn(text, 1);
        row.Children.Add(text);
        if (source.CanRemove)
        {
            var remove = new Button { Content = Text("MediaImport_RemoveSource/Content", "Remove"), IsEnabled = !busy, VerticalAlignment = VerticalAlignment.Top };
            ToolTipService.SetToolTip(remove, Text("Preview_PendingRemoveTip", "Remove from the pending list; keep the original files"));
            AutomationProperties.SetName(remove, Text("MediaImport_RemoveSource/Content", "Remove") + " " + source.Name);
            remove.Click += (_, _) => preview.RemovePendingSource(source);
            Grid.SetColumn(remove, 2);
            ResponsiveGrid.SetCompactRow(remove, 1);
            ResponsiveGrid.SetCompactColumn(remove, 1);
            row.Children.Add(remove);
        }
        return row;
    }

    private void PreviewTypeChoices_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingPreviewType || Preview is not { } preview || PreviewTypeChoices.SelectedItem is not MediaPreviewTypeOption option) return;
        preview.SelectType(option);
    }

    private async void PreviewStartFolder_Click(object sender, RoutedEventArgs e)
    {
        if (Preview is { } preview) await preview.AddSourcesAsync(true);
    }

    private async void PreviewStartFiles_Click(object sender, RoutedEventArgs e)
    {
        if (Preview is { } preview) await preview.AddSourcesAsync(false);
    }

    private async void PreviewAnalyzePending_Click(object sender, RoutedEventArgs e)
    {
        if (Preview is { } preview) await preview.AnalyzePendingAsync();
    }

    /// <summary>A short window keeps the type and the pickers in view: the drop zone loses its illustration.</summary>
    private void PreviewStartPanel_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        var resources = Microsoft.UI.Xaml.Application.Current.Resources;
        var shortPanel = e.NewSize.Height < (double)resources["KoukeiImportCompactDropBodyHeight"];
        PreviewDropArtwork.Visibility = shortPanel ? Visibility.Collapsed : Visibility.Visible;
        PreviewDropContent.Padding = (Thickness)resources[shortPanel ? "KoukeiImportCompactDropPadding" : "KoukeiImportDropPadding"];
    }
}
