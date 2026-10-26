using Koukei.Application.Models;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.ApplicationModel.Resources;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Linq;

namespace Koukei.UI.Controls;

public sealed partial class MediaVersionSelector : UserControl
{
    private readonly ResourceLoader _resources = new();
    private Guid? _preferredFileId;

    public MediaVersionSelector()
    {
        InitializeComponent();
        FlyoutTitle.Text = Text("MediaVersionSelector_Title", "Choose version");
    }

    public ObservableCollection<MediaVersionOptionViewModel> Versions { get; } = [];

    public Guid? SelectedFileId { get; private set; }
    public Guid? SelectedVersionId { get; private set; }

    public IReadOnlyList<MediaFileSummary> SelectedFiles { get; private set; } = Array.Empty<MediaFileSummary>();

    public event EventHandler<MediaVersionEventArgs>? SelectionChanged;
    public event EventHandler<MediaVersionEventArgs>? SetPreferredRequested;
    public event EventHandler<MediaVersionEventArgs>? DetailsRequested;

    public void SetVersions(
        IReadOnlyList<MediaFileSummary> files,
        Guid? selectedFileId,
        Guid? preferredFileId, Guid? selectedVersionId = null)
    {
        ArgumentNullException.ThrowIfNull(files);
        var playable = files.Where(file => file.Role == MediaFileRole.Playable).ToArray();
        SelectedFileId = selectedFileId ?? preferredFileId ?? playable.FirstOrDefault()?.Id;
        SelectedVersionId = selectedVersionId ?? (playable.Any(f => f.VersionId == SelectedVersionId && f.Id == SelectedFileId) ? SelectedVersionId : playable.FirstOrDefault(f => f.Id == SelectedFileId)?.VersionId);
        _preferredFileId = preferredFileId;
        Versions.Clear();
        var groups = MediaVersionGroups.FromFiles(playable);
        for (var index = 0; index < groups.Count; index++)
        {
            Versions.Add(new MediaVersionOptionViewModel(
                groups[index],
                index + 1,
                SelectedFileId,
                preferredFileId,
                Text));
        }
        VersionList.ItemsSource = Versions;
        var selected = Versions.FirstOrDefault(option => option.Contains(SelectedFileId) && option.File.VersionId == SelectedVersionId);
        SelectedFileId = selected?.File.Id;
        SelectedFiles = selected?.Files ?? Array.Empty<MediaFileSummary>();
        Visibility = Versions.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        RefreshButton();
    }

    public void ConfirmPreferred(Guid mediaFileId)
    {
        _preferredFileId = mediaFileId;
        RebuildState();
    }

    private void SelectorButton_Click(object sender, RoutedEventArgs e)
    {
        if (XamlRoot?.Content is FrameworkElement rootContent)
        {
            FlyoutContent.Width = Math.Clamp(rootContent.ActualWidth - 32, 280, 430);
        }
        VersionList.SelectedItem = Versions.FirstOrDefault(option => option.Contains(SelectedFileId) && option.File.VersionId == SelectedVersionId);
    }

    private void VersionList_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is not MediaVersionOptionViewModel option) return;
        SelectedVersionId = option.File.VersionId;
        SelectedFileId = option.File.Id;
        SelectedFiles = option.Files;
        RebuildState();
        SelectionChanged?.Invoke(this, new MediaVersionEventArgs(option.File, option.Files));
        VersionFlyout.Hide();
    }

    private void SetPreferredButton_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not MediaVersionOptionViewModel option) return;
        SetPreferredRequested?.Invoke(this, new MediaVersionEventArgs(option.File, option.Files));
    }

    private void DetailsButton_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not MediaVersionOptionViewModel option) return;
        DetailsRequested?.Invoke(this, new MediaVersionEventArgs(option.File, option.Files));
        VersionFlyout.Hide();
    }

    private void VersionFlyout_Closed(object sender, object e) => SelectorButton.Focus(FocusState.Programmatic);

    private void RebuildState()
    {
        foreach (var option in Versions)
        {
            option.UpdateState(option.Contains(SelectedFileId) && option.File.VersionId == SelectedVersionId, option.Contains(_preferredFileId));
        }
        RefreshButton();
    }

    private void RefreshButton()
    {
        var current = Versions.FirstOrDefault(option => option.Contains(SelectedFileId) && option.File.VersionId == SelectedVersionId);
        CurrentVersionText.Text = current?.Name ?? Text("MediaVersionSelector_Title", "Choose version");
        var accessible = string.Format(
            CultureInfo.CurrentCulture,
            Text("MediaVersionSelector_CurrentAutomation", "Current version: {0}. Choose another version"),
            CurrentVersionText.Text);
        AutomationProperties.SetName(SelectorButton, accessible);
        ToolTipService.SetToolTip(SelectorButton, accessible);
    }

    private string Text(string key, string fallback)
    {
        var value = _resources.GetString(key);
        return string.IsNullOrWhiteSpace(value) ? fallback : value;
    }
}

