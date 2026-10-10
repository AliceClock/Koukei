#if DEBUG
using System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Automation;
using Koukei.UI.Helpers;
using Windows.Graphics;

namespace Koukei.UI.Controls;

/// <summary>Opt-in, isolated-data UI acceptance fixture. Never appears in release builds.</summary>
internal sealed class WorkspaceTemplatePreview : Window
{
    private static WorkspaceTemplatePreview? _window;
    internal static void Show() { _window = new(); _window.Activate(); }
    private WorkspaceTemplatePreview()
    {
        Title = "Workspace template preview";
        SystemBackdrop = new MicaBackdrop();
        var workspace = new KoukeiMediaWorkspaceTemplate();
        var editor = new KoukeiMediaEditorTemplate();
        var identity = new TextBlock { Text = "光景 · 示例影片", Style = (Style)Microsoft.UI.Xaml.Application.Current.Resources["KoukeiSectionTitleTextStyle"] };
        editor.IdentityContent = identity;
        foreach (var heading in new[] { "信息", "分类与归组", "高级" })
        {
            var fields = new StackPanel { Spacing = 12, Padding = (Thickness)Microsoft.UI.Xaml.Application.Current.Resources["KoukeiWorkspaceFormPadding"] };
            fields.Children.Add(new TextBox { Header = heading == "信息" ? "标题" : "名称", Text = "光景 · 示例影片" });
            fields.Children.Add(new TextBox { Header = "说明", Text = "保留媒体内容，清楚表达修改范围。", AcceptsReturn = true });
            editor.Sections.Add(new MediaEditorSection { Header = heading, Content = new ScrollViewer { Content = fields } });
        }
        workspace.EditorContent = editor;
        var listArea = new Grid(); listArea.RowDefinitions.Add(new() { Height = GridLength.Auto }); listArea.RowDefinitions.Add(new() { Height = new(1, GridUnitType.Star) });
        listArea.Children.Add(new AutoSuggestBox { PlaceholderText = "搜索标题或路径", Style = (Style)Microsoft.UI.Xaml.Application.Current.Resources["KoukeiSearchBoxStyle"] });
        var list = new ListView { SelectionMode = ListViewSelectionMode.Multiple, IsMultiSelectCheckBoxEnabled = true, ItemContainerStyle = (Style)Microsoft.UI.Xaml.Application.Current.Resources["KoukeiWorkspaceListItemStyle"] };
        foreach (var name in new[] { "光景 · 示例影片", "远方 · 第一季第 1 集", "夜航 · 原声音乐" })
        {
            var button = new Button { Content = name, Style = (Style)Microsoft.UI.Xaml.Application.Current.Resources["KoukeiWorkspaceRowButtonStyle"] };
            button.Click += (_, _) => { identity.Text = name; workspace.ActiveView = MediaWorkspaceView.Editor; };
            list.Items.Add(button);
        }
        Grid.SetRow(list, 1); listArea.Children.Add(list); workspace.ListContent = listArea;
        var commands = new WrappingCommandPanel { Spacing = 8 };
        var back = new Button { Content = "返回列表" }; back.Click += (_, _) => workspace.ActiveView = MediaWorkspaceView.List;
        var batch = new Button { Content = "整理所选" }; batch.Click += (_, _) => { identity.Text = "批量归组"; editor.SelectedIndex = 1; workspace.ActiveView = MediaWorkspaceView.Editor; };
        commands.Children.Add(back); commands.Children.Add(batch);
        var scaffold = new PageScaffold { LayoutProfile = PageLayoutProfile.Workspace, BodyPaddingMode = PageBodyPaddingMode.Horizontal,
            TitleContent = new TextBlock { Text = "媒体工作台", Style = (Style)Microsoft.UI.Xaml.Application.Current.Resources["KoukeiPageTitleTextStyle"] }, Body = workspace, FooterActionsContent = commands };
        scaffold.ResponsiveLayoutChanged += (_, e) => workspace.Breakpoint = e.Breakpoint;
        AutomationProperties.SetAutomationId(scaffold, "WorkspaceTemplatePreview");
        Content = scaffold; AppWindow.Resize(new SizeInt32(1200, 780));
        if (Environment.GetEnvironmentVariable("KOUKEI_WORKSPACE_PREVIEW") != "list") workspace.ActiveView = MediaWorkspaceView.Editor;
    }
}
#endif
