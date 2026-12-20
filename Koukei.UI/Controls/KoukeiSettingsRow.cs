using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using System;
using Windows.Foundation;

namespace Koukei.UI.Controls;

/// <summary>Label and optional supporting text for one native settings editor.</summary>
public sealed class KoukeiSettingsRow : ContentControl
{
    public static readonly DependencyProperty HeaderProperty = DependencyProperty.Register(
        nameof(Header), typeof(string), typeof(KoukeiSettingsRow), new PropertyMetadata(""));
    public static readonly DependencyProperty HeaderIconProperty = DependencyProperty.Register(
        nameof(HeaderIcon), typeof(IconElement), typeof(KoukeiSettingsRow), new PropertyMetadata(null));
    public static readonly DependencyProperty DescriptionProperty = DependencyProperty.Register(
        nameof(Description), typeof(object), typeof(KoukeiSettingsRow),
        new PropertyMetadata(null, (owner, _) => ((KoukeiSettingsRow)owner).UpdateDescription()));

    public string Header { get => (string)GetValue(HeaderProperty); set => SetValue(HeaderProperty, value); }
    public IconElement? HeaderIcon { get => GetValue(HeaderIconProperty) as IconElement; set => SetValue(HeaderIconProperty, value); }
    public object? Description { get => GetValue(DescriptionProperty); set => SetValue(DescriptionProperty, value); }

    protected override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        UpdateDescription();
        if (Content is Control editor && string.IsNullOrEmpty(AutomationProperties.GetName(editor)) &&
            GetTemplateChild("Label") is TextBlock label)
            AutomationProperties.SetLabeledBy(editor, label);
    }

    private void UpdateDescription()
    {
        if (GetTemplateChild("Details") is Border presenter)
            presenter.Child = Description is string text ? new TextBlock
            {
                Text = text, TextWrapping = TextWrapping.Wrap,
                Style = (Style)Microsoft.UI.Xaml.Application.Current.Resources["KoukeiReadingTextStyle"]
            } : Description as UIElement;
    }
}

// Size from the row's actual constraints, including nested flyouts and enlarged text.
public sealed class SettingsRowLayout : Panel
{
    private const double Gap = 12;
    private bool _stacked;

    protected override Size MeasureOverride(Size available)
    {
        var label = Children[0];
        var editor = (ContentPresenter)Children[1];
        editor.Measure(available);
        var size = editor.DesiredSize;
        var gap = size.Width > 0 ? Gap : 0;
        _stacked = editor.Content is StackPanel || size.Width > 0 &&
            (available.Width - size.Width - gap < 152 || available.Width < 440 && editor.Content is not ToggleSwitch);
        label.Measure(new Size(_stacked ? available.Width : Math.Max(0, available.Width - size.Width - gap), available.Height));
        var text = label.DesiredSize;
        return _stacked
            ? new Size(Math.Max(text.Width, size.Width), text.Height + 8 + size.Height)
            : new Size(text.Width + gap + size.Width, Math.Max(text.Height, size.Height));
    }

    protected override Size ArrangeOverride(Size final)
    {
        var label = Children[0];
        var editor = (ContentPresenter)Children[1];
        var h = label.DesiredSize.Height;
        var size = editor.DesiredSize;
        if (_stacked)
        {
            label.Arrange(new Rect(0, 0, final.Width, h));
            editor.Arrange(new Rect(0, h + 8, editor.Content is StackPanel ? final.Width : size.Width, size.Height));
        }
        else
        {
            var gap = size.Width > 0 ? Gap : 0;
            label.Arrange(new Rect(0, (final.Height - h) / 2, Math.Max(0, final.Width - size.Width - gap), h));
            editor.Arrange(new Rect(final.Width - size.Width, (final.Height - size.Height) / 2, size.Width, size.Height));
        }
        return final;
    }
}
