<div align="center">

# Koukei

**A modern, local-first media library and player for Windows.**

Organize, browse, and play your local videos and music in one native desktop app.

![Windows](https://img.shields.io/badge/Windows-10%201809%2B-0078D4?logo=windows&logoColor=white)
![Architecture](https://img.shields.io/badge/Architecture-x64-555555)
![.NET](https://img.shields.io/badge/.NET-8.0-512BD4?logo=dotnet&logoColor=white)
![WinUI](https://img.shields.io/badge/WinUI-3-0078D4)

[Highlights](#highlights) · [Formats](#formats) · [Getting Started](#getting-started) · [Build](#build) · [Testing](#testing)

</div>

## Highlights

- **Media library** — Import files or folders, extract metadata and artwork, search, sort, rate, and favorite.
- **Video player** — Seek previews, chapters, audio/subtitle tracks, external subtitles, speed control, PiP, fullscreen, and screenshots.
- **Audio player** — Album art, metadata, synchronized LRC/embedded lyrics, media keys, shuffle, and repeat.
- **Unified queue** — Mix audio and video, reorder items, and save the queue as a playlist.
- **Local-first** — Media stays in place; library data is stored locally in SQLite.
- **Native Windows UI** — WinUI 3, light/dark themes, responsive layouts, English and Simplified Chinese.

## Playback

| Video | Audio |
| --- | --- |
| libmpv + D3D11 Composition | libmpv + WASAPI |
| Dedicated player window | Mini player and expanded view |
| Chapters and seek thumbnails | Synchronized lyrics |
| Track and subtitle selection | System media controls |
| 0.5x–2x speed | Resume playback |
| Fullscreen and picture-in-picture | Independent in-process mpv audio session |

Audio and video playback run in the application process with independent libmpv sessions. Application owns queues, resume and progress persistence; the UI supplies Windows presentation and preferences.

## Formats

Common formats include:

- **Video:** MP4, MKV, AVI, MOV, WebM, WMV, MPEG, TS, M2TS, FLV
- **Audio:** MP3, FLAC, WAV, AAC, M4A, OGG, Opus, WMA, APE, DSD
- **Subtitles:** SRT, ASS, SSA, VTT, SUB/IDX, SUP

<details>
<summary>Full extension list</summary>

| Type | Extensions |
| --- | --- |
| Video | `.3g2` `.3gp` `.asf` `.avi` `.divx` `.f4v` `.flv` `.m2ts` `.m4v` `.mkv` `.mov` `.mp4` `.mpeg` `.mpg` `.mts` `.ogv` `.rm` `.rmvb` `.ts` `.vob` `.webm` `.wmv` |
| Audio | `.aac` `.ac3` `.aif` `.aiff` `.alac` `.amr` `.ape` `.au` `.caf` `.dff` `.dsf` `.dts` `.eac3` `.flac` `.m4a` `.mka` `.mp3` `.mpc` `.oga` `.ogg` `.opus` `.ra` `.tak` `.tta` `.wav` `.weba` `.wma` `.wv` |
| External audio | `.mp3` `.flac` `.aac` `.ogg` `.wav` `.m4a` `.opus` `.wma` `.mka` `.ac3` |
| External subtitles | `.srt` `.ass` `.ssa` `.sub` `.idx` `.sup` `.vtt` |

</details>

## Getting Started

### Requirements

- Windows 10 version 1809 or later
- x64 architecture
- [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)
- Windows x64 Koukei ABI v1 libmpv runtime

```powershell
git clone https://github.com/AliceClock/Koukei.git
cd Koukei
```

Restore the pinned, validated runtime (including its Vulkan loader and build manifest):

```powershell
.\scripts\restore-mpv-runtime.ps1
```

Then run:

```powershell
dotnet restore Koukei.slnx -p:Platform=x64
dotnet run --project Koukei.UI/Koukei.UI.csproj `
  -c Debug `
  -p:Platform=x64 `
  --launch-profile "Koukei.UI (Unpackaged)"
```

You can also open `Koukei.slnx` in Visual Studio 2022 and run `Koukei.UI` using the `x64` platform.

## Architecture

```mermaid
flowchart LR
    UI["Koukei.UI<br/>WinUI 3"] --> Bus["Koukei.Application"] --> Data["Koukei.Data<br/>SQLite"]
    Bus --> Audio["Koukei.Audio / WASAPI"] --> Mpv["Koukei.Mpv / libmpv"]
    Bus --> Video["Koukei.Video / D3D11"] --> Mpv
    Audio --> FFmpeg["Koukei.Ffmpeg"]
    Video --> FFmpeg
    Bus --> Metadata["Koukei.Metadata"]
```

## Build

```powershell
dotnet build Koukei.slnx -c Debug -p:Platform=x64
```

Release folder publish:

```powershell
dotnet publish Koukei.UI/Koukei.UI.csproj `
  -c Release `
  -p:Platform=x64 `
  -r win-x64 `
  --self-contained true `
  -p:PublishSingleFile=false `
  -p:PublishTrimmed=false `
  -p:PublishProfile=
```

> [!NOTE]
> Native media runtimes currently support `win-x64` only. Playback runs in the WinUI application process.

## Testing

Run the complete suite from an unlocked Windows desktop:

```powershell
.\scripts\test.ps1
```

For non-interactive environments, run all deterministic suites without launching a window:

```powershell
.\scripts\test.ps1 -SkipUiAutomation
```

The suite has four layers:

- **Metadata tests** exercise local metadata, provider parsing, matching and merge policy, provider caching, and image storage.
- **Core tests** exercise SQLite migrations and persistence, media files and collections, organization workflows, playlists, playback state, lyrics, and subtitle helpers.
- **UI and bus contracts** validate application-facing bus behavior, source XAML, bilingual resource parity and `x:Uid` resolution, responsive layout contracts, and stable automation IDs.
- **UI navigation smoke** launches a self-contained unpackaged x64 build with isolated temporary data and verifies primary navigation and high-value WinUI interactions through Windows UI Automation.

The UI smoke test needs an interactive, unlocked desktop. On failure it writes startup logs, a screenshot, and the UI Automation tree under `TestResults/ui-smoke`. Set `KOUKEI_UI_EXE` to test an alternate executable. Pushes and pull requests run the non-interactive layers through GitHub Actions; the real-window smoke test is available from the workflow's manual `run_ui_automation` option.

See [`tests/README.md`](./tests/README.md) for suite ownership and test-maintenance rules.

Runtime overrides:

- `KOUKEI_MPV_HOME` — directory containing `libmpv-2.dll`
- `KOUKEI_FFMPEG_HOME` — directory containing the FFmpeg DLLs
- `KOUKEI_USER_DATA_HOME` — isolated application data directory, primarily for automation

## Tech Stack

`C#` · `.NET 8` · `WinUI 3` · `Windows App SDK` · `libmpv` · `FFmpeg` · `EF Core` · `SQLite`

## License

Third-party media notices are available in [`THIRD-PARTY-NOTICES.md`](./THIRD-PARTY-NOTICES.md).

Koukei does not currently include a project-level `LICENSE`. Third-party licenses do not grant permission to use or redistribute Koukei source code.

---

<div align="center">

If you like the project, consider leaving a ⭐.

</div>

## Application and playback migration (2026-10-04)

The eight product projects are UI, Application, Data, Metadata, Audio, Video, Mpv, and Ffmpeg. `Koukei.Application` targets ordinary `net8.0`; its library, import, management and playback services do not depend on WinUI. UI adapters provide presentation, dispatch, file selection, preferences and localized text. Both playback engines run in the main process. Native engine crashes therefore terminate the application; the former host process recovery has been removed.

### Data and import

- Configure `ApplicationOptions` with database, assets and cache paths for each library. A preview owns its own paths and service provider. `ILibraryRuntime` initializes the database, recovers background jobs and waits for their shutdown.
- Import sources remain staged until Next. Two probe workers write progressive preview updates after 32 completed files or 250 ms. Closing waits for a safe checkpoint; reopening restores the preview and requires the user to continue analysis. File fingerprints skip completed probes.
- Draft format v5 reads v1–v4 and retains cumulative added IDs. Preview ownership mappings follow files after merge/split operations. Unassigned TV and music retain their intended category and an explicit incomplete state.
- Management saves metadata and grouping within one work transaction. Formal import stages artwork, commits each full work, versions, credits, field sources/locks, images, attachments and collection metadata, then writes an `ImportCommitReceipts` record before cleaning the preview.
- The database migration adds receipts incrementally. A receipt prevents a formal commit from being replayed after a preview checkpoint failure. Undo only deletes records created by that import whose revision still matches its receipt; later edits and reused records are retained. Media files are never deleted by import undo.

### Audio output

- Audio uses independent libmpv handles with new session IDs for every load or output rebuild. Queue entry IDs remain stable. Old events, command replies and metadata cannot control a newer session. Only natural EOF advances the application queue.
- Default output resolves the current multimedia MMDevice endpoint and passes it explicitly to WASAPI in shared mode. Settings expose device and exclusive mode; each change releases the old output and restores position, pause, volume, mute and speed.
- Exclusive output starts paused and checks decoded and submitted output formats. A failed open, unknown format or sample-rate mismatch preserves the queue item in an explicit failure state. Retry, shared playback for this attempt, and conversion for this attempt leave saved preferences intact.
- Output details distinguish source bit depth/rate/channels from the sample format submitted to the audio API. Software processing is shown. These values do not certify the physical DAC chain or bit-perfect output. The field meanings follow the [mpv audio-out-params documentation](https://mpv.io/manual/stable/#command-interface-audio-out-params).
- Native commands wait up to five seconds; load/output readiness waits up to thirty seconds. Cancellation ends managed waits, while handle cleanup waits for native use to finish.

### Native assets and validation

`Koukei.Mpv/NativeAssets.props` is the shared packaging manifest. This implementation requires a Koukei ABI v1 build based on mpv `3f1b23abd` and retains FFmpeg.LGPL `20251118.1.0`. The replacement runtime is available as the [v1.0.0 native pre-release](https://github.com/AliceClock/Koukei/releases/tag/libmpv-koukei-v1.0.0); fixed-URL/hash restoration and Windows ABI, D3D11 owned-reference, libmpv and WASAPI integration checks passed. UI/device acceptance is deferred at the user's request. The old DLL is incompatible and is rejected by validation. See [native build and runtime restoration](build/native-mpv/README.md), [playback implementation status](design/playback-reliability-implementation.md), and [current acceptance evidence](design/native-acceptance-2026-10-13.md). Product output contains no Audio.Host or SoundFlow.

Validation logs are under `obj/`: `core-regression.log`, `ui-last-regression.log`, `application-latest.log`, `ui-automation-final.log`, `ui-screen-final.log`, `ui-publish-final.log`. Tests use temporary databases and did not migrate the real user database.

Historical checks (before the ABI v1 migration) included 1111 Core tests, 34 Application tests, 524 UI logic/contract tests, import/settings desktop automation, real libmpv events and MMDevice enumeration, and real WASAPI PCM fixtures at 44.1/48/96/192 kHz. These results do not validate the replacement native runtime. Stereo and six-channel fixtures exercise pause, seeking, speed, output rebuild and control restoration. Exclusive tests accept either confirmed source-rate output or an explicit output failure followed by a user-requested temporary shared retry; they do not assert that every physical endpoint supports all tested rates.

Visual and physical acceptance remains separate: desktop automation confirms controls and focus, but both PrintWindow and screen capture returned black WinUI content on this desktop, so the screenshots do not establish visual correctness. High Contrast, 200% system text scale, physical DAC formats, audible quality, hardware unplug/sleep recovery, and the complete real-device audio/video switch matrix still need manual acceptance. Mock device-change tests and null output tests are not substitutes for these checks.
