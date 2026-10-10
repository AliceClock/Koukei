using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Koukei.Application.Models;
using Koukei.Application.Services;
using Koukei.UI.Controls;
using Koukei.UI.Helpers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Storage.Pickers;

namespace Koukei.UI.Dialogs;

internal static class CreditMetadataDialogs
{
    public static async Task<bool> EditAsync(XamlRoot root, CreditTarget target, CancellationToken token, IServiceProvider? services = null)
    {
        using var scope = (services ?? App.Services!).CreateScope();
        var bus = scope.ServiceProvider.GetRequiredService<ICreditMetadataBus>();
        var editor = await bus.GetEditorAsync(target, token) ?? throw new InvalidOperationException(Text("NotFound"));
        var body = Stack();
        body.Children.Add(Label(editor.Name));
        var overview = new TextBox { Header = Text("Field_Overview"), Text = editor.Overview ?? "", AcceptsReturn = true, TextWrapping = TextWrapping.Wrap };
        AutomationProperties.SetAutomationId(overview, "CreditEditOverview");
        var links = new TextBox { Header = Text("Field_Links"), PlaceholderText = Text("LinksFormat"),
            Text = string.Join(Environment.NewLine, editor.Links.Select(x => $"{x.Label} | {x.Url}")), AcceptsReturn = true, TextWrapping = TextWrapping.Wrap };
        AutomationProperties.SetAutomationId(links, "CreditEditLinks");
        body.Children.Add(overview); body.Children.Add(links); body.Children.Add(Label(Text("LinksFormat")));
        var portrait = ImageEditor(body, target.Kind == CreditEntityKind.Person ? Text("Field_Portrait") : Text("Field_Logo"), editor.PortraitPath, "CreditEditPortrait");
        var background = ImageEditor(body, Text("Field_Background"), editor.BackgroundPath, "CreditEditBackground");
        var locks = new Dictionary<CreditMetadataField, CheckBox>();
        body.Children.Add(Label(Text("ManualProtection")));
        foreach (var field in Enum.GetValues<CreditMetadataField>())
        {
            var box = new CheckBox { Content = string.Format(Text("LockField"), FieldName(field, target)),
                IsChecked = editor.Fields.Any(x => x.Field == field && x.IsLocked) };
            locks.Add(field, box); body.Children.Add(box);
        }
        var (dialog, feedback) = Dialog(root, Text("EditTitle"), body, Text("Save"));
        var saved = false;
        dialog.PrimaryButtonClick += async (_, args) =>
        {
            var deferral = args.GetDeferral(); args.Cancel = true; dialog.IsPrimaryButtonEnabled = false;
            try
            {
                var parsed = ParseLinks(links.Text);
                var changed = new HashSet<CreditMetadataField>();
                if (overview.Text != (editor.Overview ?? "")) changed.Add(CreditMetadataField.Overview);
                if (!parsed.SequenceEqual(editor.Links)) changed.Add(CreditMetadataField.Links);
                if (portrait.Text != (editor.PortraitPath ?? "")) changed.Add(CreditMetadataField.Portrait);
                if (background.Text != (editor.BackgroundPath ?? "")) changed.Add(CreditMetadataField.Background);
                await bus.SaveEditorAsync(target, new(editor.Revision, changed, overview.Text, parsed,
                    NullIfEmpty(portrait.Text), NullIfEmpty(background.Text), locks.ToDictionary(x => x.Key, x => x.Value.IsChecked == true)), token);
                saved = true; args.Cancel = false;
            }
            catch (Exception ex) { Error(feedback, ex); }
            finally { dialog.IsPrimaryButtonEnabled = true; deferral.Complete(); }
        };
        await ShowAsync(dialog, token);
        return saved;
    }

