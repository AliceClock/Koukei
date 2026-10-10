using System.Diagnostics;
using System.Text;
using System.Text.Json;
using FlaUI.Core;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.UIA3;
using Koukei.Application;
using Koukei.Data;
using Koukei.UI.Services;
using Koukei.UI.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Koukei.UI.Tests;

public sealed partial class NavigationSmokeTests
{
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void Import_local_album_is_prefilled_before_editing_and_commits_shared_identity(int theme)
    {
        using var data = new TempDirectory("import-local-album");
        var media = Path.Combine(data.Path, "media"); Directory.CreateDirectory(media);
        for (var i = 1; i <= 2; i++)
        {
            WriteImportWave(Path.Combine(media, $"{i}.wav"), i);
            File.WriteAllText(Path.Combine(media, $"{i}.nfo"), $"<song>{(i == 1 ? "<title>Song 1</title>" : "")}<track>{i}/2</track><disc>2/2</disc></song>");
        }
        const string albumName = "Local album — 长专辑名称与多碟测试 — A long album title for the narrow editor";
        File.WriteAllText(Path.Combine(media, "album.nfo"), $"<album><title>{albumName}</title><albumartist>Ensemble</albumartist><year>1999</year></album>");
        using var dpi = new PerMonitorDpiScope();
        var exe = RepositoryPaths.GetUiExecutablePath();
        var start = new ProcessStartInfo(exe) { WorkingDirectory = Path.GetDirectoryName(exe)!, UseShellExecute = false };
        start.Environment["KOUKEI_USER_DATA_HOME"] = data.Path;
        var diagnostics = Path.Combine(RepositoryPaths.Root, "TestResults", "import-local-album", theme.ToString());
        Directory.CreateDirectory(diagnostics);
        start.Environment["KOUKEI_UI_STARTUP_DIAGNOSTICS"] = Path.Combine(diagnostics, "startup.log");
        using var process = Process.Start(start)!;
        using var app = FlaUI.Core.Application.Attach(process.Id);
        using var automation = new UIA3Automation();
        KoukeiDbContext ReadDatabase() => new(new DbContextOptionsBuilder<KoukeiDbContext>()
            .UseSqlite($"Data Source={Path.Combine(data.Path, KoukeiApplicationDefaults.DefaultDatabaseFileName)};Mode=ReadOnly").Options);
        try
        {
            var main = WaitFor(() => app.GetMainWindow(automation, TimeSpan.FromMilliseconds(100)), StartupTimeout, process, "local metadata main");
            WaitForId(main, "PageHome", StartupTimeout, process);
            SelectNavigationItem(main, "NavSettings", process);
            WaitForId(main, "ThemeSelector", NavigationTimeout, process).AsComboBox().Select(theme);
            NavigateToPosterCategory(main, "NavAudioMusic", process);
            var launch = WaitForId(main, "MediaLibraryAddMedia", NavigationTimeout, process);
            launch.Patterns.Invoke.Pattern.Invoke();
            AutomationElement? FindImport() => automation.GetDesktop().FindAllChildren(c => c.ByProcessId(process.Id))
                .SelectMany(root => root.FindAllDescendants(c => c.ByControlType(ControlType.Window)).Prepend(root))
                .FirstOrDefault(w => w.Properties.NativeWindowHandle.ValueOrDefault != IntPtr.Zero && w.Properties.NativeWindowHandle.Value != main.Properties.NativeWindowHandle.Value &&
                    ImportWindowLookup.IsImportWindow(w));
            var window = WaitFor(FindImport, NavigationTimeout, process, "music import");
            WaitForId(window, "MediaImportEmptyStageFiles", NavigationTimeout, process).Patterns.Invoke.Pattern.Invoke();
            var filename = WaitFor(() => automation.GetDesktop().FindFirstDescendant(c => c.ByAutomationId("1148").And(c.ByControlType(ControlType.ComboBox)))?
                .FindFirstDescendant(c => c.ByControlType(ControlType.Edit)), NavigationTimeout, process, "native music picker");
            filename.Patterns.Value.Pattern.SetValue($"\"{Path.Combine(media, "1.wav")}\" \"{Path.Combine(media, "2.wav")}\"");
            filename.Focus();
            FlaUI.Core.Input.Keyboard.Type(FlaUI.Core.WindowsAPI.VirtualKeyShort.RETURN);
            Assert.Null(window.FindFirstDescendant(c => c.ByAutomationId("MediaImportCommit")));
            // Choosing the tracks starts the analysis in the preview library; nothing reaches the library
            // before it is added there.
            WaitFor(() => window.FindFirstDescendant(c => c.ByAutomationId("PreviewCommit")) is { IsEnabled: true } b && b.Name.Contains('2') ? b : null,
                StartupTimeout, process, "two tracks in the preview without opening editors");
            using (var db = ReadDatabase()) Assert.Empty(db.MediaItems.AsNoTracking());
            Assert.Single(Directory.GetDirectories(Path.Combine(data.Path, "ImportPreviews")));
            window.Patterns.Window.Pattern.Close();
            WaitFor(() => FindImport() is null ? main : null, NavigationTimeout, process, "saved local metadata draft");
            var draftPath = Assert.Single(Directory.GetFiles(Path.Combine(data.Path, "ImportDrafts"), "*.json"));
            var draft = JsonSerializer.Deserialize<MediaImportDraft>(File.ReadAllText(draftPath))!;
            Assert.Equal(5, draft.Version); Assert.Equal(2, draft.Groups.Count);
            Assert.Single(draft.Groups.Select(g => g.NewAlbumDraftId).Distinct());
            Assert.All(draft.Groups, g => { Assert.Equal(albumName, g.NewAlbumName); Assert.Equal("Ensemble", g.AlbumArtist); Assert.Equal(1999, g.AlbumYear); Assert.Equal(2, g.Season); });
            Assert.Contains(draft.Groups, g => g.Title == "Song 1");
            Assert.Contains(draft.Groups, g => g.Title == "Song 2" && g.FieldSources["Title"] == "embedded");
            Assert.All(draft.Groups, g => Assert.Equal(2001, g.Year));
            Assert.All(draft.Groups, g => Assert.Contains(g.Versions[0].Files[0].Probe!.Streams, stream => stream.Kind == Koukei.Application.Models.MediaLibraryStreamKind.Video));
            launch.Patterns.Invoke.Pattern.Invoke(); window = WaitFor(FindImport, NavigationTimeout, process, "restored album");
            WaitFor(() => window.FindFirstDescendant(c => c.ByAutomationId("PreviewCommit")) is { IsEnabled: true } b ? b : null, StartupTimeout, process, "restored preview");
            var scale = GetDpiForWindow(window.Properties.NativeWindowHandle.Value) / 96d;
            window.Patterns.Transform.Pattern.Resize(560 * scale, 480 * scale);
            if (theme == 1)
            {
            // Edits are made in the preview's media management and carried into the library when added.
            var list = WaitForId(window, "MediaOrganizationInbox", NavigationTimeout, process);
            var row = WaitFor(() => list.FindAllDescendants(c => c.ByControlType(ControlType.Button)).FirstOrDefault(b => b.Name.Contains("Song")),
                NavigationTimeout, process, "preview track");
            row.Patterns.Invoke.Pattern.Invoke();
            var title = WaitForId(window, "MetadataWorkbenchName", NavigationTimeout, process);
            WaitFor(() => title.Patterns.Value.Pattern.Value.Value.StartsWith("Song") ? title : null, NavigationTimeout, process, "loaded preview editor");
            title.Patterns.Value.Pattern.SetValue("Manual song title");
            Thread.Sleep(300);
            OwnedWindowCapture.Save(window, Path.Combine(diagnostics, "editor-560.png"));
            WaitFor(() => WaitForId(window, "MetadataWorkbenchSave", NavigationTimeout, process) is { IsEnabled: true } save ? save : null,
                NavigationTimeout, process, "preview edit ready to save").Patterns.Invoke.Pattern.Invoke();
            WaitFor(() => window.FindFirstDescendant(c => c.ByAutomationId("MetadataWorkbenchSave")) is not { IsEnabled: true, IsOffscreen: false } ? window : null,
                NavigationTimeout, process, "saved preview edit");
            }
            WaitFor(() => window.FindFirstDescendant(c => c.ByAutomationId("PreviewCommit")) is { IsEnabled: true } b && b.Name.Contains('2') ? b : null,
                NavigationTimeout, process, "add all from the preview").Patterns.Invoke.Pattern.Invoke();
            WaitFor(() =>
            {
                using var db = ReadDatabase(); return db.MusicTracks.Count() == 2 ? window : null;
            }, StartupTimeout, process, "album persisted");
            using (var db = ReadDatabase())
            {
                var album = Assert.Single(db.MusicAlbums.AsNoTracking().Include(a => a.RelatedPeople).ThenInclude(p => p.Person));
                Assert.Equal(albumName, album.Name); Assert.Equal(1999, album.ProductionYear);
                Assert.Equal("Ensemble", Assert.Single(album.RelatedPeople).Person.Name);
                var tracks = db.MusicTracks.AsNoTracking().ToArray();
                Assert.All(tracks, t => { Assert.Equal(album.Id, (t.Membership == null ? (Guid?)null : t.Membership.ParentId)); Assert.Equal(2, t.ParentIndexNumber); Assert.Equal(2001, t.ProductionYear); });
                Assert.Equal([1, 2], tracks.Select(t => t.TrackNumber).Order().ToArray());
                if (theme == 1) Assert.Contains(tracks, t => t.Name == "Manual song title");
                else Assert.Equal(["Song 1", "Song 2"], tracks.Select(t => t.Name).Order().ToArray());
            }
            WaitForId(window, "PreviewFinish", StartupTimeout, process);
            Thread.Sleep(1000);
            OwnedWindowCapture.Save(window, Path.Combine(diagnostics, "result-560.png"));
        }
        finally { StopProcess(process); }
    }

