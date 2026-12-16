# Koukei

Koukei is a Windows x64 player for local audio and video. Open or drop files, or choose Koukei in Windows Explorer. The player keeps its own queue, recent files, playback position and device settings. The audio view displays embedded or linked lyrics. Video uses D3D11, and audio uses WASAPI.

## Playback and settings

- **Open or append.** Ctrl+O and normal drops open media. Use the menu beside Open to append files without interrupting playback, open a folder in natural filename order, or clean up the queue. Folder playback scans one level. The row menu can move a specific occurrence up, down or after the current item. Removing played items keeps the current item.
- **Resume and privacy.** Music and video each remember volume and mute, with independent resume switches. Speed persistence is opt-in. Turning off history stops local recording and lookup of resume positions. Remove existing entries individually or clear them in Storage & privacy. Queue restoration is a separate opt-in that restores local paths without starting playback. Sonar requests stay outside this snapshot.
- **Video.** Use More to jump to a time or chapter, step while paused, adjust the picture, or set A and B. Ctrl+L cancels the loop. Configure audio and subtitle languages, external subtitle matching, subtitle style, aspect ratio and video output in Settings. Track defaults apply at file open. A manual local selection or explicit Sonar request takes precedence.
- **Music.** Adjust lyric timing in 0.1 second steps or align a line to the current position. Translation visibility applies to lines sharing a timestamp. Choose track or album ReplayGain and adjust the three-band equalizer in Settings. The sleep timer can pause after 15, 30 or 60 minutes or stop at the end of the current item. It is never restored on startup.
- **Experimental gapless playback** is off by default. Enable it for sequential local music. Compatible files share a libmpv timeline, including in exclusive mode. Shared output can keep the mixer open across rate changes. Exclusive output reopens the device for a new source rate by default. To use one stream for different rates, enable the separate resampling switch under Music and lyrics. The first track must open successfully at its native rate. Subsequent tracks are then converted to that rate until the stream closes. Shuffle, repeat-one, a pending resume point on the next item and stop-after-current disable preloading.
- **Window and language.** Window bounds are remembered by default. When Close is set to minimize, hold Shift while closing to exit. An interface language change takes effect at the next launch.

## Build and run

Use the .NET 10 SDK and Windows App SDK build tools on Windows.

```powershell
./scripts/validate-managed-mpv-package.ps1
./scripts/validate-native-mpv-package.ps1
dotnet build Koukei.slnx -p:Platform=x64
./scripts/test.ps1
dotnet run --project Koukei.UI/Koukei.UI.csproj -p:Platform=x64
```

In Visual Studio, open `Koukei.slnx`, select `Debug | x64` and the `Koukei (Unpackaged)` launch profile, then press F5.

## Where playback state lives

| Area | Responsibility |
| --- | --- |
| [Koukei.Application](Koukei.Application/Playback/) | `PlaybackCoordinator` serializes playback commands. `PlaybackQueueState` owns the mixed queue, current selection, shuffle history and immutable row cache. |
| [Koukei.Audio](Koukei.Audio/) | Audio sessions, WASAPI output, device recovery, metadata and lyrics. |
| [Koukei.Video](Koukei.Video/) | Video commands, native events, tracks, thumbnails and the D3D11 playback adapter. |
| [Koukei.Mpv](Koukei.Mpv/) | Shared mpv sessions, runtime selection, probing and artwork policy. |
| [Koukei.UI](Koukei.UI/) | WinUI views, window lifetime, settings and system media integration. [App.xaml.cs](Koukei.UI/App.xaml.cs) wires up the services and creates the main window. |

Use `PlaybackSnapshot.CurrentItem` for the current media and `QueueEntryId` for commands. The same path can appear more than once. Home, music and video share [row metadata](Koukei.UI/Services/QueueRowMetadata.cs) so a change to an artist or cover refreshes the visible content while a position change preserves row identity. The video presenter sends only the selected file to the renderer. The public index-based video commands resolve their targets against the shared queue.

[PlayerOptions](Koukei.Application/Playback/PlayerOptions.cs) defines default preferences. [PlayerOptionStore](Koukei.UI/Services/PlayerOptionStore.cs) atomically replaces `player-preferences.json` alongside the existing history, shuffle, repeat and output settings. Missing fields inherit their defaults. The timer, picture adjustments and loop points are session state.

