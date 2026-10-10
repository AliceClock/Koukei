using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Koukei.Application.Models;
using Koukei.Application.Services;
using Koukei.Application.Workspaces;
using Koukei.UI.Helpers;
using Koukei.UI.Navigation;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.ApplicationModel.Resources;

namespace Koukei.UI.Controls;

/// <summary>
/// Category tabs and page commands of the 视频 / 音频 pages. The last tab is the family's
/// playlists; the others keep the automation ids the navigation items used to have
/// (NavVideoMovie, NavAudioMusic, ...).
/// </summary>
public sealed partial class LibraryFamilyBar : UserControl
{
    private static readonly ResourceLoader _resourceLoader = new();
    private readonly Dictionary<SelectorBarItem, MediaLibraryCategory?> _tabs = [];
    private CancellationTokenSource? _countsCancellation;
    private bool _isSelecting;

    public LibraryFamilyBar(MediaLibraryItemKind family)
    {
        InitializeComponent();
        Family = family;
        AddLabel.Text = Text(family == MediaLibraryItemKind.Audio ? "LibraryBar_AddAudio" : "LibraryBar_AddVideo");
        AutomationProperties.SetName(AddButton, AddLabel.Text);
        ToolTipService.SetToolTip(AddButton, AddLabel.Text);

        foreach (var category in MediaLibraryCategoryCatalog.GetCategories(family))
        {
            AddTab(category, CategoryTitle(category), CategoryAutomationId(category));
        }

        AddTab(null, Text("LibraryBar_PlaylistsTab"),
            family == MediaLibraryItemKind.Audio ? "NavAudioPlaylists" : "NavVideoPlaylists",
            new FontIcon { Glyph = "" });
        Unloaded += (_, _) => _countsCancellation?.Cancel();
    }

    public MediaLibraryItemKind Family { get; }

    /// <summary>A category tab was chosen; <c>null</c> means the playlists tab.</summary>
    public event EventHandler<MediaLibraryCategory?>? TabRequested;

    public event EventHandler? AddRequested;

    public event EventHandler? ManageRequested;

    public event EventHandler? AttentionRequested;

    /// <summary>Shows <paramref name="category"/> as the current tab (<c>null</c> = playlists).</summary>
    public void Select(MediaLibraryCategory? category)
    {
        _isSelecting = true;
        try
        {
            CategoryTabs.SelectedItem = _tabs.First(pair => pair.Value == category).Key;
        }
        finally
        {
            _isSelecting = false;
        }

        _ = RefreshCountsAsync();
    }

    public static string CategoryAutomationId(MediaLibraryCategory category) => category switch
    {
        MediaLibraryCategory.Movie => "NavVideoMovie",
        MediaLibraryCategory.TvEpisode => "NavVideoTvShow",
        MediaLibraryCategory.MusicVideo => "NavVideoMusicVideo",
        MediaLibraryCategory.VideoRecording => "NavVideoRecording",
        MediaLibraryCategory.OtherVideo => "NavVideoOther",
        MediaLibraryCategory.Music => "NavAudioMusic",
        MediaLibraryCategory.AudioBook => "NavAudioBook",
        MediaLibraryCategory.RadioEpisode => "NavAudioRadioEpisode",
        MediaLibraryCategory.AudioRecording => "NavAudioRecording",
        _ => "NavAudioOther"
    };

    private void AddTab(MediaLibraryCategory? category, string title, string automationId, IconElement? icon = null)
    {
        var item = new SelectorBarItem { Text = title, Icon = icon };
        AutomationProperties.SetAutomationId(item, automationId);
        AutomationProperties.SetName(item, title);
        _tabs[item] = category;
        CategoryTabs.Items.Add(item);
    }

