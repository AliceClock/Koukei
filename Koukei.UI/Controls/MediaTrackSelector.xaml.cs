using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace Koukei.UI.Controls;

public sealed partial class MediaTrackSelector : UserControl
{
    public static readonly DependencyProperty VideoSummaryProperty = DependencyProperty.Register(
        nameof(VideoSummary), typeof(string), typeof(MediaTrackSelector),
        new PropertyMetadata(string.Empty, OnVisualPropertyChanged));

    public static readonly DependencyProperty AudioItemsSourceProperty = DependencyProperty.Register(
        nameof(AudioItemsSource), typeof(object), typeof(MediaTrackSelector),
        new PropertyMetadata(null, OnAudioItemsSourceChanged));

    public static readonly DependencyProperty SubtitleItemsSourceProperty = DependencyProperty.Register(
        nameof(SubtitleItemsSource), typeof(object), typeof(MediaTrackSelector),
        new PropertyMetadata(null, OnSubtitleItemsSourceChanged));

    public static readonly DependencyProperty SelectedAudioItemProperty = DependencyProperty.Register(
        nameof(SelectedAudioItem), typeof(object), typeof(MediaTrackSelector),
        new PropertyMetadata(null, OnSelectedAudioItemChanged));

    public static readonly DependencyProperty SelectedSubtitleItemProperty = DependencyProperty.Register(
        nameof(SelectedSubtitleItem), typeof(object), typeof(MediaTrackSelector),
        new PropertyMetadata(null, OnSelectedSubtitleItemChanged));

    public static readonly DependencyProperty ShowAudioProperty = DependencyProperty.Register(
        nameof(ShowAudio), typeof(bool), typeof(MediaTrackSelector),
        new PropertyMetadata(false, OnVisualPropertyChanged));

    public static readonly DependencyProperty ShowSubtitlesProperty = DependencyProperty.Register(
        nameof(ShowSubtitles), typeof(bool), typeof(MediaTrackSelector),
        new PropertyMetadata(false, OnVisualPropertyChanged));

    public static readonly DependencyProperty AudioAutomationIdProperty = DependencyProperty.Register(
        nameof(AudioAutomationId), typeof(string), typeof(MediaTrackSelector),
        new PropertyMetadata(string.Empty, OnVisualPropertyChanged));

    public static readonly DependencyProperty SubtitleAutomationIdProperty = DependencyProperty.Register(
        nameof(SubtitleAutomationId), typeof(string), typeof(MediaTrackSelector),
        new PropertyMetadata(string.Empty, OnVisualPropertyChanged));

    private bool _isSynchronizingSelection;

    public MediaTrackSelector()
    {
        InitializeComponent();
        UpdateVisuals();
    }

    public string VideoSummary
    {
        get => (string)GetValue(VideoSummaryProperty);
        set => SetValue(VideoSummaryProperty, value);
    }

    public object? AudioItemsSource
    {
        get => GetValue(AudioItemsSourceProperty);
        set => SetValue(AudioItemsSourceProperty, value);
    }

    public object? SubtitleItemsSource
    {
        get => GetValue(SubtitleItemsSourceProperty);
        set => SetValue(SubtitleItemsSourceProperty, value);
    }

    public object? SelectedAudioItem
    {
        get => GetValue(SelectedAudioItemProperty);
        set => SetValue(SelectedAudioItemProperty, value);
    }

    public object? SelectedSubtitleItem
    {
        get => GetValue(SelectedSubtitleItemProperty);
        set => SetValue(SelectedSubtitleItemProperty, value);
    }

    public bool ShowAudio
    {
        get => (bool)GetValue(ShowAudioProperty);
        set => SetValue(ShowAudioProperty, value);
    }

    public bool ShowSubtitles
    {
        get => (bool)GetValue(ShowSubtitlesProperty);
        set => SetValue(ShowSubtitlesProperty, value);
    }

    public string AudioAutomationId
    {
        get => (string)GetValue(AudioAutomationIdProperty);
        set => SetValue(AudioAutomationIdProperty, value);
    }

    public string SubtitleAutomationId
    {
        get => (string)GetValue(SubtitleAutomationIdProperty);
        set => SetValue(SubtitleAutomationIdProperty, value);
    }

    public event SelectionChangedEventHandler? AudioSelectionChanged;

    public event SelectionChangedEventHandler? SubtitleSelectionChanged;

    private static void OnVisualPropertyChanged(DependencyObject dependencyObject, DependencyPropertyChangedEventArgs args) =>
        ((MediaTrackSelector)dependencyObject).UpdateVisuals();

    private static void OnAudioItemsSourceChanged(DependencyObject dependencyObject, DependencyPropertyChangedEventArgs args) =>
        ((MediaTrackSelector)dependencyObject).AudioPicker.ItemsSource = args.NewValue;

    private static void OnSubtitleItemsSourceChanged(DependencyObject dependencyObject, DependencyPropertyChangedEventArgs args) =>
        ((MediaTrackSelector)dependencyObject).SubtitlePicker.ItemsSource = args.NewValue;

    private static void OnSelectedAudioItemChanged(DependencyObject dependencyObject, DependencyPropertyChangedEventArgs args)
    {
        var selector = (MediaTrackSelector)dependencyObject;
        if (!ReferenceEquals(selector.AudioPicker.SelectedItem, args.NewValue))
        {
            selector._isSynchronizingSelection = true;
            selector.AudioPicker.SelectedItem = args.NewValue;
            selector._isSynchronizingSelection = false;
        }
    }

    private static void OnSelectedSubtitleItemChanged(DependencyObject dependencyObject, DependencyPropertyChangedEventArgs args)
    {
        var selector = (MediaTrackSelector)dependencyObject;
        if (!ReferenceEquals(selector.SubtitlePicker.SelectedItem, args.NewValue))
        {
            selector._isSynchronizingSelection = true;
            selector.SubtitlePicker.SelectedItem = args.NewValue;
            selector._isSynchronizingSelection = false;
        }
    }

    private void AudioPicker_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_isSynchronizingSelection)
        {
            SelectedAudioItem = AudioPicker.SelectedItem;
        }
        AudioSelectionChanged?.Invoke(this, e);
    }

    private void SubtitlePicker_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_isSynchronizingSelection)
        {
            SelectedSubtitleItem = SubtitlePicker.SelectedItem;
        }
        SubtitleSelectionChanged?.Invoke(this, e);
    }

    private void UpdateVisuals()
    {
        var hasVideoSummary = !string.IsNullOrWhiteSpace(VideoSummary);
        VideoSummaryText.Text = VideoSummary;
        VideoRow.Visibility = hasVideoSummary ? Visibility.Visible : Visibility.Collapsed;
        AudioRow.Visibility = ShowAudio ? Visibility.Visible : Visibility.Collapsed;
        SubtitleRow.Visibility = ShowSubtitles ? Visibility.Visible : Visibility.Collapsed;
        AutomationProperties.SetAutomationId(AudioPicker, AudioAutomationId);
        AutomationProperties.SetAutomationId(SubtitlePicker, SubtitleAutomationId);
    }
}