The coordinator separates [selection and navigation](Koukei.Application/Playback/PlaybackCoordinator.Queue.cs), [activation](Koukei.Application/Playback/PlaybackCoordinator.Session.cs), [engine events](Koukei.Application/Playback/PlaybackCoordinator.Events.cs), [progress](Koukei.Application/Playback/PlaybackCoordinator.Progress.cs), [track selection](Koukei.Application/Playback/PlaybackCoordinator.Tracks.cs) and [sleep recovery](Koukei.Application/Playback/PlaybackCoordinator.Recovery.cs). An ignored selection must leave the current session able to finish and advance. [PlayerShutdown](Koukei.UI/Services/PlayerShutdown.cs) releases the video surface before stopping the engines and reports cleanup failures after attempting all stages.

## Verification

`./scripts/test.ps1` runs the non-device suite. CI also verifies the pinned packages, builds the solution and runs the following checks. The release workflow uses the same checks with the Release configuration before packaging. The isolated WinUI test executable always uses Debug.

```powershell
npm ci --prefix scripts --ignore-scripts
node scripts/export-brand-assets.cjs --check
./tests/Koukei.UI.Tests/Run-WinUIRegression.ps1 -BuildOnly
```

Node.js is only needed for brand asset tools. The WinUI build imports [WinUIRegression.targets](tests/Koukei.UI.Tests/WinUIRegression.targets) into a separate output directory so the test entry point stays out of the shipping player.

### Interactive Windows checks

Close any running Koukei instance and run these checks in a Windows desktop session with PowerShell 7.4 or later.

```powershell
./scripts/test.ps1 -Startup
./tests/Koukei.UI.Tests/Run-WinUIRegression.ps1 -Theme Light
./tests/Koukei.UI.Tests/Run-WinUIRegression.ps1 -Theme Dark -NoBuild
./tests/Koukei.UI.Tests/Run-WinUIRegression.ps1 -Theme Default -English
```

`-Startup` adds a launch and shutdown smoke test. It checks the main window, waits for native runtime validation and verifies a clean exit. Each run uses its own data and log directory under `artifacts/startup/`.

The WinUI runner saves its isolated data, log and XAML screenshots under `artifacts/modern-ui/`. Use `-Part Music` or `-Part Video` for a focused run. Use `-NoBuild` after building the same language variant. Video controls are captured against test backgrounds. The regression checks D3D11 swap chain acquisition separately.

### Audio recovery and waveform checks

The WinUI runner and the xUnit audio device collection share a test-only file lock in the user's temporary directory. A host waits up to 60 seconds before starting its device checks. This prevents a concurrent exclusive-mode test from invalidating the WinUI player's shared stream. A real output failure still fails the WinUI precondition. The normal suite also simulates a lost shared output and verifies both paused and playing retries.

The following opt-in test plays quiet synthetic stereo WAV files. Use Windows build 20348 or newer, a working shared endpoint and the standard x64 test host. The test captures only the test process tree in memory. It does not change the system volume or save recordings. Allow about a minute for the five cases.

```powershell
$env:KOUKEI_GAPLESS_ACCEPTANCE = '1'
try {
    dotnet test tests/Koukei.Application.Tests/Koukei.Application.Tests.csproj --filter 'FullyQualifiedName~GaplessOutputMatchesUnsplitRecording' --logger 'console;verbosity=detailed'
} finally {
    Remove-Item Env:KOUKEI_GAPLESS_ACCEPTANCE
}
```

The process loopback runs at 48 kHz. The test compares each 100 ms splice window in both channels with uninterrupted playback of the same four-second signal. Sources include eight 44.1 kHz tracks, three 48 kHz tracks and three 96 kHz tracks. It requires zero frame shift, correlation above 0.999 and a peak difference of at most one 16-bit quantization step. It also checks the offset across the entire recording and verifies that both channels reach the expected end within four frames, allowing eight frames of filter ringing. A stop-after-current case checks that removing a prepared successor preserves the tail. With gapless disabled, the test requires a detectable gap and still checks that the preceding track plays to its end.

The player reads exact sample counts from PCM or float WAV, FLAC STREAMINFO, single-track ALAC in MP4 with ordinary packet timing, uncompressed AIFF and mono/stereo integer WavPack with a declared length. It also reads MP3 with valid Xing/Info and LAME-compatible delay metadata and simple AAC/M4A edit lists. Raw AAC-LC ADTS uses whole coded blocks when header scanning fits the read budget. This preserves padding already in the stream. No silence threshold is applied to music.

