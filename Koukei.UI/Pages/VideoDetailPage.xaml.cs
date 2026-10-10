using Koukei.Application.Models;
using Koukei.Application.Services;
using Koukei.UI.Controls;
using Koukei.UI.Helpers;
using Koukei.UI.Navigation;
using Koukei.UI.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Navigation;
using Microsoft.Windows.ApplicationModel.Resources;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Koukei.UI.Pages;

public sealed partial class VideoDetailPage : Page
{
    private readonly ResourceLoader _resources = new();
    private CancellationTokenSource? _loadCts;
    private MediaItemDetail? _detail;
    private long _versionRevision;
    private MediaFileSummary? _selectedFile;
    private IReadOnlyList<MediaFileSummary> _selectedVersionFiles = Array.Empty<MediaFileSummary>();
    private DetailTrackChoiceViewModel? _selectedAudioTrack;
    private DetailTrackChoiceViewModel? _selectedSubtitleTrack;
    private bool _changingFavorite;
    private bool _isFavorite;
    private Guid? _preferredFileId;

    public VideoDetailPage()
    {
        InitializeComponent();
        StatePresenter.RetryText = Text("Common_RetryButton.Content", "Retry");
    }

    public VideoDetailNavigationRoute? Route { get; private set; }

    public ObservableCollection<DetailTrackChoiceViewModel> AudioTrackChoices { get; } = [];
    public ObservableCollection<DetailTrackChoiceViewModel> SubtitleTrackChoices { get; } = [];

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        Route = e.Parameter as VideoDetailNavigationRoute ??
            throw new ArgumentException("A video detail route is required.", nameof(e));
        _ = LoadAsync();
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        _loadCts?.Cancel();
        _loadCts?.Dispose();
        _loadCts = null;
        base.OnNavigatedFrom(e);
    }

    private async void ManagePeople_Click(object? sender, EventArgs e)
    {
        if (_detail is { } detail && await Koukei.UI.Dialogs.MediaCreditAssociationDialog.EditAsync(this, detail.Id) && App.Services is not null)
        {
            try
            {
                using var scope = App.Services.CreateScope();
                var refreshed = await scope.ServiceProvider.GetRequiredService<IMediaLibraryBus>().GetDetailAsync(detail.Id);
                if (refreshed is not null && IsLoaded) { _detail = refreshed; _versionRevision = refreshed.Revision; SetPeople(refreshed); }
            }
            catch (Exception ex) { InfoBarFeedback.Show(ActionInfoBar, Text("Association_Failed", "Could not load people"), ex.Message, InfoBarSeverity.Error); }
        }
    }

    private void Person_Requested(object? sender, Guid id)
    { if (Route is { } route) Frame.Navigate(typeof(PersonDetailPage), new PersonDetailNavigationRoute(id, route.LibraryRoute) { Services = Koukei.UI.Helpers.LibraryServices.Get(this) }); }
    private void SetPeople(MediaItemDetail detail) => PeopleSection.SetCredits(detail.People.Select(x => new MediaCreditAssociation(x.PersonId, x.Name, x.ImagePath, x.Role, x.RoleName, x.SortOrder, x.CreditedAs)), CreditPresentationKind.Video);

    private async Task LoadAsync()
    {
        if (Route is null || App.Services is null) return;
        _loadCts?.Cancel();
        _loadCts?.Dispose();
        _loadCts = new CancellationTokenSource();
        var token = _loadCts.Token;
        Koukei.UI.Controls.InfoBarFeedback.Clear(ActionInfoBar);
        StatePresenter.Title = Text("VideoDetail_Loading", "Loading video details");
        StatePresenter.Description = string.Empty;
        StatePresenter.State = PageViewState.InitialLoading;
        try
        {
            using var scope = App.Services.CreateScope();
            var detail = await scope.ServiceProvider.GetRequiredService<IMediaLibraryBus>()
                .GetDetailAsync(Route.ItemId, token);
            token.ThrowIfCancellationRequested();
            if (detail is null) throw new InvalidOperationException(Text("MediaDetail_NotFound", "This media item is no longer available."));
            _detail = detail;
            _versionRevision = detail.Revision;
            var files = detail.Files.Where(file => file.Role == MediaFileRole.Playable &&
                file.Availability is MediaAvailability.Available or MediaAvailability.Unmanaged).ToArray();
            _preferredFileId = detail.PreferredFileId;
            _selectedFile = files.FirstOrDefault(file => file.Id == Route.MediaFileId) ??
                files.FirstOrDefault(file => file.VersionPartId == detail.PlaybackPartId && detail.PlaybackPartId is not null) ??
                files.FirstOrDefault(file => file.Id == detail.PreferredFileId) ?? files.FirstOrDefault();
            Apply(detail);
            StatePresenter.Title = string.Empty;
            StatePresenter.Description = string.Empty;
            StatePresenter.State = PageViewState.Content;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            StatePresenter.Title = Text("MediaDetail_LoadFailed", "The details could not be loaded");
            StatePresenter.Description = ex.Message;
            StatePresenter.State = PageViewState.Error;
        }
    }

    private void Apply(MediaItemDetail detail)
    {
        SetPeople(detail);
        TitleText.Text = detail.Name;
        ToolTipService.SetToolTip(TitleText, detail.Name);
        OriginalTitleText.Text = detail.OriginalTitle ?? string.Empty;
        OriginalTitleText.Visibility = !string.IsNullOrWhiteSpace(detail.OriginalTitle) &&
            !string.Equals(detail.Name, detail.OriginalTitle, StringComparison.CurrentCultureIgnoreCase)
                ? Visibility.Visible : Visibility.Collapsed;
        GenresText.Text = string.Join(" · ", detail.GenreNames);
        GenresText.Visibility = string.IsNullOrWhiteSpace(GenresText.Text) ? Visibility.Collapsed : Visibility.Visible;
        ContextText.Text = detail.RelatedVideoOwner is { } owner
            ? $"{owner.Name} · {RelatedKindText(owner.Kind)}"
            : detail.DetailKind == MediaDetailKind.TvEpisode && !string.IsNullOrWhiteSpace(detail.SeriesName)
                ? $"{detail.SeriesName} · S{detail.ParentIndexNumber}:E{detail.IndexNumber}"
                : string.Empty;
        ContextText.Visibility = string.IsNullOrWhiteSpace(ContextText.Text) ? Visibility.Collapsed : Visibility.Visible;
        TaglineText.Text = detail.Tagline ?? string.Empty;
        TaglineText.Visibility = string.IsNullOrWhiteSpace(TaglineText.Text) ? Visibility.Collapsed : Visibility.Visible;
        OverviewText.Text = string.IsNullOrWhiteSpace(detail.Overview)
            ? Text("MediaDetail_NoOverview", "No overview is available yet.") : detail.Overview;
        _isFavorite = detail.IsFavorite;
        UpdateFavoriteState();
        ArtworkPlaceholder.Visibility = Visibility.Visible;
        StillImage.Source = detail.Artwork
            .Where(art => art.Kind is MediaArtworkKind.Backdrop or MediaArtworkKind.Thumbnail)
            .OrderBy(art => art.Kind == MediaArtworkKind.Thumbnail ? 0 : 1)
            .Select(art => CreateImageSource(art.Path, 840)).FirstOrDefault(source => source is not null);
        BackdropBrush.ImageSource = detail.Artwork
            .Where(art => art.Kind is MediaArtworkKind.Banner or MediaArtworkKind.Backdrop)
            .OrderBy(art => art.Kind == MediaArtworkKind.Banner ? 0 : 1)
            .ThenBy(art => art.Index)
            .Select(art => CreateImageSource(art.Path)).FirstOrDefault(source => source is not null);
        AutomationProperties.SetName(StillImage,
            string.Format(CultureInfo.CurrentCulture, Text("VideoDetail_ArtworkName", "Artwork for {0}"), detail.Name));
        VersionSelector.SetVersions(detail.Files, _selectedFile?.Id, _preferredFileId);
        _selectedVersionFiles = VersionSelector.SelectedFiles;
        _selectedFile = _selectedVersionFiles.FirstOrDefault(file => file.Id == _selectedFile?.Id) ??
            _selectedVersionFiles.FirstOrDefault();
        if (detail.DetailKind == MediaDetailKind.TvEpisode)
        {
            VersionSelector.Visibility = Visibility.Collapsed;
        }
        ApplySelectedFile();
    }

    private void ApplySelectedFile()
    {
        PlayButton.IsEnabled = _selectedFile is not null;
        UnavailableInfo.IsOpen = _selectedFile is null;
        FileCard.Visibility = _selectedFile is null ? Visibility.Collapsed : Visibility.Visible;
        TrackCard.Visibility = _selectedFile is null ? Visibility.Collapsed : Visibility.Visible;
        UpdatePlaybackProgress();
        var selectedDuration = GetSelectedDuration();
        MetadataText.Text = string.Join(" · ", new[]
        {
            _detail?.ProductionYear?.ToString(CultureInfo.CurrentCulture),
            selectedDuration is { } headerDuration && headerDuration > TimeSpan.Zero ? MediaInfoFormatter.FormatDuration(headerDuration) : null,
            _detail?.OfficialRating
        }.Where(value => !string.IsNullOrWhiteSpace(value)));
        MetadataText.Visibility = string.IsNullOrWhiteSpace(MetadataText.Text) ? Visibility.Collapsed : Visibility.Visible;
        AudioTrackChoices.Clear();
        SubtitleTrackChoices.Clear();
        _selectedAudioTrack = null;
        _selectedSubtitleTrack = null;
        if (_selectedFile is null)
        {
            VersionHeading.Text = Text("MediaVersionSelector_Title", "Version");
            VersionFactsText.Text = string.Empty;
            TrackSelector.VideoSummary = string.Empty;
            TrackSelector.ShowAudio = false;
            TrackSelector.ShowSubtitles = false;
            TrackSelector.SelectedAudioItem = null;
            TrackSelector.SelectedSubtitleItem = null;
            return;
        }
        VersionHeading.Text = string.Join(" · ", new[] { _selectedFile.EditionName, _selectedFile.VersionLabel }
            .Where(value => !string.IsNullOrWhiteSpace(value)));
        if (string.IsNullOrWhiteSpace(VersionHeading.Text)) VersionHeading.Text = Text("MediaVersionSelector_Title", "Version");
        var video = _selectedFile.Streams.FirstOrDefault(stream => stream.Kind == MediaLibraryStreamKind.Video);
        VersionFactsText.Text = _selectedVersionFiles.Count > 1
            ? string.Format(CultureInfo.CurrentCulture, Text("MediaVersionSelector_VideoCount", "{0} videos"), _selectedVersionFiles.Count)
            : string.Empty;
        VersionFactsText.Visibility = string.IsNullOrEmpty(VersionFactsText.Text) ? Visibility.Collapsed : Visibility.Visible;
        var unknown = Text("VideoDetail_Unknown", "Unknown");
        ResolutionText.Text = video?.Width is > 0 && video.Height is > 0
            ? $"{video.Width} × {video.Height}" : video?.Height is > 0 ? $"{video.Height}p" : unknown;
        FormatText.Text = string.Join(" · ", new[] { _selectedFile.Container, video?.Codec }
            .Where(value => !string.IsNullOrWhiteSpace(value)));
        if (string.IsNullOrEmpty(FormatText.Text)) FormatText.Text = unknown;
        var duration = GetSelectedDuration();
        DurationText.Text = duration is { } length && length > TimeSpan.Zero ? MediaInfoFormatter.FormatDuration(length) : unknown;
        FileSizeText.Text = _selectedFile.FileSize is > 0 ? FormatFileSize(_selectedFile.FileSize.Value) : unknown;
        FileNameText.Text = _selectedFile.FileName;
        FilePathText.Text = _selectedFile.Path;
        TrackSelector.VideoSummary = video is null
            ? string.Empty
            : string.Join(" · ", new[]
            {
                video.Height is > 0 ? $"{video.Height}p" : null,
                video.Codec,
                MediaInfoFormatter.FormatFrameRate(video.FrameRate)
            }.Where(value => !string.IsNullOrWhiteSpace(value) && value != "--"));
        var audio = _selectedFile.Streams.Where(stream => stream.Kind == MediaLibraryStreamKind.Audio)
            .OrderBy(stream => stream.StreamIndex).ToArray();
        if (audio.Length > 0)
        {
            AudioTrackChoices.Add(DetailTrackChoiceViewModel.DefaultAudio(Text));
            foreach (var stream in audio) AudioTrackChoices.Add(DetailTrackChoiceViewModel.Audio(stream, Text));
        }
        TrackSelector.ShowAudio = audio.Length > 0;
        TrackSelector.SelectedAudioItem = AudioTrackChoices.FirstOrDefault();
        _selectedAudioTrack = TrackSelector.SelectedAudioItem as DetailTrackChoiceViewModel;

        SubtitleTrackChoices.Add(DetailTrackChoiceViewModel.SubtitlesOff(Text));
        var subtitles = _selectedFile.Streams.Where(stream => stream.Kind == MediaLibraryStreamKind.Subtitle)
            .OrderBy(stream => stream.StreamIndex).ToArray();
        if (subtitles.Length > 0)
        {
            SubtitleTrackChoices.Add(DetailTrackChoiceViewModel.DefaultSubtitles(Text));
            foreach (var stream in subtitles) SubtitleTrackChoices.Add(DetailTrackChoiceViewModel.Subtitle(stream, Text));
        }
        if (_detail is not null)
        {
            foreach (var external in _detail.Files.Where(file => file.OwnerFileId == _selectedFile.Id &&
                file.Role == MediaFileRole.Subtitle &&
                file.Availability is MediaAvailability.Available or MediaAvailability.Unmanaged)
                .OrderBy(file => file.FileName))
                SubtitleTrackChoices.Add(DetailTrackChoiceViewModel.ExternalSubtitle(external, Text));
        }
        TrackSelector.ShowSubtitles = SubtitleTrackChoices.Count > 1;
        TrackSelector.SelectedSubtitleItem = SubtitleTrackChoices.ElementAtOrDefault(
            subtitles.Any(stream => stream.IsDefault) ? 1 : 0);
        _selectedSubtitleTrack = TrackSelector.SelectedSubtitleItem as DetailTrackChoiceViewModel;
        TrackEmptyText.Visibility = !TrackSelector.ShowAudio && !TrackSelector.ShowSubtitles
            ? Visibility.Visible : Visibility.Collapsed;
    }

    private TimeSpan? GetSelectedDuration() =>
        _selectedFile?.Streams.FirstOrDefault(stream => stream.Kind == MediaLibraryStreamKind.Video &&
            stream.Duration is { } duration && duration > TimeSpan.Zero)?.Duration ?? _detail?.Duration;

    private void UpdatePlaybackProgress()
    {
        // Match the position passed to PlaybackCoordinator, including its item fallback.
        var position = _selectedFile is null ? null : _selectedFile.PlaybackPosition ?? _detail?.PlaybackPosition;
        var duration = GetSelectedDuration();
        var hasProgress = _selectedFile is not null && position is { } elapsed && elapsed > TimeSpan.Zero;
        var canResume = hasProgress && (duration is null || duration <= TimeSpan.Zero || position < duration);
        PlayLabel.Text = canResume ? Text("VideoDetail_Resume", "Resume") : Text("VideoDetail_PlayLabel.Text", "Play");
        AutomationProperties.SetName(PlayButton, PlayLabel.Text);
        ToolTipService.SetToolTip(PlayButton, PlayLabel.Text);
        ProgressPanel.Visibility = hasProgress ? Visibility.Visible : Visibility.Collapsed;
        WatchProgress.Visibility = hasProgress && duration is { } total && total > TimeSpan.Zero
            ? Visibility.Visible : Visibility.Collapsed;
        if (!hasProgress) return;
        var time = MediaInfoFormatter.FormatDuration(position);
        ProgressText.Text = duration is { } knownDuration && knownDuration > TimeSpan.Zero
            ? string.Format(CultureInfo.CurrentCulture, Text("VideoDetail_ProgressWithDuration", "Watched {0} / {1}"), time, MediaInfoFormatter.FormatDuration(knownDuration))
            : string.Format(CultureInfo.CurrentCulture, Text("VideoDetail_Progress", "Watched {0}"), time);
        WatchProgress.Value = duration is { } length && length > TimeSpan.Zero
            ? Math.Clamp(position!.Value.TotalSeconds / length.TotalSeconds * 100, 0, 100) : 0;
        AutomationProperties.SetName(WatchProgress, ProgressText.Text);
    }

    private void StillImage_ImageOpened(object sender, RoutedEventArgs e) =>
        ArtworkPlaceholder.Visibility = Visibility.Collapsed;

    private void StillImage_ImageFailed(object sender, ExceptionRoutedEventArgs e) =>
        ArtworkPlaceholder.Visibility = Visibility.Visible;

    private void ReloadButton_Click(object sender, RoutedEventArgs e) => _ = LoadAsync();

    private async void PlayButton_Click(object sender, RoutedEventArgs e)
    {
        if (_detail is null || _selectedFile is null || App.Services is null) return;
        using var feedbackOperation = Koukei.UI.Controls.InfoBarFeedback.Begin(ActionInfoBar);
        try
        {
            var files = (_selectedVersionFiles.Count > 0 ? _selectedVersionFiles : [_selectedFile])
                .Where(file => !string.IsNullOrWhiteSpace(file.Path))
                .OrderBy(file => file.PartIndex ?? int.MaxValue)
                .ThenBy(file => file.FileName, StringComparer.CurrentCultureIgnoreCase)
                .ToArray();
            var queue = files.Select(file => CreateQueueEntry(file, file.Id == _selectedFile.Id)).ToList();
            if (queue.Count == 0) return;
            var startIndex = Array.FindIndex(files, file => file.Id == _selectedFile.Id);
            var coordinator = App.Services.GetRequiredService<PlaybackCoordinator>();
            if (queue.Count == 1)
            {
                await coordinator.PlayItemAsync(queue[0]);
            }
            else
            {
                await coordinator.PlayPlaylistAsync(queue, Math.Max(0, startIndex));
            }
        }
        catch (Exception ex) { ShowError(ex.Message); }
    }

    private PlaybackQueueEntry CreateQueueEntry(MediaFileSummary file, bool applyTrackSelection) => new(
        _detail!.Id,
        _detail.Name,
        file.Path,
        MediaLibraryItemKind.Video,
        PlaybackPosition: file.PlaybackPosition ?? (applyTrackSelection ? _detail.PlaybackPosition : null),
        PreferredAttachmentPath: applyTrackSelection ? _selectedSubtitleTrack?.ExternalPath : null,
        PreferredAudioFfIndex: applyTrackSelection && _selectedAudioTrack?.Kind == DetailTrackChoiceKind.Audio
            ? _selectedAudioTrack.StreamIndex : null,
        PreferredSubtitleFfIndex: applyTrackSelection && _selectedSubtitleTrack?.Kind == DetailTrackChoiceKind.Subtitle
            ? _selectedSubtitleTrack.StreamIndex : null,
        DisableSubtitles: applyTrackSelection && _selectedSubtitleTrack?.Kind == DetailTrackChoiceKind.SubtitlesOff,
        MediaFileId: file.Id, VersionPartId: file.VersionPartId);

    private void VersionSelector_SelectionChanged(object sender, MediaVersionEventArgs e)
    {
        _selectedFile = e.File;
        _selectedVersionFiles = e.Files;
        ApplySelectedFile();
    }

    private void VersionSelector_DetailsRequested(object sender, MediaVersionEventArgs e) =>
        VersionSelector_SelectionChanged(sender, e);

    private void TrackSelector_AudioSelectionChanged(object sender, SelectionChangedEventArgs e) =>
        _selectedAudioTrack = TrackSelector.SelectedAudioItem as DetailTrackChoiceViewModel;

    private void TrackSelector_SubtitleSelectionChanged(object sender, SelectionChangedEventArgs e) =>
        _selectedSubtitleTrack = TrackSelector.SelectedSubtitleItem as DetailTrackChoiceViewModel;

    private async void VersionSelector_SetPreferredRequested(object sender, MediaVersionEventArgs e)
    {
        if (_detail is null || App.Services is null) return;
        using var feedbackOperation = Koukei.UI.Controls.InfoBarFeedback.Begin(ActionInfoBar);
        try
        {
            using var scope = App.Services.CreateScope();
            if (e.File.VersionId is not { } versionId) return;
            _versionRevision = await scope.ServiceProvider.GetRequiredService<IMediaFileBus>()
                .SetDefaultVersionAsync(_detail.Id, versionId, _versionRevision);
            _preferredFileId = e.File.Id;
            VersionSelector.ConfirmPreferred(e.File.Id);
            Koukei.UI.Controls.InfoBarFeedback.Show(ActionInfoBar, Text("MediaVersionSelector_DefaultUpdated", "Default version updated"), e.File.FileName, InfoBarSeverity.Success);
        }
        catch (MediaVersionConflictException)
        {
            ShowError(Text("MediaVersionSelector_Conflict", "This item changed. Refresh the page before changing its default version."));
        }
        catch (Exception ex) { ShowError(ex.Message); }
    }

    private async void FavoriteButton_Click(object sender, RoutedEventArgs e)
    {
        if (_detail is null || App.Services is null || _changingFavorite) return;
        _changingFavorite = true;
        var next = !_isFavorite;
        using var feedbackOperation = Koukei.UI.Controls.InfoBarFeedback.Begin(ActionInfoBar);
        try
        {
            using var scope = App.Services.CreateScope();
            await scope.ServiceProvider.GetRequiredService<IMediaLibraryBus>().SetFavoriteAsync(_detail.Id, next);
            _isFavorite = next;
            UpdateFavoriteState();
            App.Services.GetService<MediaContentChangeNotifier>()?.Publish();
        }
        catch (Exception ex) { ShowError(ex.Message); }
        finally { _changingFavorite = false; }
    }

    private void UpdateFavoriteState()
    {
        FavoriteIcon.Glyph = _isFavorite ? "\uE735" : "\uEB51";
        var action = _isFavorite
            ? Text("Cinematic_RemoveFavorite", "Remove from favorites")
            : Text("Cinematic_AddFavorite", "Add to favorites");
        var state = _isFavorite
            ? Text("Cinematic_FavoriteStateOn", "Favorite")
            : Text("Cinematic_FavoriteStateOff", "Not a favorite");
        AutomationProperties.SetName(FavoriteButton, action);
        AutomationProperties.SetItemStatus(FavoriteButton, state);
        ToolTipService.SetToolTip(FavoriteButton, action);
    }

    private void StatePresenter_RetryRequested(object? sender, EventArgs e) => _ = LoadAsync();

    private void ShowError(string message, [System.Runtime.CompilerServices.CallerMemberName] string operation = "")
    {
        Koukei.UI.Controls.InfoBarFeedback.Show(ActionInfoBar, Text("MediaDetail_ActionFailed", "The action could not be completed"), message, InfoBarSeverity.Error, operation: operation);
    }

    private void StillFrame_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        var height = Math.Round(e.NewSize.Width * 9 / 16);
        if (height > 0 && Math.Abs(StillFrame.Height - height) > 0.5)
            StillFrame.Height = height;
    }

    private static BitmapImage? CreateImageSource(string? path, int decodeWidth = 1280)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return null;
        try
        {
            return new BitmapImage(new Uri(Path.GetFullPath(path)))
            {
                DecodePixelWidth = decodeWidth
            };
        }
        catch { return null; }
    }

    private string RelatedKindText(MediaRelatedVideoKind kind) => Text($"RelatedVideoKind_{kind}", kind.ToString());

    private static string FormatFileSize(long bytes)
    {
        var units = new[] { "B", "KB", "MB", "GB", "TB" };
        var value = Math.Max(0, bytes);
        var index = 0;
        var display = (double)value;
        while (display >= 1024 && index < units.Length - 1)
        {
            display /= 1024;
            index++;
        }
        return $"{display:0.#} {units[index]}";
    }

    private string Text(string key, string fallback)
    {
        // MRT exposes x:Uid property resources with a slash even though their
        // .resw names use a dot. A missing candidate throws COMException rather
        // than returning an empty string, so resource lookup must never run
        // unguarded during page construction.
        foreach (var candidate in new[] { key, key.Replace('.', '/') }.Distinct(StringComparer.Ordinal))
        {
            try
            {
                var value = _resources.GetString(candidate);
                if (!string.IsNullOrWhiteSpace(value)) return value;
            }
            catch
            {
                // Try the alternate MRT path, then use the supplied fallback.
            }
        }

        return fallback;
    }
}
