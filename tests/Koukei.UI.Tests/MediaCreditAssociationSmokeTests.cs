using System.Diagnostics;
using System.Runtime.InteropServices;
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
    private static void InvokeVisibleCredit(AutomationElement credits, Window window, Process process)
    {
        WaitFor(() =>
        {
            // Navigation and asynchronous credit refresh can retire both the shelf
            // peer and its containers. Reacquire rather than retry a retired peer.
            var person = window.FindFirstDescendant(c => c.ByAutomationId("MediaDetailPeople"))
                ?.FindFirstDescendant(c => c.ByControlType(ControlType.ListItem));
            if (person is null) return null;
            if (person.Patterns.ScrollItem.IsSupported) person.Patterns.ScrollItem.Pattern.ScrollIntoView();
            if (person.BoundingRectangle.Width <= 0 || person.IsOffscreen) return null;
            person.Patterns.Invoke.Pattern.Invoke();
            return window;
        }, NavigationTimeout, process, "visible person credit invocation");
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task Credit_association_drafts_save_cancel_and_open_from_person_works(int themeIndex)
    {
        var token = TestContext.Current.CancellationToken;
        using var directory = new TempDirectory("association-smoke");
        var path = Path.Combine(directory.Path, KoukeiApplicationDefaults.DefaultDatabaseFileName);
        var movieId = Guid.NewGuid(); var personId = Guid.NewGuid(); var albumId = Guid.NewGuid();
        await using var services = new ServiceCollection().AddKoukeiApplication(path).BuildServiceProvider();
        await using (var scope = services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<IKoukeiDataGateway>().EnsureReadyAsync(token);
            var db = scope.ServiceProvider.GetRequiredService<KoukeiDbContext>();
            var person = new Person { Id = personId, Name = "Featured person" };
            var movie = new Movie { Id = movieId, Name = "Credit film", ProductionYear = 2024 };
            movie.RelatedPeople.Add(new() { Person = person, Role = RoleKind.Actor });
            db.Add(movie);
            var album = new Koukei.Data.Entities.Audio.Music.MusicAlbum { Id = albumId, Name = "Credit album" };
            album.RelatedPeople.Add(new() { Person = person, Role = RoleKind.AlbumArtist }); db.Add(album);
            db.AddRange(Enumerable.Range(0, 75).Select(i => new Person { Name = $"Orphan {i:000}" }));
            await db.SaveChangesAsync(token);
        }
        using var dpiScope = new PerMonitorDpiScope();
        var diagnostics = Path.Combine(RepositoryPaths.Root, "TestResults", "credit-associations", "theme-" + themeIndex);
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
            window = WaitFor(() => application.GetMainWindow(automation, TimeSpan.FromMilliseconds(100)), StartupTimeout, process, "association window");
            WaitForId(window, "PageHome", StartupTimeout, process);
            SelectNavigationItem(window, "NavSettings", process);
            WaitForId(window, "ThemeSelector", NavigationTimeout, process).AsComboBox().Select(themeIndex);
            NavigateToPosterCategory(window, "NavVideoMovie", process);
            var posters = WaitForId(window, "CinematicMediaPosterGrid", NavigationTimeout, process);
            WaitFor(() => posters.FindFirstDescendant(c => c.ByControlType(ControlType.ListItem)), NavigationTimeout, process, "movie").Patterns.Invoke.Pattern.Invoke();
            void Invoke(string id) => WaitForId(window, id, NavigationTimeout, process).Patterns.Invoke.Pattern.Invoke();
            void DialogButton(string chinese, string english)
            {
                var button = WaitFor(() => window.FindFirstDescendant(c => c.ByControlType(ControlType.Button).And(c.ByName(chinese)))
                    ?? window.FindFirstDescendant(c => c.ByControlType(ControlType.Button).And(c.ByName(english))), NavigationTimeout, process, english);
                button.Patterns.Invoke.Pattern.Invoke();
            }
            void AwaitClosed() => WaitFor(() => window.FindFirstDescendant(c => c.ByAutomationId("CreditAssociationDialog")) is null ? window : null, NavigationTimeout, process, "closed editor");
            void NewDraft()
            {
                Invoke("AssociationAddPerson"); Invoke("AssociationNew");
                WaitForId(window, "AssociationNewName", NavigationTimeout, process).AsTextBox().Text = "Featured person";
                Invoke("AssociationCreateDraft");
                var people = WaitForId(window, "AssociationPeople", NavigationTimeout, process);
                WaitFor(() => people.FindAllDescendants(c => c.ByControlType(ControlType.ListItem))
                    .LastOrDefault(x => !x.IsOffscreen && x.FindFirstDescendant(c => c.ByAutomationId("AssociationRole")) is { IsOffscreen: false }), NavigationTimeout, process, "new person fields");
            }
            Invoke("ManagePeopleButton");
            WaitForId(window, "AssociationPerson_" + personId.ToString("N"), NavigationTimeout, process);
            NewDraft(); DialogButton("取消", "Cancel"); AwaitClosed();
            await using (var scope = services.CreateAsyncScope())
                Assert.Equal(1, await scope.ServiceProvider.GetRequiredService<KoukeiDbContext>().People.CountAsync(x => x.Name == "Featured person", token));
            Invoke("ManagePeopleButton"); NewDraft();
            var scale = GetDpiForWindow(window.Properties.NativeWindowHandle.Value) / 96d;
            foreach (var width in new[] { 1280, 800, 480 })
            {
                window.Patterns.Transform.Pattern.Resize(width * scale, 800 * scale); Thread.Sleep(350);
                var button = WaitForId(window, "AssociationAddPerson", NavigationTimeout, process);
                Assert.False(button.IsOffscreen); Assert.True(button.BoundingRectangle.Right <= window.BoundingRectangle.Right);
                Capture.Element(window).ToFile(Path.Combine(diagnostics, $"editor-{width}.png"));
            }
            DialogButton("保存", "Save"); AwaitClosed();
            await using (var scope = services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<KoukeiDbContext>();
                Assert.Equal(2, await db.People.CountAsync(x => x.Name == "Featured person", token));
                Assert.Equal(2, await db.ItemPeople.CountAsync(x => x.ItemId == movieId, token));
            }
            window.Patterns.Transform.Pattern.Resize(1280 * scale, 800 * scale);
            Invoke("ManagePeopleButton"); Invoke("AssociationAddPerson");
            var candidates = WaitForId(window, "AssociationCandidates", NavigationTimeout, process);
            WaitFor(() => WaitForId(window, "AssociationMore", NavigationTimeout, process).IsEnabled ? candidates : null, NavigationTimeout, process, "candidate page");
            Invoke("AssociationMore"); Thread.Sleep(300);
            candidates.Patterns.Scroll.Pattern.SetScrollPercent(-1, 100);
            var orphan = WaitFor(() => candidates.FindAllDescendants(c => c.ByControlType(ControlType.ListItem))
                .LastOrDefault(x => !x.IsOffscreen), NavigationTimeout, process, "last candidate");
            orphan.Patterns.SelectionItem.Pattern.Select(); Invoke("AssociationSelect");
            DialogButton("保存", "Save"); AwaitClosed();
            await using (var scope = services.CreateAsyncScope())
                Assert.Equal(3, await scope.ServiceProvider.GetRequiredService<KoukeiDbContext>().ItemPeople.CountAsync(x => x.ItemId == movieId, token));
            var credits = WaitForId(window, "MediaDetailPeople", NavigationTimeout, process);
            InvokeVisibleCredit(credits, window, process);
            WaitForId(window, "PagePersonDetail", NavigationTimeout, process);
            WaitForId(window, "CreditsSections", NavigationTimeout, process).Patterns.Scroll.Pattern.SetScrollPercent(-1, 100);
            var search = WaitForId(window, "CreditsSearch", NavigationTimeout, process).FindFirstDescendant(c => c.ByControlType(ControlType.Edit))!.AsTextBox();
            search.Text = "Credit film";
            WaitFor(() => WaitForId(window, "CreditsStatus", NavigationTimeout, process).Name is var status &&
                (status.Contains("1 / 1", StringComparison.Ordinal) || status.Contains("1 of 1", StringComparison.Ordinal)) ? window : null,
                NavigationTimeout, process, "completed work search");
            Invoke("CreditWorkPeopleMenu"); Invoke("CreditWorkEditPeople");
            WaitForId(window, "AssociationPerson_" + personId.ToString("N"), NavigationTimeout, process);
            DialogButton("保存", "Save"); AwaitClosed();
            WaitForSelectedNavigationItem(window, "NavVideoLibrary", process);
            Assert.Equal("Credit film", WaitForId(window, "CreditsSearch", NavigationTimeout, process).FindFirstDescendant(c => c.ByControlType(ControlType.Edit))!.AsTextBox().Text);
            Invoke("PART_BackButton"); WaitForId(window, "MediaDetailPeople", NavigationTimeout, process);
            Assert.Null(window.FindFirstDescendant(c => c.ByAutomationId("NavPeople")));
            credits = WaitForId(window, "MediaDetailPeople", NavigationTimeout, process);
            InvokeVisibleCredit(credits, window, process);
            WaitForId(window, "PagePersonDetail", NavigationTimeout, process);
            search = WaitForId(window, "CreditsSearch", NavigationTimeout, process).FindFirstDescendant(c => c.ByControlType(ControlType.Edit))!.AsTextBox();
            search.Text = string.Empty; Thread.Sleep(350);
            WaitForId(window, "CreditsSections", NavigationTimeout, process).Patterns.Scroll.Pattern.SetScrollPercent(-1, 100);
            Invoke("Credit_" + albumId.ToString("N"));
            WaitForId(window, "AlbumDetailTitle", NavigationTimeout, process);
            Invoke("SectionManagePeople");
            WaitForId(window, "AssociationCreditedAs", NavigationTimeout, process).AsTextBox().Text = "Stage credit";
            var albumRole = WaitForId(window, "AssociationRoleName", NavigationTimeout, process);
            window.Focus(); albumRole.Focus();
            // Choose a deterministic input language for this temporary app window;
            // otherwise an IME may consume Space to commit Latin composition.
            var keyboardLayout = LoadKeyboardLayout("00000409", 0);
            Assert.NotEqual(IntPtr.Zero, keyboardLayout);
            SendMessage(window.Properties.NativeWindowHandle.Value, 0x0050, IntPtr.Zero, keyboardLayout);
            WaitFor(() => albumRole.Properties.HasKeyboardFocus.Value ? albumRole : null, NavigationTimeout, process, "role keyboard focus");
            var typed = "";
            foreach (var character in "Keyboard credit")
            {
                if (character == ' ') FlaUI.Core.Input.Keyboard.Type(FlaUI.Core.WindowsAPI.VirtualKeyShort.SPACE);
                else FlaUI.Core.Input.Keyboard.Type(character);
                typed += character;
                WaitFor(() => albumRole.AsTextBox().Text == typed ? albumRole : null, NavigationTimeout, process, "processed keyboard input: " + typed);
            }
            DialogButton("保存", "Save"); AwaitClosed();
            WaitForId(window, "SectionPeople", NavigationTimeout, process);
            await using (var scope = services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<KoukeiDbContext>();
                Assert.Equal("Keyboard credit", (await db.ItemPeople.SingleAsync(x => x.ItemId == albumId, token)).RoleName);
                Assert.Equal("Stage credit", (await db.ItemPeople.SingleAsync(x => x.ItemId == albumId, token)).CreditedAs);
                Assert.Equal(2, await db.MediaMetadataFieldLocks.CountAsync(x => x.ItemId == albumId &&
                    (x.Field == MetadataField.People || x.Field == MetadataField.Artist), token));
            }
        }
        catch (Exception error)
        {
            File.WriteAllText(Path.Combine(diagnostics, "error.txt"), error.ToString());
            if (window is not null && !process.HasExited)
            {
                OwnedWindowCapture.Save(window, Path.Combine(diagnostics, "failure.png"));
                File.WriteAllLines(Path.Combine(diagnostics, "tree.txt"), window.FindAllDescendants().Select(element => $"{ReadAutomationValue(() => element.ControlType.ToString())} | {ReadAutomationValue(() => element.AutomationId)} | {ReadAutomationValue(() => element.Name)} | {ReadAutomationValue(() => element.BoundingRectangle.ToString())}"));
            }
            throw;
        }
        finally { StopProcess(process); }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr LoadKeyboardLayout(string layout, uint flags);

    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern IntPtr SendMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);
}