    public static async Task<bool> IdentifyAsync(XamlRoot root, CreditTarget target, CancellationToken token, IServiceProvider? services = null)
    {
        using var scope = (services ?? App.Services!).CreateScope();
        var bus = scope.ServiceProvider.GetRequiredService<ICreditMetadataBus>();
        var editor = await bus.GetEditorAsync(target, token) ?? throw new InvalidOperationException(Text("NotFound"));
        var body = Stack(); body.Children.Add(Label(editor.Name)); body.Children.Add(Label(Text("IdentifyHelp")));
        var source = new ComboBox { Header = Text("Source"), ItemsSource = new[] { "TMDB", "MusicBrainz" }, SelectedIndex = 0, HorizontalAlignment = HorizontalAlignment.Stretch };
        var query = new TextBox { Header = Text("SearchName"), Text = editor.Name };
        var search = new Button { Content = Text("SearchAction") };
        var candidates = new ComboBox { Header = Text("Candidates"), HorizontalAlignment = HorizontalAlignment.Stretch };
        var bound = Label("");
        body.Children.Add(source); body.Children.Add(query); body.Children.Add(search); body.Children.Add(candidates); body.Children.Add(bound);
        var previewBody = Stack(); body.Children.Add(previewBody);
        var (dialog, feedback) = Dialog(root, Text("IdentifyTitle"), body, Text("Preview"));
        CreditMetadataPreview? preview = null;
        var choices = new Dictionary<CreditMetadataField, CheckBox>();
        var overwrite = new CheckBox { Content = Text("OverwriteProtected") };
        var saved = false;
        string ProviderKey() => source.SelectedIndex == 0 ? "tmdb" : "musicbrainz";
        CreditMetadataIdentity? BoundIdentity() => editor.Identities.FirstOrDefault(x => x.ProviderKey == ProviderKey());
        void ResetPreview()
        {
            preview = null; previewBody.Children.Clear(); choices.Clear(); dialog.PrimaryButtonText = Text("Preview");
            var identity = BoundIdentity();
            bound.Text = identity is null ? "" : string.Format(Text("BoundIdentity"), identity.ProviderKey, identity.ExternalId);
            query.IsEnabled = identity is null; search.IsEnabled = identity is null; candidates.IsEnabled = identity is null;
            dialog.IsPrimaryButtonEnabled = identity is not null || candidates.SelectedItem is CreditMetadataCandidate;
        }
        source.SelectionChanged += (_, _) => { candidates.ItemsSource = null; ResetPreview(); };
        candidates.SelectionChanged += (_, _) => ResetPreview();
        query.TextChanged += (_, _) => { candidates.ItemsSource = null; ResetPreview(); };
        search.Click += async (_, _) =>
        {
            search.IsEnabled = false; source.IsEnabled = false;
            InfoBarFeedback.SetConditionOpen(feedback, false);
            try
            {
                var results = await bus.SearchAsync(target, ProviderKey(), query.Text, CultureInfo.CurrentUICulture.Name, token);
                candidates.ItemsSource = results;
                if (results.Count == 0) { feedback.Message = Text("NoCandidates"); InfoBarFeedback.SetConditionOpen(feedback, true); }
            }
            catch (Exception ex) { Error(feedback, ex); }
            finally { source.IsEnabled = true; search.IsEnabled = BoundIdentity() is null; }
        };
        dialog.PrimaryButtonClick += async (_, args) =>
        {
            var deferral = args.GetDeferral(); args.Cancel = true; dialog.IsPrimaryButtonEnabled = false;
            source.IsEnabled = false; search.IsEnabled = false; candidates.IsEnabled = false; query.IsEnabled = false;
            try
            {
                if (preview is null)
                {
                    var identity = BoundIdentity() ?? (candidates.SelectedItem as CreditMetadataCandidate)?.Identity;
                    if (identity is null) return;
                    preview = await bus.PreviewAsync(target, identity, CultureInfo.CurrentUICulture.Name, token);
                    previewBody.Children.Clear(); choices.Clear();
                    previewBody.Children.Add(Label(preview.Candidate.ToString()));
                    foreach (var field in Enum.GetValues<CreditMetadataField>())
                    {
                        var proposed = field switch { CreditMetadataField.Overview => preview.Overview,
                            CreditMetadataField.Links => string.Join(Environment.NewLine, preview.Links.Select(x => $"{x.Label}: {x.Url}")),
                            CreditMetadataField.Portrait => preview.PortraitUrl, _ => preview.BackgroundUrl };
                        if (string.IsNullOrWhiteSpace(proposed)) continue;
                        var current = field switch { CreditMetadataField.Overview => editor.Overview,
                            CreditMetadataField.Links => string.Join(Environment.NewLine, editor.Links.Select(x => $"{x.Label}: {x.Url}")),
                            CreditMetadataField.Portrait => editor.PortraitPath, _ => editor.BackgroundPath };
                        var protectedField = editor.Fields.Any(x => x.Field == field && (x.IsLocked || x.IsManual));
                        var choice = new CheckBox { Content = FieldName(field, target) + (protectedField ? " · " + Text("Protected") : ""), IsChecked = !protectedField, IsEnabled = !protectedField };
                        choices.Add(field, choice); previewBody.Children.Add(choice);
                        previewBody.Children.Add(Label(string.Format(Text("CurrentValue"), current ?? Text("Missing"))));
                        previewBody.Children.Add(Label(string.Format(Text("ProposedValue"), proposed)));
                        if (field is CreditMetadataField.Portrait or CreditMetadataField.Background && Uri.TryCreate(proposed, UriKind.Absolute, out var image))
                        {
                            var picture = new Image { Source = new BitmapImage(image) { DecodePixelWidth = 448 }, Stretch = Microsoft.UI.Xaml.Media.Stretch.Uniform,
                                MaxHeight = (double)Microsoft.UI.Xaml.Application.Current.Resources["KoukeiCreditHeroArtworkWidth"] };
                            AutomationProperties.SetName(picture, FieldName(field, target));
                            previewBody.Children.Add(picture);
                        }
                    }
                    overwrite.IsChecked = false;
                    previewBody.Children.Add(overwrite);
                    dialog.PrimaryButtonText = Text("Apply");
                }
                else
                {
                    await bus.ApplyAsync(preview, choices.Where(x => x.Value.IsChecked == true).Select(x => x.Key).ToHashSet(), overwrite.IsChecked == true, token);
                    saved = true; args.Cancel = false;
                }
            }
            catch (Exception ex) { Error(feedback, ex); }
            finally
            {
                source.IsEnabled = true; query.IsEnabled = BoundIdentity() is null; search.IsEnabled = query.IsEnabled; candidates.IsEnabled = query.IsEnabled;
                dialog.IsPrimaryButtonEnabled = true; deferral.Complete();
            }
        };
        overwrite.Checked += (_, _) => { foreach (var choice in choices.Values) choice.IsEnabled = true; };
        overwrite.Unchecked += (_, _) =>
        {
            foreach (var pair in choices)
                if (editor.Fields.Any(x => x.Field == pair.Key && (x.IsManual || x.IsLocked))) { pair.Value.IsChecked = false; pair.Value.IsEnabled = false; }
        };
        ResetPreview();
        await ShowAsync(dialog, token);
        return saved;
    }

