# Playback exchange v1

Sonar and Koukei exchange UTF-8 JSON files under `%USERPROFILE%\.koukei-sonar\exchange\v1`, outside MSIX package-local storage. The tree belongs to the calling Windows user. Both apps publish complete messages by renaming a temporary file in the destination directory.

1. Sonar writes `requests/<requestId:N>.json` with the library origin ID, queue in playback order, zero-based start index and append flag. Each entry contains its own ID, file kind and absolute path, optional presentation and track preferences, and optional media, version, part and file IDs. Position values use .NET ticks.
2. Sonar targets the Koukei MSIX package family with `koukei-playback://play/<requestId:N>`. Koukei validates the request before handing it to the single player instance. Missing files are skipped. An empty result leaves the current queue intact.
3. Koukei writes `updates/<sessionId:N>-<sequence:D16>.json`. Event kind 1 starts a session, kind 2 reports a position, and kind 3 records natural completion. Sonar resolves the entry against the original request and validates the library and part association against its database. Sonar deletes the message after applying or rejecting it. The current session and sequence are committed in the same SQLite transaction as library state.
4. Standalone files opened in Koukei are stored in the player's recent files. Only an entry that was handed off by Sonar can update a library part.

The supported schema version is `1`. The protocol URI carries only an ID. See `Shared/PlaybackExchange.cs` for the wire records and validation.

## Optional network handoff

Local requests keep their original representation. A network entry carries an HTTP(S) URL in `path` and an explicit `network` object. Send the existing `title`, `entryId`, `kind` (1 video or 2 audio) and `positionTicks` on the item. A positive network start is exact, including the first five seconds. The optional fields below belong to `network`.

| Field | Use |
| --- | --- |
| `autoDetect` | Probe opaque sources instead of relying on the supplied kind. |
| `live` | Live video or internet radio, with no history seek. |
| `userAgent`, `referer` | HTTP request context for this item. |
| `headers` | String of additional HTTP header lines separated by LF. |
| `subtitle` | Optional HTTP(S) text subtitle. Local sidecars remain in `subtitles`. |
| `replaceRequestId` | ID of the original request owning the active network entry. |

For a signed URL renewal send a **new** request ID with a single item, the same entry ID, original request ID in `replaceRequestId`, the new URL and any required headers. Append must be false. The player preserves the active item, position, pause state and original progress routing. A stale request cannot switch to a different item.

The sender writes the request to the existing per-user exchange. Network credentials are visible in that file until consumption. Koukei replaces network paths with non-playable local placeholders and removes the network objects atomically before opening a connection. This leaves the association IDs readable by the v1 progress importer. Use a fresh request for another launch. The sender should remove unconsumed requests if activation fails and avoid putting sensitive content in display fields.
