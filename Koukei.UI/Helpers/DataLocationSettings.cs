using System;
using System.IO;
using System.Collections.Generic;
using System.Text.Json;

namespace Koukei.UI.Helpers;

internal sealed record DataLocationRequest(Guid Id, string SourceDirectory, string DestinationDirectory, string ArchiveDirectory, Guid ExpectedOrigin, bool Rebuild = false, bool Fresh = false);

/// <summary>Persists the next-start request separately from the active directory.</summary>
internal sealed class DataLocationSettings(IDictionary<string, object> values, string defaultDirectory)
{
    private const string CurrentKey = "UserDataLocation";
    private const string PendingKey = "PendingUserDataLocation";
    internal string Current => values.TryGetValue(CurrentKey, out var value) && value is string path && !string.IsNullOrWhiteSpace(path)
        ? Path.GetFullPath(path) : Path.GetFullPath(defaultDirectory);
    internal DataLocationRequest? Pending => values.TryGetValue(PendingKey, out var value) && value is string json
        ? JsonSerializer.Deserialize<DataLocationRequest>(json) : null;
    internal DataLocationRequest Queue(string parent, Guid expectedOrigin)
    {
        if (expectedOrigin == Guid.Empty) throw new ArgumentException("A database identity is required.", nameof(expectedOrigin));
        var id = Guid.NewGuid();
        var request = new DataLocationRequest(id, Current, Path.Combine(Path.GetFullPath(parent), "Koukei-" + id.ToString("N")),
            Path.Combine(Current, "Archives", "location-" + id.ToString("N")), expectedOrigin);
        values[PendingKey] = JsonSerializer.Serialize(request);
        return request;
    }
    internal DataLocationRequest QueueRebuild(string parent)
    {
        var id = Guid.NewGuid();
        var request = new DataLocationRequest(id, Current, Path.Combine(Path.GetFullPath(parent), "Koukei-" + id.ToString("N")),
            Path.Combine(Current, "Archives", "rebuild-" + id.ToString("N")), Guid.Empty, true);
        values[PendingKey] = JsonSerializer.Serialize(request);
        return request;
    }
    internal DataLocationRequest QueueFresh(string parent)
    {
        var id = Guid.NewGuid();
        var request = new DataLocationRequest(id, Current, Path.Combine(Path.GetFullPath(parent), "Koukei-" + id.ToString("N")), string.Empty, Guid.Empty, Fresh: true);
        values[PendingKey] = JsonSerializer.Serialize(request);
        return request;
    }
    internal void Commit(DataLocationRequest request)
    {
        if (Pending?.Id != request.Id || !Current.Equals(request.SourceDirectory, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The data location request has changed.");
        // Consume the request first. If saving the active pointer fails, the old directory
        // remains authoritative and the prepared copy is retained for recovery.
        Cancel();
        values[CurrentKey] = request.DestinationDirectory;
    }
    internal void Cancel() => values.Remove(PendingKey);
}