    private static TextBox ImageEditor(StackPanel body, string label, string? path, string automationId)
    {
        var entry = new TextBox { Header = label, Text = path ?? "", IsReadOnly = true, TextWrapping = TextWrapping.Wrap };
        AutomationProperties.SetAutomationId(entry, automationId);
        body.Children.Add(entry);
        var commands = new WrappingCommandPanel { Spacing = Space() };
        var pick = new Button { Content = Text("ChooseImage") };
        var clear = new Button { Content = Text("ClearImage") };
        AutomationProperties.SetAutomationId(pick, automationId + "Choose");
        AutomationProperties.SetAutomationId(clear, automationId + "Clear");
        var chooseName = $"{label} · {Text("ChooseImage")}";
        var clearName = $"{label} · {Text("ClearImage")}";
        AutomationProperties.SetName(pick, chooseName);
        AutomationProperties.SetName(clear, clearName);
        ToolTipService.SetToolTip(pick, chooseName);
        ToolTipService.SetToolTip(clear, clearName);
        clear.Click += (_, _) => entry.Text = "";
        pick.Click += async (_, _) =>
        {
            try
            {
                var picker = new FileOpenPicker();
                foreach (var extension in new[] { ".jpg", ".jpeg", ".png", ".webp", ".bmp" }) picker.FileTypeFilter.Add(extension);
                WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(App.MainWindow));
                if (await picker.PickSingleFileAsync() is { } file) entry.Text = file.Path;
            }
            catch (Exception ex) { entry.Description = ex.Message; }
        };
        commands.Children.Add(pick); commands.Children.Add(clear); body.Children.Add(commands);
        return entry;
    }
    private static (ContentDialog Dialog, InfoBar Feedback) Dialog(XamlRoot root, string title, StackPanel body, string primary)
    {
        var feedback = new InfoBar { Severity = InfoBarSeverity.Error, IsClosable = true, Style = (Style)Microsoft.UI.Xaml.Application.Current.Resources["KoukeiInfoBarStyle"] };
        InfoBarFeedback.SetKind(feedback, InfoBarDisplayKind.Condition);
        var scaffold = new KoukeiDialogScaffold { LayoutProfile = DialogLayoutProfile.Standard, NoticeContent = feedback,
            Body = new ScrollViewer { Content = body, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto } };
        return (new ContentDialog { XamlRoot = root, Title = title, Content = scaffold, PrimaryButtonText = primary, CloseButtonText = Text("Cancel"), DefaultButton = ContentDialogButton.Primary }, feedback);
    }
    private static async Task ShowAsync(ContentDialog dialog, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var registration = token.Register(() => dialog.DispatcherQueue.TryEnqueue(dialog.Hide));
        await dialog.ShowAsync(); token.ThrowIfCancellationRequested();
    }
    private static IReadOnlyList<CreditExternalLink> ParseLinks(string value) => value.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
        .Select(line =>
        {
            var pair = line.Split('|', 2, StringSplitOptions.TrimEntries);
            if (pair.Length != 2 || string.IsNullOrWhiteSpace(pair[0]) || !Uri.TryCreate(pair[1], UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
                throw new ArgumentException(Text("InvalidLink"));
            return new CreditExternalLink(pair[0], uri.AbsoluteUri);
        }).ToArray();
    private static void Error(InfoBar feedback, Exception error) { feedback.Title = Text("SaveFailed"); feedback.Message = error.Message; InfoBarFeedback.SetConditionOpen(feedback, true); }
    private static string? NullIfEmpty(string value) => string.IsNullOrWhiteSpace(value) ? null : value;
    private static string FieldName(CreditMetadataField field, CreditTarget target) => Text("Field_" + (field == CreditMetadataField.Portrait && target.Kind == CreditEntityKind.Studio ? "Logo" : field.ToString()));
    private static TextBlock Label(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap, Style = (Style)Microsoft.UI.Xaml.Application.Current.Resources["KoukeiBodyTextStyle"] };
    private static StackPanel Stack() => new() { Spacing = Space() };
    private static double Space() => (double)Microsoft.UI.Xaml.Application.Current.Resources["KoukeiSpace12"];
    private static string Text(string key) => MediaCreditsText.Get(key);
}
