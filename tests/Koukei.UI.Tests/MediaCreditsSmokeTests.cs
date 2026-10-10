using System.Diagnostics;
using FlaUI.Core;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Capturing;
using FlaUI.Core.Definitions;
using FlaUI.UIA3;
using Koukei.Application;
using Koukei.Application.Services;
using Koukei.Data;
using Koukei.Data.Entities;
using Koukei.Data.Entities.Video.Movie;
using Koukei.Data.Enums;
using Koukei.UI.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Koukei.UI.Tests;

public sealed partial class NavigationSmokeTests
{
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task Person_details_open_from_media_restore_works_and_adapt_to_small_windows(int themeIndex)
    {
        var token = TestContext.Current.CancellationToken;
        using var directory = new TempDirectory("person-details-smoke");
        var movieIds = Enumerable.Range(0, 75).Select(_ => Guid.NewGuid()).ToArray();
        var studioId = Guid.NewGuid();
        var companyImage = Path.Combine(directory.Path, "company-image.png");
        File.Copy(Path.Combine(RepositoryPaths.UiProjectDirectory, "Assets", "Square150x150Logo.scale-200.png"), companyImage);
        await using (var services = new ServiceCollection().AddKoukeiApplication(Path.Combine(directory.Path, KoukeiApplicationDefaults.DefaultDatabaseFileName)).BuildServiceProvider())
        {
            await using var scope = services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<IKoukeiDataGateway>().EnsureReadyAsync(token);
            var db = scope.ServiceProvider.GetRequiredService<KoukeiDbContext>();
            var person = new Person { Name = "Featured person" };
            person.Images.Add(MediaArtworkTestData.Person(Path.Combine(directory.Path, "missing.png"), LinkedImageType.Primary));
            var studio = new Studio { Id = studioId, Name = "Company with a longer display name" };
            for (var i = 0; i < movieIds.Length; i++)
            {
                var movie = new Movie { Id = movieIds[i], Name = $"Credit film {i:000}", ProductionYear = 2024 };
                movie.RelatedPeople.Add(new() { Person = person, Role = RoleKind.Actor });
                movie.Studios.Add(new() { Studio = studio });
                db.Add(movie);
            }
            await db.SaveChangesAsync(token);
        }
        using var dpiScope = new PerMonitorDpiScope();
        var diagnostics = Path.Combine(RepositoryPaths.Root, "TestResults", "person-details", "theme-" + themeIndex);
        Directory.CreateDirectory(diagnostics);
        var executable = RepositoryPaths.GetUiExecutablePath();
        var start = new ProcessStartInfo(executable) { WorkingDirectory = Path.GetDirectoryName(executable)!, UseShellExecute = false };
        start.Environment["KOUKEI_USER_DATA_HOME"] = directory.Path;
        start.Environment["KOUKEI_UI_STARTUP_DIAGNOSTICS"] = Path.Combine(diagnostics, "startup.log");
        using var process = Process.Start(start)!;
        using var application = FlaUI.Core.Application.Attach(process.Id);
        using var automation = new UIA3Automation();
        Window? window = null;
        try
        {
            window = WaitFor(() => application.GetMainWindow(automation, TimeSpan.FromMilliseconds(100)), StartupTimeout, process, "person details window");
            WaitForId(window, "PageHome", StartupTimeout, process);
            Assert.Null(window.FindFirstDescendant(c => c.ByAutomationId("NavPeople")));
            Assert.Null(window.FindFirstDescendant(c => c.ByAutomationId("NavStudios")));
            SelectNavigationItem(window, "NavSettings", process);
            WaitForId(window, "ThemeSelector", NavigationTimeout, process).AsComboBox().Select(themeIndex);
            NavigateToPosterCategory(window, "NavVideoMovie", process);
            var posters = WaitForId(window, "CinematicMediaPosterGrid", NavigationTimeout, process);
            var poster = WaitFor(() => posters.FindFirstDescendant(c => c.ByControlType(ControlType.ListItem)), NavigationTimeout, process, "movie card");
            poster.Patterns.Invoke.Pattern.Invoke();
            var credits = WaitForId(window, "MediaDetailPeople", NavigationTimeout, process);
            var company = WaitFor(() => window.FindFirstDescendant(c => c.ByControlType(ControlType.Hyperlink).And(c.ByName("Company with a longer display name"))), NavigationTimeout, process, "company link");
            company.Patterns.Invoke.Pattern.Invoke();
            WaitForId(window, "PageStudioDetail", NavigationTimeout, process);
            WaitForSelectedNavigationItem(window, "NavVideoLibrary", process);
            void CompanyDialogAction(string chinese, string english)
            {
                WaitFor(() => window.FindFirstDescendant(c => c.ByControlType(ControlType.Button).And(c.ByName(chinese)))
                    ?? window.FindFirstDescendant(c => c.ByControlType(ControlType.Button).And(c.ByName(english))),
                    NavigationTimeout, process, english).Patterns.Invoke.Pattern.Invoke();
                WaitFor(() => window.FindFirstDescendant(c => c.ByAutomationId("CreditEditOverview")) is null ? window : null,
                    NavigationTimeout, process, "company editor closed");
                WaitFor(() => WaitForId(window, "CreditsEdit", NavigationTimeout, process) is { IsEnabled: true } edit ? edit : null,
                    NavigationTimeout, process, "company editor enabled after closing");
            }
            WaitForId(window, "CreditsEdit", NavigationTimeout, process).Patterns.Invoke.Pattern.Invoke();
            WaitForId(window, "CreditEditOverview", NavigationTimeout, process).AsTextBox().Text = "Discarded company biography";
            CompanyDialogAction("取消", "Cancel");
            await using (var services = new ServiceCollection().AddKoukeiApplication(Path.Combine(directory.Path, KoukeiApplicationDefaults.DefaultDatabaseFileName)).BuildServiceProvider())
            {
                await using var scope = services.CreateAsyncScope();
                var unchanged = await scope.ServiceProvider.GetRequiredService<ICreditMetadataBus>().GetEditorAsync(
                    new(Koukei.Application.Models.CreditEntityKind.Studio, studioId), token);
                Assert.NotNull(unchanged); Assert.Null(unchanged.Overview); Assert.Equal(0, unchanged.Revision);
            }
            WaitFor(() => WaitForId(window, "CreditsEdit", NavigationTimeout, process) is { IsEnabled: true } edit ? edit : null,
                NavigationTimeout, process, "company editor ready").Patterns.Invoke.Pattern.Invoke();
            var companyBiography = string.Join(Environment.NewLine, Enumerable.Range(1, 8).Select(index => $"Company biography line {index}."));
            WaitForId(window, "CreditEditOverview", NavigationTimeout, process).AsTextBox().Text = companyBiography;
            WaitForId(window, "CreditEditLinks", NavigationTimeout, process).AsTextBox().Text = "Company site | https://example.invalid/company";
            void ChooseCompanyImage(string fieldId)
            {
                var choose = WaitForId(window, fieldId + "Choose", NavigationTimeout, process);
                Assert.True(fieldId == "CreditEditPortrait"
                    ? choose.Name.Contains("标识", StringComparison.Ordinal) || choose.Name.Contains("Logo", StringComparison.OrdinalIgnoreCase)
                    : choose.Name.Contains("背景", StringComparison.Ordinal) || choose.Name.Contains("Background", StringComparison.OrdinalIgnoreCase));
                choose.Patterns.Invoke.Pattern.Invoke();
                var filename = WaitFor(() => automation.GetDesktop().FindFirstDescendant(c =>
                    c.ByAutomationId("1148").And(c.ByControlType(ControlType.ComboBox)))?
                    .FindFirstDescendant(c => c.ByControlType(ControlType.Edit)), NavigationTimeout, process, "company image picker");
                filename.Patterns.Value.Pattern.SetValue(companyImage);
                var picker = filename.Parent;
                while (picker is not null && picker.ControlType != ControlType.Window) picker = picker.Parent;
                Assert.NotNull(picker);
                picker.FindFirstDescendant(c => c.ByAutomationId("1").And(c.ByControlType(ControlType.Button)))!.Patterns.Invoke.Pattern.Invoke();
                WaitFor(() => WaitForId(window, fieldId, NavigationTimeout, process).AsTextBox().Text == companyImage ? window : null,
                    NavigationTimeout, process, "selected company image");
            }
            ChooseCompanyImage("CreditEditPortrait");
            ChooseCompanyImage("CreditEditBackground");
            CompanyDialogAction("保存", "Save");
            WaitFor(() => WaitForId(window, "CreditsOverview", NavigationTimeout, process).Name.Contains("Company biography line 1", StringComparison.Ordinal)
                ? window : null, NavigationTimeout, process, "company biography refreshed");
            WaitForId(window, "CreditsExpand", NavigationTimeout, process).Patterns.Invoke.Pattern.Invoke();
            await using (var services = new ServiceCollection().AddKoukeiApplication(Path.Combine(directory.Path, KoukeiApplicationDefaults.DefaultDatabaseFileName)).BuildServiceProvider())
            {
                await using var scope = services.CreateAsyncScope();
                var savedCompany = (await scope.ServiceProvider.GetRequiredService<ICreditMetadataBus>().GetEditorAsync(
                    new(Koukei.Application.Models.CreditEntityKind.Studio, studioId), token))!;
                Assert.Equal(companyBiography.ReplaceLineEndings("\n"), savedCompany.Overview!.ReplaceLineEndings("\n"));
                Assert.Equal(1, savedCompany.Revision);
                Assert.Equal("Company with a longer display name", savedCompany.Name);
                Assert.Contains(savedCompany.Fields, field => field.Field == Koukei.Application.Models.CreditMetadataField.Overview && field.IsManual);
                var link = Assert.Single(savedCompany.Links);
                Assert.Equal("Company site", link.Label); Assert.Equal("https://example.invalid/company", link.Url);
                Assert.NotNull(savedCompany.PortraitPath);
                Assert.Equal(savedCompany.PortraitPath, savedCompany.BackgroundPath);
                Assert.StartsWith(Path.Combine(directory.Path, "Assets"), savedCompany.PortraitPath, StringComparison.OrdinalIgnoreCase);
                Assert.Equal(await File.ReadAllBytesAsync(companyImage, token), await File.ReadAllBytesAsync(savedCompany.PortraitPath, token));
                Assert.Contains(savedCompany.Fields, field => field.Field == Koukei.Application.Models.CreditMetadataField.Links && field.IsManual);
            }
            WaitForId(window, "CreditsEdit", NavigationTimeout, process).Patterns.Invoke.Pattern.Invoke();
            WaitForId(window, "CreditEditPortraitClear", NavigationTimeout, process).Patterns.Invoke.Pattern.Invoke();
            CompanyDialogAction("保存", "Save");
            await using (var services = new ServiceCollection().AddKoukeiApplication(Path.Combine(directory.Path, KoukeiApplicationDefaults.DefaultDatabaseFileName)).BuildServiceProvider())
            {
                await using var scope = services.CreateAsyncScope();
                var profile = (await scope.ServiceProvider.GetRequiredService<ICreditMetadataBus>().GetEditorAsync(
                    new(Koukei.Application.Models.CreditEntityKind.Studio, studioId), token))!;
                Assert.Null(profile.PortraitPath); Assert.NotNull(profile.BackgroundPath);
                Assert.True(File.Exists(profile.BackgroundPath)); Assert.Equal(2, profile.Revision);
                Assert.Single(profile.Links);
                var db = scope.ServiceProvider.GetRequiredService<KoukeiDbContext>();
                var remaining = Assert.Single(await db.StudioArtwork.AsNoTracking().ToListAsync(token));
                Assert.NotNull(await db.ArtworkAssets.AsNoTracking().SingleAsync(asset => asset.Id == remaining.AssetId, token));
            }
            WaitForId(window, "CreditsSections", NavigationTimeout, process).Patterns.Scroll.Pattern.SetScrollPercent(-1, 100);
            WaitForId(window, "CreditShelf_Movies", NavigationTimeout, process);
            var companySearch = WaitForId(window, "CreditsSearch", NavigationTimeout, process)
                .FindFirstDescendant(c => c.ByControlType(ControlType.Edit))!.AsTextBox();
            companySearch.Text = "Credit film 000";
            var companyWorkId = "Credit_" + movieIds[0].ToString("N");
            WaitFor(() => WaitForId(window, "CreditsStatus", NavigationTimeout, process).Name is var status &&
                (status.Contains("1 / 1", StringComparison.Ordinal) || status.Contains("1 of 1", StringComparison.Ordinal))
                ? window : null, NavigationTimeout, process, "filtered company work");
            WaitForId(window, companyWorkId, NavigationTimeout, process).Focus();
            FlaUI.Core.Input.Keyboard.Type(FlaUI.Core.WindowsAPI.VirtualKeyShort.RETURN);
            WaitForId(window, "MediaDetailPeople", NavigationTimeout, process);
            WaitForId(window, "PART_BackButton", NavigationTimeout, process).Patterns.Invoke.Pattern.Invoke();
            WaitForId(window, "PageStudioDetail", NavigationTimeout, process);
            Assert.True(WaitForId(window, "CreditsExpand", NavigationTimeout, process).Name is "收起简介" or "Show less");
            Assert.Equal("Credit film 000", WaitForId(window, "CreditsSearch", NavigationTimeout, process)
                .FindFirstDescendant(c => c.ByControlType(ControlType.Edit))!.AsTextBox().Text);
            WaitFor(() => WaitForId(window, companyWorkId, NavigationTimeout, process).Properties.HasKeyboardFocus.Value
                ? window : null, NavigationTimeout, process, "restored company work focus");
            WaitForSelectedNavigationItem(window, "NavVideoLibrary", process);
            WaitForId(window, "PART_BackButton", NavigationTimeout, process).Patterns.Invoke.Pattern.Invoke();
            credits = WaitForId(window, "MediaDetailPeople", NavigationTimeout, process);

            InvokeVisibleCredit(credits, window, process);
            WaitForId(window, "PagePersonDetail", NavigationTimeout, process);
            WaitForSelectedNavigationItem(window, "NavVideoLibrary", process);
            WaitForId(window, "CreditsEdit", NavigationTimeout, process).Patterns.Invoke.Pattern.Invoke();
            var editor = WaitForId(window, "CreditEditOverview", NavigationTimeout, process).AsTextBox();
            editor.Text = string.Join(Environment.NewLine, Enumerable.Range(1, 8).Select(index => $"Biography line {index}."));
            var save = WaitFor(() => window.FindFirstDescendant(c => c.ByControlType(ControlType.Button).And(c.ByName("保存")))
                ?? window.FindFirstDescendant(c => c.ByControlType(ControlType.Button).And(c.ByName("Save"))), NavigationTimeout, process, "save metadata");
            save.Patterns.Invoke.Pattern.Invoke();
            WaitFor(() => window.FindFirstDescendant(c => c.ByAutomationId("CreditEditOverview")) is null ? window : null, NavigationTimeout, process, "saved metadata");
            WaitFor(() => WaitForId(window, "CreditsOverview", NavigationTimeout, process).Name.Contains("Biography line 1", StringComparison.Ordinal) ? window : null, NavigationTimeout, process, "refreshed biography");
            WaitForId(window, "CreditsExpand", NavigationTimeout, process).Patterns.Invoke.Pattern.Invoke();
            WaitForId(window, "CreditsSections", NavigationTimeout, process).Patterns.Scroll.Pattern.SetScrollPercent(-1, 0);
            Capture.Element(window).ToFile(Path.Combine(diagnostics, "person-hero.png"));
            WaitForId(window, "CreditsSections", NavigationTimeout, process).Patterns.Scroll.Pattern.SetScrollPercent(-1, 100);
            var firstId = "Credit_" + movieIds[0].ToString("N");
            WaitForId(window, firstId, NavigationTimeout, process);
            var search = WaitForId(window, "CreditsSearch", NavigationTimeout, process).FindFirstDescendant(c => c.ByControlType(ControlType.Edit))!.AsTextBox()!;
            search.Text = "Credit film 000";
            WaitFor(() => window.FindFirstDescendant(c => c.ByAutomationId("CreditsLoadMore_Movies")) is not { IsOffscreen: false } ? window : null, NavigationTimeout, process, "filtered works");
            WaitForId(window, firstId, NavigationTimeout, process).Focus();
            FlaUI.Core.Input.Keyboard.Type(FlaUI.Core.WindowsAPI.VirtualKeyShort.RETURN);
            WaitForId(window, "MediaDetailPeople", NavigationTimeout, process);
            WaitForId(window, "PART_BackButton", NavigationTimeout, process).Patterns.Invoke.Pattern.Invoke();
            WaitForId(window, "PagePersonDetail", NavigationTimeout, process);
            WaitForSelectedNavigationItem(window, "NavVideoLibrary", process);
            search = WaitForId(window, "CreditsSearch", NavigationTimeout, process).FindFirstDescendant(c => c.ByControlType(ControlType.Edit))!.AsTextBox()!;
            Assert.Equal("Credit film 000", search.Text);
            Assert.True(WaitForId(window, "CreditsExpand", NavigationTimeout, process).Name is "收起简介" or "Show less");
            var scale = GetDpiForWindow(window.Properties.NativeWindowHandle.Value) / 96d;
            foreach (var width in new[] { 1280, 800, 480 })
            {
                window.Patterns.Transform.Pattern.Resize(width * scale, 800 * scale);
                Thread.Sleep(350);
                WaitForId(window, "CreditsSections", NavigationTimeout, process).Patterns.Scroll.Pattern.SetScrollPercent(-1, 100);
                var bounds = WaitForId(window, "CreditsSearch", NavigationTimeout, process).BoundingRectangle;
                Assert.True(bounds.Width > 0 && bounds.Right <= window.BoundingRectangle.Right);
                var filter = WaitForId(window, "CreditsFilter", NavigationTimeout, process);
                Assert.False(filter.IsOffscreen);
                Assert.True(filter.BoundingRectangle.Right <= window.BoundingRectangle.Right);
                window.Focus();
                Capture.Element(window).ToFile(Path.Combine(diagnostics, $"person-{width}.png"));
            }
            window.Patterns.Transform.Pattern.Resize(1280 * scale, 800 * scale);
            search.Text = string.Empty;
            Thread.Sleep(450);
            WaitForId(window, "CreditsSections", NavigationTimeout, process).Patterns.Scroll.Pattern.SetScrollPercent(-1, 100);
            var more = WaitForId(window, "CreditsLoadMore_Movies", NavigationTimeout, process);
            WaitFor(() => !more.IsOffscreen && more.IsEnabled ? more : null, NavigationTimeout, process, "next work page");
            more.Patterns.Invoke.Pattern.Invoke();
            var cards = WaitForId(window, "CreditShelf_Movies", NavigationTimeout, process);
            WaitFor(() => WaitForId(window, "CreditsStatus", NavigationTimeout, process).Name.Contains("75 / 75", StringComparison.Ordinal)
                || WaitForId(window, "CreditsStatus", NavigationTimeout, process).Name.Contains("75 of 75", StringComparison.Ordinal) ? cards : null,
                NavigationTimeout, process, "both work pages");
            cards.Patterns.Scroll.Pattern.SetScrollPercent(100, -1);
            var lastId = "Credit_" + movieIds[^1].ToString("N");
            var last = WaitForId(window, lastId, NavigationTimeout, process);
            WaitFor(() => !last.IsOffscreen ? last : null, NavigationTimeout, process, "last work");
            WaitForId(window, "CreditsRefresh", NavigationTimeout, process).Patterns.Invoke.Pattern.Invoke();
            Thread.Sleep(350);
            WaitFor(() => WaitForId(window, "CreditsRefresh", NavigationTimeout, process).IsEnabled ? window : null, NavigationTimeout, process, "refreshed works");
            last = WaitForId(window, lastId, NavigationTimeout, process);
            WaitFor(() => !last.IsOffscreen ? last : null, NavigationTimeout, process, "scroll position after refresh");
            last.Patterns.Invoke.Pattern.Invoke();
            WaitForId(window, "MediaDetailPeople", NavigationTimeout, process);
            WaitForId(window, "PART_BackButton", NavigationTimeout, process).Patterns.Invoke.Pattern.Invoke();
            WaitForId(window, "PagePersonDetail", NavigationTimeout, process);
            last = WaitForId(window, lastId, NavigationTimeout, process);
            WaitFor(() => !last.IsOffscreen ? last : null, NavigationTimeout, process, "restored work scroll position");
            WaitFor(() => WaitForId(window, lastId, NavigationTimeout, process).Properties.HasKeyboardFocus.Value
                ? window : null, NavigationTimeout, process, "restored person work focus");
            WaitForId(window, "PART_BackButton", NavigationTimeout, process).Patterns.Invoke.Pattern.Invoke();
            WaitForId(window, "MediaDetailPeople", NavigationTimeout, process);
            WaitForSelectedNavigationItem(window, "NavVideoLibrary", process);
        }
        catch (Exception error)
        {
            File.WriteAllText(Path.Combine(diagnostics, "error.txt"), error.ToString());
            if (window is not null)
            {
                OwnedWindowCapture.Save(window, Path.Combine(diagnostics, "failure.png"));
                File.WriteAllLines(Path.Combine(diagnostics, "tree.txt"), window.FindAllDescendants().Select(element => $"{ReadAutomationValue(() => element.ControlType.ToString())} | {ReadAutomationValue(() => element.AutomationId)} | {ReadAutomationValue(() => element.Name)} | {ReadAutomationValue(() => element.BoundingRectangle.ToString())}"));
            }
            throw;
        }
        finally { StopProcess(process); }
    }
}