A timeline can contain up to 1,024 compatible lossless tracks or 64 compressed MP3/AAC tracks. These limits bound header reads and timestamp rounding, respectively. The player reads the headers up front and opens the streams lazily. Integer PCM sources with the same sample rate, channel count and bit depth can share a resampler across codec changes. A packing filter keeps planar and interleaved buffers consistent before the tail padding filter.

Each entry keeps its identity, time and history. In shared or fixed-rate exclusive mode the player can queue the next input before the last short track is buffered. Changing the successor cancels the preload and trims the old timeline before the final drain. Unsupported headers, physical batch boundaries, dynamic appends and ReplayGain have no sample-exact guarantee. Native-rate exclusive mode may reopen the endpoint between timelines.

#### Additional codec and endpoint acceptance

Generate the optional synthetic fixtures into a separate folder. Only the authoring script uses an external encoder. The shared-output checks cover VBR and CBR MP3, AAC in M4A and ADTS, rate changes, and a mixed MP3/M4A queue. They compare each splice against the same files independently decoded, trimmed to the authored length when available, and concatenated. Rate-change references use the bundled mpv resampler settings. The checked-in metadata tests need no additional tools.

```powershell
python tests/Koukei.Application.Tests/Fixtures/generate-gapless.py --ffmpeg ffmpeg.exe --output artifacts/codec-fixtures
$env:KOUKEI_GAPLESS_FIXTURES = (Resolve-Path artifacts/codec-fixtures).Path
try {
    dotnet test tests/Koukei.Application.Tests/Koukei.Application.Tests.csproj --filter 'FullyQualifiedName~EncodedAndMixedRateSplices' --logger 'console;verbosity=detailed'
} finally {
    Remove-Item Env:KOUKEI_GAPLESS_FIXTURES
}
```

For lossless tests the generator checks each encoded file against its original 16-bit or 24-bit samples. It builds a separate reference from the original PCM. The suite includes 131 FLAC tracks at 44.1 kHz, 67 ALAC tracks at 48 kHz, a mixed-format album, a bit-depth change after a short track and a 44.1 → 48 → 96 → 44.1 kHz FLAC/ALAC queue. Only the rate-change reference resamples the tracks separately.

```powershell
python tests/Koukei.Application.Tests/Fixtures/generate-gapless.py --ffmpeg ffmpeg.exe --lossless --output artifacts/lossless
$env:KOUKEI_LOSSLESS_FIXTURES = (Resolve-Path artifacts/lossless).Path
try {
    dotnet test tests/Koukei.Application.Tests/Koukei.Application.Tests.csproj -c Release --filter 'FullyQualifiedName~LosslessSplices' --logger 'console;verbosity=detailed'
} finally {
    Remove-Item Env:KOUKEI_LOSSLESS_FIXTURES
}
```