    private async Task RefreshCountsAsync()
    {
        if (App.Services is null || App.DataInitializationException is not null)
        {
            return;
        }

        _countsCancellation?.Cancel();
        var cancellation = new CancellationTokenSource();
        _countsCancellation = cancellation;
        try
        {
            using var scope = App.Services.CreateScope();
            var summaries = await scope.ServiceProvider.GetRequiredService<IMediaLibraryBus>()
                .GetCategorySummariesAsync(Family, cancellation.Token);
            var playlists = await scope.ServiceProvider.GetRequiredService<IPlaylistBus>()
                .ListAsync(cancellation.Token);
            var attention = await scope.ServiceProvider.GetRequiredService<IMediaAttentionBus>()
                .GetSummaryAsync(cancellationToken: cancellation.Token);
            if (cancellation.IsCancellationRequested)
            {
                return;
            }

            var counts = summaries.ToDictionary(summary => summary.Category, summary => summary.ItemCount);
            var playlistCount = playlists.Count(playlist => playlist.BelongsTo(Family));
            foreach (var (item, category) in _tabs)
            {
                var title = category is { } concrete ? CategoryTitle(concrete) : Text("LibraryBar_PlaylistsTab");
                var count = category is { } key ? counts.GetValueOrDefault(key) : playlistCount;
                item.Text = string.Format(CultureInfo.CurrentCulture, "{0}  {1}", title, count);
                AutomationProperties.SetName(item, string.Format(CultureInfo.CurrentCulture, Text("LibraryBar_TabNameFormat"), title, count));
            }

            AttentionCountText.Text = attention.TotalCount.ToString(CultureInfo.CurrentCulture);
            var attentionName = string.Format(CultureInfo.CurrentCulture, Text("LibraryBar_AttentionName"), attention.TotalCount);
            AutomationProperties.SetName(AttentionButton, attentionName);
            ToolTipService.SetToolTip(AttentionButton, attentionName);
            AttentionButton.Visibility = attention.TotalCount > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception)
        {
            // Counts are decoration; the tabs work without them.
            App.WriteStartupDiagnostic("Library bar counts failed", exception);
        }
    }

    private void CategoryTabs_SelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        if (!_isSelecting && sender.SelectedItem is { } item && _tabs.TryGetValue(item, out var category))
        {
            TabRequested?.Invoke(this, category);
        }
    }

    private void BarRoot_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        // Wide windows keep tabs and commands on one row. Narrower ones move the commands
        // above the tabs so no tab is cut off.
        var breakpoint = ResponsiveLayout.Resolve(e.NewSize.Width);
        var singleRow = breakpoint is UiBreakpoint.Expanded or UiBreakpoint.Wide;
        Grid.SetRow(TabsScroller, singleRow ? 0 : 1);
        Grid.SetColumnSpan(TabsScroller, singleRow ? 1 : 2);
        Grid.SetColumn(CommandsPanel, singleRow ? 1 : 0);
        Grid.SetColumnSpan(CommandsPanel, singleRow ? 1 : 2);
        CommandsPanel.HorizontalAlignment = singleRow ? HorizontalAlignment.Left : HorizontalAlignment.Right;
        var compact = breakpoint == UiBreakpoint.Compact;
        ManageLabel.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        AttentionLabelText.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
    }

    private void AddButton_Click(object sender, RoutedEventArgs e) => AddRequested?.Invoke(this, EventArgs.Empty);

    private void ManageButton_Click(object sender, RoutedEventArgs e) => ManageRequested?.Invoke(this, EventArgs.Empty);

    private void AttentionButton_Click(object sender, RoutedEventArgs e) => AttentionRequested?.Invoke(this, EventArgs.Empty);

    internal static string CategoryTitle(MediaLibraryCategory category) => category switch
    {
        MediaLibraryCategory.Music => Text("LibraryPage_CategoryMusic"),
        MediaLibraryCategory.AudioBook => Text("LibraryPage_CategoryAudioBook"),
        MediaLibraryCategory.RadioEpisode => Text("LibraryPage_CategoryRadioEpisode"),
        MediaLibraryCategory.AudioRecording => Text("LibraryPage_CategoryAudioRecording"),
        MediaLibraryCategory.OtherAudio => Text("LibraryPage_CategoryOtherAudio"),
        MediaLibraryCategory.Movie => Text("LibraryPage_CategoryMovie"),
        MediaLibraryCategory.TvEpisode => Text("LibraryBar_CategoryTvShow"),
        MediaLibraryCategory.MusicVideo => Text("LibraryPage_CategoryMusicVideo"),
        MediaLibraryCategory.VideoRecording => Text("LibraryPage_CategoryVideoRecording"),
        _ => Text("LibraryPage_CategoryOtherVideo")
    };

    private static string Text(string key)
    {
        var value = _resourceLoader.GetString(key);
        return string.IsNullOrEmpty(value) ? key : value;
    }
}
