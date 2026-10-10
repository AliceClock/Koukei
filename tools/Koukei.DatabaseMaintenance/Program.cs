using System.Diagnostics;
using System.Text.Json;
using Koukei.Data;
using Koukei.Data.Services;

if (args.Length != 4 || args[0] != "rebuild-in-place")
{
    Console.Error.WriteLine("Usage: Koukei.DatabaseMaintenance rebuild-in-place <source koukei.db> <new archive directory> <new preparation directory>");
    return 2;
}
try
{
    var source = Path.GetFullPath(args[1]);
    if (!File.Exists(source) || !Path.GetFileName(source).Equals("koukei.db", StringComparison.OrdinalIgnoreCase))
        throw new ArgumentException("An existing koukei.db is required.");
    var processes = Process.GetProcessesByName("Koukei.UI");
    try { if (processes.Length != 0) throw new InvalidOperationException("Close Koukei before offline maintenance."); }
    finally { foreach (var process in processes) process.Dispose(); }
    var service = new DatabaseArchiveService();
    Console.WriteLine("Archiving source and preparing a fresh database...");
    var prepared = await service.PrepareRebuildAsync(source,
        [Path.Combine(Path.GetDirectoryName(source)!, "Assets")], args[2], args[3]);
    Console.WriteLine($"Archive: {prepared.ArchiveDirectory}");
    Console.WriteLine("Verifying archive and source before atomic replacement...");
    await service.InstallPreparedInPlaceAsync(prepared);
    if (!(await KoukeiSchemaVerifier.VerifySqliteAsync(source)).IsValid)
        throw new InvalidDataException("Post-install schema verification failed; retain the archive for recovery.");
    Console.WriteLine(JsonSerializer.Serialize(new { ActiveDatabase = source, prepared.ArchiveDirectory, prepared.OriginId, Verified = true }));
    return 0;
}
catch (Exception error)
{
    Console.Error.WriteLine(error);
    return 1;
}