The next checks take exclusive control of the default endpoint briefly. Use a device supporting 44.1, 48, 96 and 192 kHz stereo. They compare whole-file and split PCM block checksums before WASAPI, verify one exclusive stream per fixed-rate run and check both exclusive policies. The native policy reopens at the requested rate. The opt-in policy must keep the first rate, report the actual changing source rates, flag resampling, and log one successful exclusive stream negotiation without an underrun. Set the fixture directories to include MP3, AAC and the lossless checks. The 67-track ALAC test compares every PCM block with the original recording. [Windows loopback](https://learn.microsoft.com/en-us/windows/win32/coreaudio/loopback-recording) covers shared output only. Measuring analog continuity in exclusive mode requires separate capture hardware.

```powershell
$env:KOUKEI_EXCLUSIVE_SPLICE = '1'
$env:KOUKEI_LOSSLESS_FIXTURES = (Resolve-Path artifacts/lossless).Path
$env:KOUKEI_GAPLESS_FIXTURES = (Resolve-Path artifacts/codec-fixtures).Path
try {
    dotnet test tests/Koukei.Application.Tests/Koukei.Application.Tests.csproj --filter 'FullyQualifiedName~ExclusiveSpliceChecksums|FullyQualifiedName~ExclusiveEncodedChecksums|FullyQualifiedName~ExclusiveRateChangesRespect' --logger 'console;verbosity=detailed'
} finally {
    Remove-Item Env:KOUKEI_EXCLUSIVE_SPLICE, Env:KOUKEI_GAPLESS_FIXTURES, Env:KOUKEI_LOSSLESS_FIXTURES
}
```

## Media services

Common libmpv bindings and the D3D11 renderer come from the independent `LibMpv.Managed` package, pinned to `0.1.0-preview.3`. The standard upstream mpv 0.42.0 runtime comes from `LibMpv.Managed.Native.WinX64` version `0.42.0-preview.2`. `Koukei.Mpv` contains player-specific sessions, metadata/artwork policies and runtime selection. Koukei no longer maintains a native engine fork, private ABI exports, native patches or a native build workflow.

`NuGet.Config` maps both packages to the checked-in `dependencies/nuget` feed. It includes exact source snapshots and SHA-256 manifests, so building Koukei does not require a sibling checkout or an unpublished remote package. Editable library code and the standard runtime's build recipe live in the separate [LibMpv.Managed repository](https://github.com/AliceClock/LibMpv.Managed). After changes there, use `scripts/update-managed-mpv-package.ps1 -SourcePath <checkout>` and `scripts/update-native-mpv-package.ps1 -SourcePath <checkout> -Artifacts <native-build-output>` to update the pinned packages. The corresponding `validate-*-mpv-package.ps1` scripts verify them. These commands do not publish packages. Bump the package version and matching project pin when distributing a new revision.

Video uses the standard libmpv D3D11 render API (Client API 2.6). The external managed renderer owns the D3D11 device and DXGI composition swapchain, preserving the WinUI video/control overlay and owned swapchain leases across close/reopen. The runtime enables D3D11VA/DXVA2 decoding, Windows OpenGL, WASAPI and LuaJIT. Native assets restore through NuGet; the obsolete `native/mpv` directory is not used. `KOUKEI_MPV_HOME` remains an explicit development override for compatible runtimes.

Playback, metadata, embedded artwork and video thumbnails use the pinned libmpv runtime. Metadata and artwork run in isolated, silent sessions so they do not seek or reconfigure active playback. The standalone `Koukei.Ffmpeg` project, FFmpeg.AutoGen bindings and FFmpeg.LGPL NuGet runtime are no longer required. FFmpeg remains part of libmpv's native implementation and license notices.

Metadata retains source stream indexes for Sonar queue selections, default/forced track flags, tags and embedded lyrics. Bounded source-header reads supplement libmpv where the decoder's sample format does not identify the original audio bit depth. Unsupported or unavailable details remain unknown; the decoder's 32-bit storage is never reported as proof of 32-bit source precision. Some optional fields, such as profiles, dimensions and pixel formats of unselected tracks, depend on what libmpv exposes.

Embedded artwork is decoded to PNG, with a maximum dimension of 2048 pixels, rather than returned as the original attachment bytes. Video posters prefer embedded artwork and otherwise skip low-information black/white introductory frames. Seek previews keep their separate libmpv worker.

`scripts/test.ps1` runs native integration tests against checked-in synthetic [media fixtures](tests/Koukei.Application.Tests/Fixtures/README.md). They cover tags, lyrics, artwork pixels, source precision, multi-track indexes, rotation, poster selection, cache invalidation and cancellation/disposal. Normal tests need neither an FFmpeg executable nor an audio output device; fixture regeneration is a separate authoring step.

## Distribution

The native package includes its matching corresponding-source archive, upstream source lock, build recipe and license inventory. App output and MSIX copy these to `libmpv-notices`, including the source archive, so the local preview does not rely on an unpublished release URL. Package validation checks the runtime and source hashes. FFmpeg remains linked inside standard libmpv; there is no separate FFmpeg runtime package.

Koukei can accept a playback queue from Sonar through the documented [local playback exchange](design/playback-exchange-v1.md). Sonar can receive progress after it restarts. The installed player uses its MSIX local data. A build run directly uses `%LOCALAPPDATA%\AliceClock\Koukei` unless `KOUKEI_PLAYER_DATA_HOME` is set.

The **Release Windows x64** workflow builds and signs the MSIX when run manually with a version and the repository's signing credentials. See [third-party notices](THIRD-PARTY-NOTICES.md).

The repository does not currently include a project-level license. Bundled third-party components are covered by their respective license terms.
