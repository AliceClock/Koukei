using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;

namespace Koukei.UI.Controls;

[ContentProperty(Name = nameof(Sections))]
public sealed partial class KoukeiMediaEditorTemplate : UserControl
{
    public ObservableCollection<MediaEditorSection> Sections { get; } = new();
    public static readonly DependencyProperty IdentityContentProperty = DependencyProperty.Register(nameof(IdentityContent), typeof(object), typeof(KoukeiMediaEditorTemplate), new PropertyMetadata(null));
    public static readonly DependencyProperty SelectedIndexProperty = DependencyProperty.Register(nameof(SelectedIndex), typeof(int), typeof(KoukeiMediaEditorTemplate), new PropertyMetadata(0, SelectedIndexChanged));
    public static readonly DependencyProperty IsCompactProperty = DependencyProperty.Register(nameof(IsCompact), typeof(bool), typeof(KoukeiMediaEditorTemplate), new PropertyMetadata(true));
    public object? IdentityContent { get => GetValue(IdentityContentProperty); set => SetValue(IdentityContentProperty, value); }
    public int SelectedIndex { get => (int)GetValue(SelectedIndexProperty); set => SetValue(SelectedIndexProperty, value); }
    public object? SelectedItem
    {
        get => SelectedIndex >= 0 && SelectedIndex < Sections.Count ? Sections[SelectedIndex] : null;
        set { if (value is MediaEditorSection section && Sections.IndexOf(section) is var index && index >= 0) SelectedIndex = index; }
    }
    public ScrollViewer? CurrentScrollViewer => SelectedItem is MediaEditorSection { Content: ScrollViewer viewer } ? viewer : null;
    public bool IsCompact { get => (bool)GetValue(IsCompactProperty); private set => SetValue(IsCompactProperty, value); }
    public string SelectorAutomationId
    {
        get => AutomationProperties.GetAutomationId(SectionSelector);
        set
        {
            AutomationProperties.SetAutomationId(SectionSelector, value);
            AutomationProperties.SetAutomationId(SectionNavigation, value + "Navigation");
            UpdateNavigationAutomationIds();
        }
    }
    public event EventHandler? SelectionChanged;
    public event EventHandler? FormLayoutChanged;
    private bool _changing;
    private int _displayedIndex = -1;
    private readonly Dictionary<MediaEditorSection, double> _offsets = new();

    public KoukeiMediaEditorTemplate()
    {
        InitializeComponent();
        Sections.CollectionChanged += Sections_Changed;
        Loaded += (_, _) => { SynchronizeSelection(); UpdatePresentation(); };
    }

