using System.Diagnostics;
using FlaUI.Core;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.UIA3;
using Koukei.Application;
using Koukei.Application.Services;
using Koukei.Data;
using Koukei.Data.Entities;
using Koukei.Data.Entities.Video.Movie;
using Koukei.UI.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Koukei.UI.Tests;

public sealed partial class NavigationSmokeTests
{
    [Fact]
    public async Task Real_video_parts_play_switch_and_persist_resume_in_the_selected_version()
    {
        var token = TestContext.Current.CancellationToken;
        using var directory = new TempDirectory("version-playback-desktop");
        var database = Path.Combine(directory.Path, KoukeiApplicationDefaults.DefaultDatabaseFileName);
        var files = Enumerable.Range(0, 3).Select(index =>
        {
            var folder = Path.Combine(directory.Path, $"part-{index}"); Directory.CreateDirectory(folder);
            return new MediaFile { Path = VideoPreviewFixture.Create(folder, 300),
                MediaStreams = [new VideoStreamInfo { StreamIndex = 0, Width = 96, Height = 64, Duration = 30, Codec = "rawvideo" }] };
        }).ToArray();
        var primary = new MediaVersion { Name = "Primary two parts", IsDefault = true,
            Parts = [new() { FileId = files[0].Id, SortOrder = 0 }, new() { FileId = files[1].Id, SortOrder = 1 }] };
        var alternate = MediaVersion.ForFile(files[2].Id, false); alternate.Name = "Alternate edition";
        var movie = new Movie { Name = "Real version playback", Versions = [primary, alternate] };
        await using var services = new ServiceCollection().AddKoukeiApplication(database).BuildServiceProvider();
        await using (var scope = services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<IKoukeiDataGateway>().EnsureReadyAsync(token);
            var db = scope.ServiceProvider.GetRequiredService<KoukeiDbContext>();
            db.AddRange(files); db.Add(movie); await db.SaveChangesAsync(token);
        }
        using var dpi = new PerMonitorDpiScope();
        var diagnostics = Path.Combine(RepositoryPaths.Root, "TestResults", "version-playback-desktop");
        Directory.CreateDirectory(diagnostics);
        var executable = RepositoryPaths.GetUiExecutablePath();
        var start = new ProcessStartInfo(executable) { WorkingDirectory = Path.GetDirectoryName(executable)!, UseShellExecute = false };
        start.Environment["KOUKEI_USER_DATA_HOME"] = directory.Path;
        start.Environment["KOUKEI_UI_STARTUP_DIAGNOSTICS"] = Path.Combine(diagnostics, "startup.log");
        using var process = Process.Start(start)!;
        using var application = FlaUI.Core.Application.Attach(process.Id);
        using var automation = new UIA3Automation();
        Window? main = null;
        var clockSamples = new List<string>();
        try
        {
            main = WaitFor(() => application.GetMainWindow(automation, TimeSpan.FromMilliseconds(100)), StartupTimeout, process, "version main window");
            WaitForId(main, "PageHome", StartupTimeout, process);
            NavigateToPosterCategory(main, "NavVideoMovie", process);
            var posters = WaitForId(main, "CinematicMediaPosterGrid", NavigationTimeout, process);
            WaitFor(() => posters.FindFirstDescendant(c => c.ByControlType(ControlType.ListItem)), NavigationTimeout, process, "version movie card")
                .Patterns.Invoke.Pattern.Invoke();
            WaitForId(main, "MediaDetailPlay", NavigationTimeout, process).Patterns.Invoke.Pattern.Invoke();
            Window Player() => WaitFor(() => application.GetAllTopLevelWindows(automation)
                .SelectMany(root => root.FindAllDescendants(c => c.ByControlType(ControlType.Window)).Prepend(root))
                .FirstOrDefault(window => window.Properties.Name.ValueOrDefault == movie.Name &&
                    window.FindFirstDescendant(c => c.ByAutomationId("RootPanel")) is not null)?.AsWindow(),
                StartupTimeout, process, "video player");
            void WaitForClock(Window player) => WaitFor(() =>
            {
                var clock = player.FindFirstDescendant(c => c.ByAutomationId("PlaybackSeekBar"));
                if (clock is null) return null;
                clock.Focus();
                var value = clock.Patterns.RangeValue.Pattern.Value.Value;
                var sample = $"{player.Properties.NativeWindowHandle.ValueOrDefault}: {value:F1}/{clock.Patterns.RangeValue.Pattern.Maximum.Value:F1}";
                if (clockSamples.LastOrDefault() != sample) clockSamples.Add(sample);
                return value >= 6 ? clock : null;
            }, NavigationTimeout, process, "decoded video advances past six seconds");
            UserMediaVersionState? State(Guid id)
            {
                using var scope = services.CreateScope();
                return scope.ServiceProvider.GetRequiredService<KoukeiDbContext>().UserMediaVersionStates.AsNoTracking().SingleOrDefault(value => value.VersionId == id);
            }
            var player = Player();
            var scale = GetDpiForWindow(player.Properties.NativeWindowHandle.Value) / 96d;
            player.Patterns.Transform.Pattern.Resize(1000 * scale, 700 * scale);
            player.Focus();
            WaitForClock(player);
            OwnedWindowCapture.Save(player, Path.Combine(diagnostics, "first-part.png"));
            var next = player.FindFirstDescendant(c => c.ByAutomationId("NextButton"));
            if (next is null)
            {
                WaitForId(player, "PlayerMoreButton", NavigationTimeout, process).Patterns.Invoke.Pattern.Invoke();
                next = WaitFor(() => automation.GetDesktop().FindFirstDescendant(c => c.ByAutomationId("MoreNextItem").And(c.ByProcessId(process.Id))),
                    NavigationTimeout, process, "compact player next command");
            }
            Assert.True(next.IsEnabled);
            next.Patterns.Invoke.Pattern.Invoke();
            var secondPart = primary.Parts.Single(part => part.SortOrder == 1);
            WaitFor(() => State(primary.Id) is { } state && state.PartId == secondPart.Id ? state : null,
                NavigationTimeout, process, "second part identity recorded");
            WaitForClock(player);
            OwnedWindowCapture.Save(player, Path.Combine(diagnostics, "second-part.png"));
            player.Patterns.Window.Pattern.Close();
            var saved = WaitFor(() => State(primary.Id) is { PlaybackPositionTicks: > 0 } state && state.PartId == secondPart.Id ? state : null,
                NavigationTimeout, process, "second part resume persisted");
            Assert.Null(State(alternate.Id));
            WaitForId(main, "MediaDetailPlay", NavigationTimeout, process).Patterns.Invoke.Pattern.Invoke();
            player = Player(); WaitForClock(player);
            Assert.Equal(secondPart.Id, State(primary.Id)!.PartId);
            Assert.True(WaitForId(player, "PlaybackSeekBar", NavigationTimeout, process).Patterns.RangeValue.Pattern.Value.Value >=
                TimeSpan.FromTicks(saved.PlaybackPositionTicks!.Value).TotalSeconds - 1);
            OwnedWindowCapture.Save(player, Path.Combine(diagnostics, "resumed-second-part.png"));
            player.Patterns.Window.Pattern.Close();
            Assert.True(saved.PlaybackPositionTicks > 0);

            void SelectVersion(string name)
            {
                WaitForId(main, "MediaVersionSelectorButton", NavigationTimeout, process).Patterns.Invoke.Pattern.Invoke();
                var option = WaitFor(() => automation.GetDesktop()
                    .FindAllDescendants(c => c.ByControlType(ControlType.ListItem).And(c.ByProcessId(process.Id)))
                    .FirstOrDefault(element => element.Properties.Name.ValueOrDefault?.Contains(name, StringComparison.Ordinal) == true),
                    NavigationTimeout, process, "version option " + name);
                option.Patterns.Invoke.Pattern.Invoke();
                WaitFor(() => main.FindFirstDescendant(c => c.ByAutomationId("MediaVersionSelectorButton")) is { } button &&
                    button.Name.Contains(name, StringComparison.Ordinal) ? button : null,
                    NavigationTimeout, process, "selected version " + name);
            }
            SelectVersion(alternate.Name!);
            WaitForId(main, "MediaDetailPlay", NavigationTimeout, process).Patterns.Invoke.Pattern.Invoke();
            player = Player(); WaitForClock(player);
            Assert.Equal(alternate.Parts.Single().Id, State(alternate.Id)!.PartId);
            Assert.Equal(secondPart.Id, State(primary.Id)!.PartId);
            player.Patterns.Window.Pattern.Close();
            var alternateSaved = WaitFor(() => State(alternate.Id) is { PlaybackPositionTicks: > 0 } state ? state : null,
                NavigationTimeout, process, "alternate resume persisted");

            SelectVersion(primary.Name!);
            var members = WaitForId(main, "MediaDetailEpisodeList", NavigationTimeout, process);
            var firstMember = WaitFor(() => members.FindFirstDescendant(c => c.ByControlType(ControlType.ListItem)),
                NavigationTimeout, process, "explicit first part");
            firstMember.Patterns.ScrollItem.Pattern.ScrollIntoView();
            WaitForId(firstMember, "MemberPlay", NavigationTimeout, process).Patterns.Invoke.Pattern.Invoke();
            player = Player();
            var firstPart = primary.Parts.Single(part => part.SortOrder == 0);
            WaitFor(() => State(primary.Id) is { } state && state.PartId == firstPart.Id ? state : null,
                NavigationTimeout, process, "explicit first part overrides resume selection");
            var seek = WaitForId(player, "PlaybackSeekBar", NavigationTimeout, process);
            WaitFor(() => seek.IsEnabled ? seek : null, NavigationTimeout, process, "seek ready");
            alternateSaved = State(alternate.Id)!;
            seek.Patterns.RangeValue.Pattern.SetValue(29);
            WaitFor(() => State(primary.Id) is { } state && state.PartId == secondPart.Id ? state : null,
                NavigationTimeout, process, "end of first part automatically advances to second part");
            player = Player();
            WaitForClock(player);
            Assert.Equal(alternateSaved.PlaybackPositionTicks, State(alternate.Id)!.PlaybackPositionTicks);
            Assert.Equal(alternateSaved.PlayCount, State(alternate.Id)!.PlayCount);
            Assert.Equal(alternateSaved.PartId, State(alternate.Id)!.PartId);
            player.Patterns.Window.Pattern.Close();
        }
        catch
        {
            try
            {
                File.WriteAllLines(Path.Combine(diagnostics, "failure-clock.txt"), clockSamples);
                File.WriteAllText(Path.Combine(diagnostics, "failure-tree.txt"), string.Join("\n", application.GetAllTopLevelWindows(automation)
                    .SelectMany(window => window.FindAllDescendants().Prepend(window))
                    .Select(element => $"{element.Properties.AutomationId.ValueOrDefault} | {element.Properties.Name.ValueOrDefault}")));
            }
            catch { /* Diagnostics must not replace the original playback failure. */ }
            throw;
        }
        finally { StopProcess(process); }
    }
}
