# Playback exchange v1

Sonar and Koukei exchange UTF-8 JSON files under `%USERPROFILE%\.koukei-sonar\exchange\v1`, outside MSIX package-local storage. The tree belongs to the calling Windows user. Both apps publish complete messages by renaming a temporary file in the destination directory.

1. Sonar writes `requests/<requestId:N>.json` with the library origin ID, queue in playback order, zero-based start index and append flag. Each entry contains its own ID, file kind and absolute path, optional presentation and track preferences, and optional media, version, part and file IDs. Position values use .NET ticks.
2. Sonar targets the Koukei MSIX package family with `koukei-playback://play/<requestId:N>`. Koukei validates the request before handing it to the single player instance. Missing files are skipped. An empty result leaves the current queue intact.
3. Koukei writes `updates/<sessionId:N>-<sequence:D16>.json`. Event kind 1 starts a session, kind 2 reports a position, and kind 3 records natural completion. Sonar resolves the entry against the original request and validates the library and part association against its database. Sonar deletes the message after applying or rejecting it. The current session and sequence are committed in the same SQLite transaction as library state.
4. Standalone files opened in Koukei are stored in the player's recent files. Only an entry that was handed off by Sonar can update a library part.

The supported schema version is `1`. The protocol URI carries only an ID. See `Shared/PlaybackExchange.cs` for the wire records and validation.
