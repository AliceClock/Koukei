# Koukei

Koukei is a Windows x64 player for local audio and video. Open or drop files, or choose Koukei in Windows Explorer. The player keeps its own queue, recent files, playback position and device settings. The audio view displays embedded or linked lyrics. Video uses D3D11, and audio uses WASAPI.

## Build

Use the .NET 10 SDK and Windows App SDK build tools on Windows.

```powershell
./scripts/restore-mpv-runtime.ps1
dotnet build Koukei.slnx -p:Platform=x64
./scripts/test.ps1
```

The restore script verifies the pinned ABI v1 release. The release includes the corresponding native source, patches, build recipe and notices.

Koukei can accept a playback queue from Sonar through the documented [local playback exchange](design/playback-exchange-v1.md). Sonar can receive progress after it restarts. The player uses its own MSIX local data for standalone playback.

The **Release Windows x64** workflow builds and signs the MSIX when run manually with a version and the repository's signing credentials. See [third-party notices](THIRD-PARTY-NOTICES.md).

The repository does not currently include a project-level license. Bundled third-party components are covered by their respective license terms.