public sealed class MediaVersionEventArgs(
    MediaFileSummary file,
    IReadOnlyList<MediaFileSummary> files) : EventArgs
{
    public MediaFileSummary File { get; } = file;

    public IReadOnlyList<MediaFileSummary> Files { get; } = files;
}

public sealed class MediaVersionOptionViewModel : INotifyPropertyChanged
{
    public MediaVersionOptionViewModel(
        IReadOnlyList<MediaFileSummary> files,
        int ordinal,
        Guid? selectedFileId,
        Guid? preferredFileId,
        Func<string, string, string> text)
    {
        Files = files;
        File = files.FirstOrDefault(file => file.Id == selectedFileId) ??
            files.FirstOrDefault(file => file.Id == preferredFileId) ??
            files[0];
        Name = BuildName(File, ordinal, text);
        var count = files.Count > 1
            ? string.Format(CultureInfo.CurrentCulture, text("MediaVersionSelector_VideoCount", "{0} videos"), files.Count)
            : null;
        TechnicalSummary = string.Join(" · ", new[] { File.MediaClass == MediaLibraryItemKind.Audio ? text("Workspace_audio", "Audio") : text("Workspace_video", "Video"), File.Availability is MediaAvailability.Available or MediaAvailability.Unmanaged ? null : text("Workspace_unavailable", "Unavailable"), count, BuildTechnicalSummary(File) }
            .Where(value => !string.IsNullOrWhiteSpace(value)));
        ProgressSummary = File.PlaybackPosition is { } progress
            ? string.Format(CultureInfo.CurrentCulture, text("MediaVersionSelector_Progress", "Progress {0}"), progress.ToString("hh\\:mm\\:ss", CultureInfo.CurrentCulture))
            : string.Empty;
        AutomationName = string.Join(", ", new[] { Name, TechnicalSummary, ProgressSummary }.Where(value => !string.IsNullOrWhiteSpace(value)));
        PreferredLabel = text("MediaVersionSelector_Default", "Default");
        SetPreferredAutomationName = string.Format(CultureInfo.CurrentCulture, text("MediaVersionSelector_SetDefault", "Set {0} as default version"), Name);
        DetailsAutomationName = string.Format(CultureInfo.CurrentCulture, text("MediaVersionSelector_OpenDetails", "Open details for {0}"), Name);
        UpdateState(Contains(selectedFileId), Contains(preferredFileId));
    }

    public MediaFileSummary File { get; }
    public IReadOnlyList<MediaFileSummary> Files { get; }
    public string Name { get; }
    public string TechnicalSummary { get; }
    public string ProgressSummary { get; }
    public string AutomationName { get; }
    public string PreferredLabel { get; }
    public string SetPreferredAutomationName { get; }
    public string DetailsAutomationName { get; }
    public Visibility SelectionVisibility { get; private set; }
    public Visibility PreferredVisibility { get; private set; }
    public Visibility SetPreferredVisibility { get; private set; }
    public Visibility ProgressVisibility => string.IsNullOrWhiteSpace(ProgressSummary) ? Visibility.Collapsed : Visibility.Visible;

    public bool Contains(Guid? mediaFileId) => mediaFileId is not null &&
        Files.Any(file => file.Id == mediaFileId);

    public void UpdateState(bool isSelected, bool isPreferred)
    {
        SelectionVisibility = isSelected ? Visibility.Visible : Visibility.Collapsed;
        PreferredVisibility = isPreferred ? Visibility.Visible : Visibility.Collapsed;
        SetPreferredVisibility = isPreferred ? Visibility.Collapsed : Visibility.Visible;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SelectionVisibility)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(PreferredVisibility)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SetPreferredVisibility)));
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private static string BuildName(MediaFileSummary file, int ordinal, Func<string, string, string> text)
    {
        var editorial = string.Join(" · ", new[] { file.EditionName, file.VersionLabel }
            .Where(value => !string.IsNullOrWhiteSpace(value)));
        if (!string.IsNullOrWhiteSpace(editorial)) return editorial;
        var technical = BuildTechnicalSummary(file);
        return string.IsNullOrWhiteSpace(technical)
            ? string.Format(CultureInfo.CurrentCulture, text("MediaVersionSelector_VersionNumber", "Version {0}"), ordinal)
            : technical;
    }

    private static string BuildTechnicalSummary(MediaFileSummary file)
    {
        var video = file.Streams.FirstOrDefault(stream => stream.Kind == MediaLibraryStreamKind.Video);
        var resolution = video?.Height is > 0 ? $"{video.Height}p" : null;
        return string.Join(" · ", new[] { resolution, video?.Codec, file.Container }
            .Where(value => !string.IsNullOrWhiteSpace(value)));
    }
}
