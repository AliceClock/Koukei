using System;
using System.ComponentModel;
using System.Linq;
using Koukei.UI.Helpers;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Koukei.UI.Controls;

public sealed partial class MediaCreditShelf : UserControl
{
    public static readonly DependencyProperty SectionProperty = DependencyProperty.Register(nameof(Section), typeof(MediaCreditSectionViewModel), typeof(MediaCreditShelf), new PropertyMetadata(null, SectionChanged));
    public MediaCreditSectionViewModel? Section { get => (MediaCreditSectionViewModel?)GetValue(SectionProperty); set => SetValue(SectionProperty, value); }
    public event EventHandler? LoadRequested;
    public event EventHandler<MediaCreditCardViewModel>? WorkInvoked;
    public event EventHandler<MediaCreditCardViewModel>? EditPeopleRequested;
    private void EditPeople_Click(object sender, RoutedEventArgs args)
    {
        if (sender is MenuFlyoutItem { Tag: MediaCreditCardViewModel item })
        { if (Section is { } model) model.FocusedId = item.Id; EditPeopleRequested?.Invoke(this, item); }
    }
    private bool _visible;
    private bool _restoring;
    private ScrollViewer? _scroll;
    public MediaCreditShelf() => InitializeComponent();
    private static void SectionChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        var shelf = (MediaCreditShelf)sender;
        if (args.OldValue is MediaCreditSectionViewModel old) old.PropertyChanged -= shelf.ModelChanged;
        if (args.NewValue is MediaCreditSectionViewModel model && shelf.IsLoaded) model.PropertyChanged += shelf.ModelChanged;
        shelf.UpdateSection();
    }
    private void Shelf_Loaded(object sender, RoutedEventArgs args)
    {
        _restoring = true;
        if (Section is { } model) { model.PropertyChanged -= ModelChanged; model.PropertyChanged += ModelChanged; }
        _scroll = FindScroll(Cards);
        if (_scroll is not null) _scroll.ViewChanged += Scroll_ViewChanged;
        UpdateSection(); RestorePosition(true);
    }
    private void Shelf_Unloaded(object sender, RoutedEventArgs args)
    {
        if (Section is { } model) model.PropertyChanged -= ModelChanged;
        if (_scroll is not null) _scroll.ViewChanged -= Scroll_ViewChanged;
        _scroll = null; _visible = false;
    }
    private void Scroll_ViewChanged(object? sender, ScrollViewerViewChangedEventArgs args)
    { if (!_restoring && Section is { } model && _scroll is not null) model.HorizontalOffset = _scroll.HorizontalOffset; }
    private void Shelf_ViewportChanged(FrameworkElement sender, EffectiveViewportChangedEventArgs args)
    {
        _visible = args.EffectiveViewport.Width > 0 && args.EffectiveViewport.Height > 0;
        if (_visible && Section is { NeedsRefresh: true, IsLoading: false, Error: null }) LoadRequested?.Invoke(this, EventArgs.Empty);
    }
    private void ModelChanged(object? sender, PropertyChangedEventArgs args) => UpdateSection();
    private void UpdateSection()
    {
        if (Section is not { } model || Cards is null) return;
        Cards.ItemsSource = model.Items;
        foreach (var item in model.Items)
            if (Cards.ContainerFromItem(item) is Control container) AutomationProperties.SetName(container, item.AccessibleName);
        Heading.Text = model.Title; Count.Text = model.CountText;
        AutomationProperties.SetName(Cards, model.Title);
        AutomationProperties.SetAutomationId(Cards, "CreditShelf_" + model.Section);
        AutomationProperties.SetAutomationId(More, "CreditsLoadMore_" + model.Section);
        More.IsEnabled = !model.IsLoading;
        More.Visibility = model.HasMore ? Visibility.Visible : Visibility.Collapsed;
        Failure.Message = model.Error ?? "";
        InfoBarFeedback.SetConditionOpen(Failure, !string.IsNullOrEmpty(model.Error));
        Progress.Visibility = model.IsLoading ? Visibility.Visible : Visibility.Collapsed;
        UpdateDimensions();
        if (_visible && model.NeedsRefresh && !model.IsLoading && model.Error is null) LoadRequested?.Invoke(this, EventArgs.Empty);
    }
    private void More_Click(object sender, RoutedEventArgs args) => LoadRequested?.Invoke(this, EventArgs.Empty);
    private void Shelf_SizeChanged(object sender, SizeChangedEventArgs args) => UpdateDimensions();
    private void UpdateDimensions()
    {
        if (Section is not { } model) return;
        var width = Resource("KoukeiCreditCardPreferredWidth");
        foreach (var item in model.Items) item.SetWidth(width);
        var poster = model.Section is >= Koukei.Application.Models.MediaCreditSection.MusicVideos and <= Koukei.Application.Models.MediaCreditSection.OtherVideo;
        // A bounded cross-axis keeps the nested panel virtualized. Text scale gets extra vertical room.
        var scale = new Windows.UI.ViewManagement.UISettings().TextScaleFactor;
        Cards.Height = width * (poster ? 1.5 : 1) + Resource("KoukeiCreditShelfTextHeight") * scale;
        if (Cards.ItemsPanelRoot is ItemsWrapGrid panel) panel.ItemWidth = width + Resource("KoukeiSpace12");
    }
    public void RestorePosition(bool restoreFocus = false)
    {
        _restoring = true;
        var model = Section;
        var offset = model?.HorizontalOffset ?? 0;
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            if (!IsLoaded || Section != model || model is null) return;
            Cards.UpdateLayout();
            FindScroll(Cards)?.ChangeView(offset, null, null, true);
            Cards.UpdateLayout();
            if (restoreFocus && model.Items.FirstOrDefault(x => x.Id == model.FocusedId) is { } item && Cards.ContainerFromItem(item) is Control container)
            {
                container.Focus(FocusState.Programmatic);
                model.FocusedId = null;
            }
            _restoring = false;
        });
    }
    private void Cards_ItemClick(object sender, ItemClickEventArgs args)
    {
        if (args.ClickedItem is MediaCreditCardViewModel item)
        { if (Section is { } model) model.FocusedId = item.Id; WorkInvoked?.Invoke(this, item); }
    }
    private void Cards_ContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (args.InRecycleQueue || args.Item is not MediaCreditCardViewModel item) return;
        AutomationProperties.SetName(args.ItemContainer, item.AccessibleName);
        AutomationProperties.SetHelpText(args.ItemContainer, MediaCreditsText.Get(item.CanOpen ? "OpenDetails" : "DetailsUnavailable"));
        AutomationProperties.SetAutomationId(args.ItemContainer, "Credit_" + item.Id.ToString("N"));
    }
    internal static ScrollViewer? FindScroll(DependencyObject root)
    {
        if (root is ScrollViewer viewer) return viewer;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            if (FindScroll(VisualTreeHelper.GetChild(root, i)) is { } found) return found;
        return null;
    }
    private static double Resource(string key) => (double)Microsoft.UI.Xaml.Application.Current.Resources[key];
}
