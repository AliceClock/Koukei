using System.Diagnostics;
using System.Text;
using FlaUI.Core;
using FlaUI.Core.Definitions;
using FlaUI.UIA3;
using Koukei.Application;
using Koukei.Application.Services;
using Koukei.Data;
using Koukei.Data.Entities;
using Koukei.Data.Entities.Audio.AudioBook;
using Koukei.UI.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Koukei.UI.Tests;

public sealed partial class NavigationSmokeTests
{
    [Fact]
    public async Task Real_audiobook_parts_advance_resume_and_keep_alternate_version_progress_separate()
    {
        var token = TestContext.Current.CancellationToken;
        using var directory = new TempDirectory("audio-version-desktop");
        var files = Enumerable.Range(0, 3).Select(index =>
        {
            // Thirty seconds of silent PCM: real decoding without producing audible test sound.
            var path = Path.Combine(directory.Path, $"part-{index}.wav");
            const int dataSize = 30 * 8000 * 2;
            using (var writer = new BinaryWriter(File.Create(path), Encoding.ASCII))
            {
                writer.Write(Encoding.ASCII.GetBytes("RIFF")); writer.Write(36 + dataSize);
                writer.Write(Encoding.ASCII.GetBytes("WAVEfmt ")); writer.Write(16);
                writer.Write((short)1); writer.Write((short)1); writer.Write(8000); writer.Write(16000);
                writer.Write((short)2); writer.Write((short)16);
                writer.Write(Encoding.ASCII.GetBytes("data")); writer.Write(dataSize);
                writer.Write(new byte[dataSize]);
            }
            var transcript = Path.Combine(directory.Path, $"transcript-{index}.lrc");
            File.WriteAllText(transcript, $"[00:00.00]Part {index} transcript\n", Encoding.UTF8);
            return new MediaFile { Path = path, FileSize = new FileInfo(path).Length,
                MediaStreams = [new AudioStreamInfo { StreamIndex = 0, Duration = 30, Codec = "pcm_s16le", Channels = 1, SampleRate = 8000 }],
                AttachmentLinks = [new FileAttachment { Role = Koukei.Data.Enums.MediaFileRole.Lyrics,
                    AttachmentFile = new MediaFile { Path = transcript, FileSize = new FileInfo(transcript).Length } }] };
        }).ToArray();
        var primary = new MediaVersion { Name = "Two audio parts", IsDefault = true,
            Parts = [new() { FileId = files[0].Id, SortOrder = 0 }, new() { FileId = files[1].Id, SortOrder = 1 }] };
        var alternate = MediaVersion.ForFile(files[2].Id, false); alternate.Name = "Alternate recording";
        var author = new ItemPerson { Person = new() { Name = "Local author" }, Role = Koukei.Data.Enums.RoleKind.Author, CreditedAs = "Local pen name" };
        var book = new AudioBook { Name = "Real audiobook version playback", Overview = "Curated synopsis", Versions = [primary, alternate],
            OrganizationStatus = Koukei.Data.Enums.MediaOrganizationStatus.UserResolved,
            RelatedPeople = [author], MetadataFieldLocks = [new() { Field = Koukei.Data.Enums.MetadataField.People }, new() { Field = Koukei.Data.Enums.MetadataField.Overview }] };
        files[0].FileSize = 1; // Stale physical facts must be replaced without changing curated metadata.
        await using var services = new ServiceCollection().AddKoukeiApplication(Path.Combine(directory.Path, KoukeiApplicationDefaults.DefaultDatabaseFileName)).BuildServiceProvider();
        await using (var scope = services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<IKoukeiDataGateway>().EnsureReadyAsync(token);
            var db = scope.ServiceProvider.GetRequiredService<KoukeiDbContext>();
            db.AddRange(files); db.Add(book); await db.SaveChangesAsync(token);
        }
        using var dpi = new PerMonitorDpiScope();
        var diagnostics = Path.Combine(RepositoryPaths.Root, "TestResults", "audio-version-desktop");
        Directory.CreateDirectory(diagnostics);
        var executable = RepositoryPaths.GetUiExecutablePath();
        var start = new ProcessStartInfo(executable) { WorkingDirectory = Path.GetDirectoryName(executable)!, UseShellExecute = false };
        start.Environment["KOUKEI_USER_DATA_HOME"] = directory.Path;
        start.Environment["KOUKEI_UI_STARTUP_DIAGNOSTICS"] = Path.Combine(diagnostics, "startup.log");
        using var process = Process.Start(start)!;
        using var application = FlaUI.Core.Application.Attach(process.Id);
        using var automation = new UIA3Automation();
        UserMediaVersionState? State(Guid version)
        {
            using var scope = services.CreateScope();
            return scope.ServiceProvider.GetRequiredService<KoukeiDbContext>().UserMediaVersionStates.AsNoTracking()
                .SingleOrDefault(state => state.VersionId == version);
        }
        try
        {
            var main = WaitFor(() => application.GetMainWindow(automation, TimeSpan.FromMilliseconds(100)), StartupTimeout, process, "audio main window");
            WaitForId(main, "PageHome", StartupTimeout, process);
            NavigateToStandardCategory(main, "NavAudioBook", "PageAudioLibrary", process);
            var refreshGrid = WaitForId(main, "MediaLibraryGrid", NavigationTimeout, process);
            WaitFor(() => refreshGrid.FindFirstDescendant(c => c.ByControlType(ControlType.ListItem)), NavigationTimeout, process, "refresh audiobook card")
                .Patterns.SelectionItem.Pattern.Select();
            WaitForId(main, "RefreshSelectedMetadataButton", NavigationTimeout, process).Patterns.Invoke.Pattern.Invoke();
            WaitFor(() =>
            {
                using var verification = services.CreateScope();
                var observed = verification.ServiceProvider.GetRequiredService<KoukeiDbContext>().MediaFiles.AsNoTracking().Single(file => file.Id == files[0].Id);
                return observed.LastProbeAt is not null && observed.FileSize == new FileInfo(files[0].Path).Length ? observed : null;
            }, NavigationTimeout, process, "real WAV file facts refreshed");
            using (var verification = services.CreateScope())
            {
                var persisted = verification.ServiceProvider.GetRequiredService<KoukeiDbContext>();
                var savedBook = persisted.MediaItems.AsNoTracking().Single(item => item.Id == book.Id);
                Assert.Equal(book.Name, savedBook.Name); Assert.Equal(book.Overview, savedBook.Overview);
                Assert.Equal(book.IdentificationStatus, savedBook.IdentificationStatus);
                Assert.Equal(book.OrganizationStatus, savedBook.OrganizationStatus);
                var savedAuthor = persisted.ItemPeople.AsNoTracking().Single(credit => credit.ItemId == book.Id);
                Assert.Equal(author.CreditId, savedAuthor.CreditId); Assert.Equal(author.CreditedAs, savedAuthor.CreditedAs);
                Assert.Equal(Koukei.Data.Enums.RoleKind.Author, savedAuthor.Role);
                Assert.Equal(2, persisted.Set<MediaMetadataFieldLock>().Count(field => field.ItemId == book.Id));
                Assert.Equal(3, persisted.VersionParts.Count(part => part.Version.ItemId == book.Id));
                Assert.Equal(3, persisted.FileAttachments.Count());
            }
            void PlayBook()
            {
                var grid = WaitForId(main, "MediaLibraryGrid", NavigationTimeout, process);
                var card = WaitFor(() => grid.FindFirstDescendant(c => c.ByControlType(ControlType.ListItem)), NavigationTimeout, process, "audiobook card");
                main.Focus(); card.Patterns.SelectionItem.Pattern.Select(); card.Focus();
                var play = card.FindFirstDescendant(c => c.ByControlType(ControlType.Button).And(c.ByName("播放")))
                    ?? card.FindFirstDescendant(c => c.ByControlType(ControlType.Button).And(c.ByName("Play")));
                Assert.NotNull(play);
                play.Patterns.Invoke.Pattern.Invoke();
            }
            double Clock(double minimum) => WaitFor(() =>
            {
                var clock = main.FindFirstDescendant(c => c.ByAutomationId("CompactAudioSeekBar"));
                return clock is not null && clock.Patterns.RangeValue.Pattern.Value.Value >= minimum ? clock : null;
            }, NavigationTimeout, process, "decoded audio clock advances").Patterns.RangeValue.Pattern.Value.Value;
            void CheckTranscript(int part)
            {
                WaitForId(main, "AudioNowPlayingButton", NavigationTimeout, process).Patterns.Invoke.Pattern.Invoke();
                var lyrics = WaitForId(main, "LyricsList", NavigationTimeout, process);
                WaitFor(() => lyrics.FindAllDescendants().FirstOrDefault(element =>
                    element.Properties.Name.ValueOrDefault?.Contains($"Part {part} transcript", StringComparison.Ordinal) == true),
                    NavigationTimeout, process, "current part transcript");
                WaitForId(main, "BackButton", NavigationTimeout, process).Patterns.Invoke.Pattern.Invoke();
                WaitForId(main, "LibraryCategoryTabs", NavigationTimeout, process);
            }
            var first = primary.Parts.Single(part => part.SortOrder == 0);
            var second = primary.Parts.Single(part => part.SortOrder == 1);
            PlayBook(); Clock(6);
            Assert.Equal(first.Id, State(primary.Id)!.PartId);
            CheckTranscript(0);
            WaitForId(main, "CompactNextButton", NavigationTimeout, process).Patterns.Invoke.Pattern.Invoke();
            WaitFor(() => State(primary.Id) is { } state && state.PartId == second.Id ? state : null, NavigationTimeout, process, "audio second part");
            Clock(6);
            WaitForId(main, "AudioCloseButton", NavigationTimeout, process).Patterns.Invoke.Pattern.Invoke();
            var saved = WaitFor(() => State(primary.Id) is { PlaybackPositionTicks: > 0 } state ? state : null,
                NavigationTimeout, process, "audio resume saved");
            Assert.Equal(second.Id, saved.PartId); Assert.Null(State(alternate.Id));
            PlayBook();
            WaitFor(() => State(primary.Id) is { } state && state.PartId == second.Id && state.PlayCount > saved.PlayCount ? state : null,
                NavigationTimeout, process, "resumed second part activated");
            Clock(Math.Max(6, TimeSpan.FromTicks(saved.PlaybackPositionTicks!.Value).TotalSeconds - 1));
            Assert.Equal(second.Id, State(primary.Id)!.PartId);
            CheckTranscript(1);
            WaitFor(() => WaitForId(main, "CompactPreviousButton", NavigationTimeout, process) is { IsEnabled: true } previous ? previous : null,
                NavigationTimeout, process, "audio previous enabled").Patterns.Invoke.Pattern.Invoke();
            WaitFor(() => State(primary.Id) is { } state && state.PartId == first.Id ? state : null, NavigationTimeout, process, "audio previous part");
            var seek = WaitForId(main, "CompactAudioSeekBar", NavigationTimeout, process);
            WaitFor(() => seek.IsEnabled ? seek : null, NavigationTimeout, process, "audio seek ready");
            seek.Patterns.RangeValue.Pattern.SetValue(29);
            WaitFor(() => State(primary.Id) is { } state && state.PartId == second.Id ? state : null, NavigationTimeout, process, "audio EOF advances part");
            Clock(6); Assert.Null(State(alternate.Id));
            WaitForId(main, "AudioCloseButton", NavigationTimeout, process).Patterns.Invoke.Pattern.Invoke();
            var beforeFileOpen = State(primary.Id)!;
            SelectNavigationItem(main, "NavHome", process);
            WaitForId(main, "PageHome", NavigationTimeout, process);
            WaitForId(main, "HomeOpenFiles", NavigationTimeout, process).Patterns.Invoke.Pattern.Invoke();
            var filename = WaitFor(() => automation.GetDesktop().FindFirstDescendant(c =>
                c.ByAutomationId("1148").And(c.ByControlType(ControlType.ComboBox)))?
                .FindFirstDescendant(c => c.ByControlType(ControlType.Edit)), NavigationTimeout, process, "audio file picker");
            filename.Patterns.Value.Pattern.SetValue(files[0].Path);
            var picker = filename.Parent;
            while (picker is not null && picker.ControlType != ControlType.Window) picker = picker.Parent;
            Assert.NotNull(picker);
            picker.FindFirstDescendant(c => c.ByAutomationId("1").And(c.ByControlType(ControlType.Button)))!.Patterns.Invoke.Pattern.Invoke();
            WaitFor(() => State(primary.Id) is { } state && state.PartId == first.Id && state.PlayCount > beforeFileOpen.PlayCount ? state : null,
                NavigationTimeout, process, "explicitly opened audio file overrides other part resume");
            Clock(6); Assert.Null(State(alternate.Id));
            WaitForId(main, "AudioCloseButton", NavigationTimeout, process).Patterns.Invoke.Pattern.Invoke();
        }
        catch
        {
            try
            {
                File.WriteAllText(Path.Combine(diagnostics, "failure-tree.txt"), string.Join("\n", application.GetAllTopLevelWindows(automation)
                    .SelectMany(window => window.FindAllDescendants().Prepend(window))
                    .Select(element => $"{element.Properties.AutomationId.ValueOrDefault} | {element.Properties.Name.ValueOrDefault}")));
            }
            catch { /* Preserve the original failure. */ }
            throw;
        }
        finally { StopProcess(process); }
    }
}