    private static void WriteImportWave(string path, int track)
    {
        using var stream = File.Create(path); using var w = new BinaryWriter(stream, Encoding.ASCII);
        w.Write(Encoding.ASCII.GetBytes("RIFF")); w.Write(36 + 16000); w.Write(Encoding.ASCII.GetBytes("WAVEfmt "));
        w.Write(16); w.Write((short)1); w.Write((short)1); w.Write(8000); w.Write(16000); w.Write((short)2); w.Write((short)16);
        w.Write(Encoding.ASCII.GetBytes("data")); w.Write(16000); w.Write(new byte[16000]);
        using var info = new MemoryStream(); using (var tags = new BinaryWriter(info, Encoding.ASCII, true))
        {
            tags.Write(Encoding.ASCII.GetBytes("INFO"));
            foreach (var (key, value) in new[] { ("INAM", $"Song {track}"), ("IART", $"Track artist {track}"), ("ICRD", "2001-07-09") })
            {
                var bytes = Encoding.ASCII.GetBytes(value + "\0"); tags.Write(Encoding.ASCII.GetBytes(key)); tags.Write(bytes.Length); tags.Write(bytes);
                if (bytes.Length % 2 != 0) tags.Write((byte)0);
            }
        }
        w.Write(Encoding.ASCII.GetBytes("LIST")); w.Write((int)info.Length); w.Write(info.ToArray());
        // A real ID3 APIC cover must not make this audio file a video candidate.
        var png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+jF1sAAAAASUVORK5CYII=");
        var picture = new byte[] { 0 }.Concat(Encoding.ASCII.GetBytes("image/png\0")).Concat(new byte[] { 3, 0 }).Concat(png).ToArray();
        using var id3 = new MemoryStream(); using (var tag = new BinaryWriter(id3, Encoding.ASCII, true))
        {
            tag.Write(Encoding.ASCII.GetBytes("ID3")); tag.Write(new byte[] { 3, 0, 0 });
            var size = picture.Length + 10;
            tag.Write(new byte[] { (byte)((size >> 21) & 127), (byte)((size >> 14) & 127), (byte)((size >> 7) & 127), (byte)(size & 127) });
            tag.Write(Encoding.ASCII.GetBytes("APIC")); tag.Write(new byte[] { (byte)(picture.Length >> 24), (byte)(picture.Length >> 16), (byte)(picture.Length >> 8), (byte)picture.Length, 0, 0 });
            tag.Write(picture);
        }
        w.Write(Encoding.ASCII.GetBytes("id3 ")); w.Write((int)id3.Length); w.Write(id3.ToArray());
        if (id3.Length % 2 != 0) w.Write((byte)0);
        stream.Position = 4; w.Write((int)stream.Length - 8);
    }
}