    public void FocusField(int sectionIndex, Control target)
    {
        SelectedIndex = sectionIndex;
        UpdateLayout();
        target.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false });
        target.Focus(FocusState.Keyboard);
    }

    private void Sections_Changed(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action != NotifyCollectionChangedAction.Add) throw new InvalidOperationException("Editor sections are declared once; update their content and state instead.");
        foreach (MediaEditorSection section in e.NewItems!)
        {
            section.Visibility = Visibility.Collapsed;
            SectionContent.Children.Add(section);
            var navigationItem = new SelectorBarItem();
            navigationItem.SetBinding(SelectorBarItem.TextProperty, new Binding { Source = section, Path = new PropertyPath(nameof(section.Header)) });
            navigationItem.SetBinding(IsEnabledProperty, new Binding { Source = section, Path = new PropertyPath(nameof(section.IsEnabled)) });
            SectionNavigation.Items.Add(navigationItem);
            var option = new ComboBoxItem();
            option.SetBinding(ContentControl.ContentProperty, new Binding { Source = section, Path = new PropertyPath(nameof(section.Header)) });
            option.SetBinding(IsEnabledProperty, new Binding { Source = section, Path = new PropertyPath(nameof(section.IsEnabled)) });
            SectionSelector.Items.Add(option);
            section.RegisterPropertyChangedCallback(MediaEditorSection.IsAvailableProperty, (_, _) => ApplyAvailability(section, navigationItem, option));
            ApplyAvailability(section, navigationItem, option);
        }
        UpdateNavigationAutomationIds();
        SynchronizeSelection();
    }

    private void ApplyAvailability(MediaEditorSection section, SelectorBarItem navigationItem, ComboBoxItem option)
    {
        var visibility = section.IsAvailable ? Visibility.Visible : Visibility.Collapsed;
        navigationItem.Visibility = visibility;
        option.Visibility = visibility;
        // A hidden tab cannot stay open: fall back to the first section.
        if (!section.IsAvailable && ReferenceEquals(SelectedItem, section)) SelectedIndex = 0;
    }

    private void UpdateNavigationAutomationIds()
    {
        for (var i = 0; i < SectionNavigation.Items.Count; i++)
        {
            var existingId = AutomationProperties.GetAutomationId(Sections[i]);
            AutomationProperties.SetAutomationId(SectionNavigation.Items[i],
                string.IsNullOrEmpty(existingId) ? SelectorAutomationId + "Section" + i : existingId);
        }
    }

    private static void SelectedIndexChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e)
    {
        var editor = (KoukeiMediaEditorTemplate)sender;
        editor.SynchronizeSelection();
        editor.SelectionChanged?.Invoke(editor, EventArgs.Empty);
    }

    private void SynchronizeSelection()
    {
        if (_changing || SectionNavigation is null || SelectedIndex < 0 || SelectedIndex >= Sections.Count) return;
        _changing = true;
        try
        {
            if (_displayedIndex != SelectedIndex)
            {
                if (_displayedIndex >= 0 && Sections[_displayedIndex].Content is ScrollViewer previous)
                    _offsets[Sections[_displayedIndex]] = previous.VerticalOffset;
                for (var i = 0; i < Sections.Count; i++)
                    Sections[i].Visibility = i == SelectedIndex ? Visibility.Visible : Visibility.Collapsed;
                _displayedIndex = SelectedIndex;
                // The same fields remain in the visual tree. Restore only the newly visible region.
                if (IsLoaded && CurrentScrollViewer is { } viewer)
                {
                    UpdateLayout();
                    viewer.ChangeView(null, _offsets.GetValueOrDefault(Sections[SelectedIndex]), null, true);
                }
            }
            SectionNavigation.SelectedItem = SectionNavigation.Items[SelectedIndex];
            SectionSelector.SelectedIndex = SelectedIndex;
        }
        finally { _changing = false; }
    }

    private void Navigation_Changed(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        if (!_changing && sender.SelectedItem is { } item) SelectedIndex = sender.Items.IndexOf(item);
    }

    private void Selector_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_changing && SectionSelector.SelectedIndex >= 0) SelectedIndex = SectionSelector.SelectedIndex;
    }

    private void Editor_SizeChanged(object sender, SizeChangedEventArgs e) => UpdatePresentation();

    private void UpdatePresentation()
    {
        if (SectionNavigation is null) return;
        SectionContent.Width = Math.Min(ActualWidth, SectionContent.MaxWidth);
        var compact = ActualWidth < (double)Microsoft.UI.Xaml.Application.Current.Resources["KoukeiWorkspaceFormTwoColumnWidth"];
        var changed = IsCompact != compact;
        var returnNavigationFocus = changed && XamlRoot is not null &&
            IsWithin(FocusManager.GetFocusedElement(XamlRoot) as DependencyObject,
                compact ? SectionNavigation : SectionSelector);
        IsCompact = compact;
        SectionSelector.Visibility = compact ? Visibility.Visible : Visibility.Collapsed;
        SectionNavigation.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        IdentityHost.Visibility = IdentityContent is null ? Visibility.Collapsed : Visibility.Visible;
        if (changed) FormLayoutChanged?.Invoke(this, EventArgs.Empty);
        if (returnNavigationFocus)
        {
            UpdateLayout();
            if (compact) SectionSelector.Focus(FocusState.Keyboard);
            else SectionNavigation.SelectedItem?.Focus(FocusState.Keyboard);
        }
    }

    private static bool IsWithin(DependencyObject? element, DependencyObject parent)
    {
        for (; element is not null; element = VisualTreeHelper.GetParent(element))
            if (ReferenceEquals(element, parent)) return true;
        return false;
    }
}
