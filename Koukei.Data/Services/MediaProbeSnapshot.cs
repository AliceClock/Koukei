using System.Text.Json;
using System.Text.Json.Nodes;
using Koukei.Data.Dtos;
using Koukei.Data.Entities;

namespace Koukei.Data.Services;

internal static class MediaProbeSnapshot
{
    internal static void Capture(MediaFile file, MediaItemProbeMetadata? metadata)
    {
        if (metadata is null) return;
        var snapshot = file.MetadataSnapshot;
        JsonObject payload;
        try
        {
            var original = snapshot is null ? null : JsonNode.Parse(snapshot.PayloadJson);
            payload = original as JsonObject ?? new JsonObject { ["sourceMetadata"] = original };
        }
        catch (JsonException)
        {
            payload = new JsonObject { ["sourcePayload"] = snapshot!.PayloadJson };
        }
        payload["koukeiProbe"] = JsonSerializer.SerializeToNode(metadata);
        file.MetadataSnapshot ??= new MediaFileMetadataSnapshot { MediaFile = file, MediaFileId = file.Id };
        file.MetadataSnapshot.PayloadJson = payload.ToJsonString();
        file.MetadataSnapshot.DateExtracted = DateTimeOffset.UtcNow;
    }
}
