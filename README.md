# Koukei

Koukei is a Windows x64 player for local audio, video and HTTP(S) streams. Open or drop files, or choose Koukei in Windows Explorer. The player keeps its own queue, recent files, playback position and device settings. The audio view displays embedded or linked lyrics. Video uses D3D11, and audio uses WASAPI.

## Playback and settings

### Network playback

Press **Ctrl+U** or choose **Open network address** from the welcome screen or queue menu. Koukei checks the clipboard for an HTTP(S) link when you open this dialog. Choose **Play** to replace the queue or **Add to queue** to keep the current session. Automatic mode uses known extensions first. For opaque addresses it checks the HTTP response and probes the actual tracks in a silent libmpv session. An embedded cover does not count as a video track. Select Music or Internet radio explicitly for single-use endpoints that cannot be opened more than once.

Koukei plays direct media links, HLS and single-period static MPEG-DASH (MPD) with unencrypted fragmented MP4. It builds the segment indexes in memory and plays the original media. SegmentTemplate with a timeline or duration and SegmentList with separate initialization and media files are supported. The highest advertised MP4 representation of each kind is selected at open. Dynamic MPD, adaptive quality switches, DRM, byte-range indexes and multi-period presentations are outside this implementation.

Open **Add online subtitles** from the video subtitle menu, or supply a subtitle URL in the network dialog. Supported text formats include SRT, WebVTT, ASS and SSA up to 8 MiB each. Only same-origin subtitle requests inherit the media headers. Temporary subtitle files use generated names and are removed when switching items or exiting.

For seekable on-demand playback Koukei can reopen a stalled or prematurely ended connection at the last position. Temporary outages get bounded retries with increasing delays. A Windows address change can end a retry delay early. Streams above 20 Mbps can use up to 384 MiB of forward buffer and 48 MiB for reverse seeks. Live streams retain the smaller buffer.

The player supports HTTP and HTTPS. The transport shows buffer duration and the buffered section of a seekable timeline. HLS can report the speed of just its playlist, so the player omits that figure. Live streams have a **Go live** button that reopens the stream. A sliding HLS window can have a duration even when seeking is unavailable.

Only send headers to trusted sources. Redirects and segment requests can carry the same fields. Addresses, User-Agent, Referer and extra headers stay in the active queue. File playlists and restored queues exclude network entries. With history enabled, a hash of the URL identifies saved positions. Reopen the same URL to resume. Clearing recent playback removes these positions too.

The CLI accepts one HTTP(S) URL, `--title`, `--start` in seconds, `--subtitle`, `--user-agent`, `--referer`, repeatable `--header` and optional `--enqueue`. Supply a unique `--entry-id` on open to renew the active link later with `--replace-url`. Send all required headers again. Command lines can be visible in process listings and shell history. Use the [exchange protocol](design/playback-exchange-v1.md) for sensitive caller data.

```powershell
$id = [guid]::NewGuid()
Koukei.exe --entry-id $id --title "Screening" --start 12.5 --subtitle "https://media.example/film.vtt" "https://media.example/film.mpd"
Koukei.exe --replace-url $id "https://media.example/updated.mpd"
```

For a loopback regression with generated silent fixtures, run `python tests/Koukei.UI.Tests/network_fixture.py --ffmpeg ffmpeg -- -Theme Dark` with PowerShell 7 and FFmpeg on PATH. Set `KOUKEI_NETWORK_PUBLIC=1` in the test process to include the public MDN HTTPS clips. Set `KOUKEI_NETWORK_HDR` to a local 3840 × 2160 PQ 60 fps clip above 20 Mbps for the high-rate check. It defaults to `artifacts/hdr-quality/hdr-4k60-detail.mkv` when available. The certificate rejection check uses a temporary self-signed server if OpenSSL is installed.

### HDR video

Open **Settings → Video → HDR output**, or **More → Display, decoding and sync** during playback. Auto follows Windows HDR on the current display. The player reports the source transfer, depth and primaries separately from the negotiated output. PQ and HLG use a 10-bit RGB10A2 swap chain with BT.2020 PQ signaling when supported. SDR stays SDR. Choosing **Always SDR**, disabling Windows HDR or encountering an unsupported surface uses SDR tone mapping. The player leaves system display settings unchanged.

If you unplug the screen showing a video, Koukei pauses playback and minimizes the window by default. Restore it from the taskbar, then press Play to continue. Alternatively, choose **Pause on primary** under **Window and devices**. Restoring the window or reconnecting the screen keeps the video paused. Moving the window between connected displays keeps the current playback state.

The target peak defaults to the reported luminance, with a 1000-nit fallback when unavailable. Ordinary subtitle white follows the system SDR white level within 80–203 nits. Authored ASS styling and explicit colors are preserved. Standard captures, clipboard images, video posters and timeline previews use SDR. This path does not provide Dolby Vision or HDR10+ dynamic metadata passthrough.

**HDR details and calibration** shows available mastering metadata, MaxCLL, MaxFALL, Windows HDR state, the selected target and live decoder/output drop counts. Choose **Custom** to enter a 100–10,000 nit target. **Use a profile for this display** keeps HDR mode, SDR mapping, peak and subtitle white local to the display. Turning it off preserves the values. Reset removes only that display's override. Portable presets leave display profiles on the original machine. Settings follows its own window, while playback and desktop picture-in-picture follow the display showing the video.

Expand **HDR calibration chart** to compare near-black, neutral, highlight and color patches on a separate paused surface without opening a media item. The labels give source luminance. The rendered result follows the effective display settings and is marked as an SDR preview when HDR is unavailable.

**HDR to SDR** offers Auto, Balanced (Reinhard), Highlights (Hable), Bright (Mobius) and Custom. Existing manual curves load under Custom. The Mobius and Reinhard parameter is a percentage from 1 to 99, with 0 selecting mpv's default. Dynamic peak detection applies to both HDR10 and SDR output for HDR sources. It defaults to off for predictable stills. When enabled, playback adapts to the recent scene and individual previews can differ slightly. The active display's SDR mapping also applies to regular captures, timeline previews and generated video posters. Embedded pictures and supplied artwork retain their colors.

Pause an HDR frame and open **HDR details and calibration** during playback. **Preview SDR mapping** switches to the mapped output without seeking. When forcing SDR on an HDR screen, the comparison shows HDR10. A screen operating in SDR can compare with Auto. Close the panel, resume, or switch displays to end the comparison. The preview never changes the saved output mode.

The details panel shows a Dolby Vision profile reported by the selected video track and HDR10+ scene data exposed by the decoder. Actual output remains the negotiated HDR10 or SDR signal. Profile 5 has no compatible HDR10 base layer and warrants a color warning. Detection does not establish dynamic metadata passthrough or enhancement-layer decoding.

For supported BT.2020 PQ and HLG sources of at least 10 bits, **More → Screenshot → Save original HDR frame** writes a 16-bit RGB PNG with a matching cICP tag. This uses the decoded frame before display mapping, without subtitles or controls, including on an SDR display. Profile 5 is excluded. The file preserves the transfer function and gamut, not the source bitstream or dynamic metadata. Use a viewer that understands HDR PNG.

### Settings navigation

Use the category list or search for an option by name. Selecting a result opens its category and expands the relevant group. The window remembers the last category and each scroll position until you close it. At smaller widths, use the menu button beside Back to show category names. Back or Alt+Left returns to the player or Home.

### Video preferences

In **Settings → Video**, choose a quality preset or expand a group to change individual preferences.

- **Playback behavior** controls whether a local video opens playing or paused. Resume rewinds three seconds by default. Choose Off to resume at the saved position. Sonar positions and sleep recovery stay exact. After the last video, keep the last frame, return home using the normal Back behavior, or close the video.
- **Window and devices** can pause video on minimize, lock or device loss. Resume on restore applies only to a pause triggered by minimizing. If an audio device disappears, you can opt into using the system default for this session.
- **Settings → Mouse and keys → Mouse actions** maps click, double-click and middle-click on the main picture to play/pause, full screen, mute or no action. The wheel adjusts volume, Ctrl+wheel zooms and Shift+wheel seeks by default. Change each binding independently. The volume step applies to video shortcuts too.
- **Controls and timeline** sets the hide delay (including Never), full-screen cursor hiding, thumbnail previews and optional pause while dragging. Seeking in either player preserves a manual pause.
- **Picture quality** defaults to Balanced. Power saving uses bilinear scaling. High quality uses EWA LanczosSharp, Mitchell downscaling, Spline36 chroma scaling and debanding. **Advanced rendering** lets you override individual filters, deinterlacing and dithering. Choose **Use preset** to clear an override. Display sync and interpolation are opt-in. Display ICC profiles apply only to SDR output when enabled and available.
- **High-load playback** can temporarily request higher clocks on a supported NVIDIA D3D11 device. This uses more power during playback. It requires mains power, Windows energy saver off, and Balanced or High quality. The source must have at least 6 million pixels per frame and reach 390 million pixels per second at the current speed. For example, UHD 60 fps qualifies at normal speed and drops below the threshold at half speed. Pausing, stopping, changing files or choosing Power saving releases the request. The player leaves driver profiles and Windows power plans unchanged. Other GPUs continue with normal driver scheduling.
- **More → Transform video** rotates in 90° steps, flips either axis, zooms from 25% to 400%, pans and crops. Detect current frame samples the picture once. Pick a bright frame with symmetric black bars. Reset transforms clears these changes. They stay with the current video through mini mode and sleep recovery and reset on the next video.

### Automatic track selection

In **Settings → Subtitles and audio**, pick a preferred audio language and a subtitle language. Use the preferred-language subtitle mode to activate subtitle ranking. Expand **Automatic track selection** to add up to two fallbacks for each. Simplified and Traditional Chinese can be ranked separately. The player uses track flags, language tags, titles and external subtitle suffixes. Avoiding commentary and preferring original audio are on by default. For matching subtitles you can favor external or embedded tracks, prefer bilingual subtitles and allow forced tracks when no regular match is available.

When automatic matching is on, Koukei checks the video folder and its immediate **Subs** and **Subtitles** folders. For example, `Subs/Show.S01E02.chs.eng.srt` belongs to `Show.S01E02.mkv`. Limit matching to the video folder in **External subtitle matching**.

Manual choices default to the current file. **Episodes in this folder** shares track descriptions among recognized episodes of the same series and season. Each episode uses its own streams, subtitle files and delays. Explicit requests, recovery and per-file choices take precedence.

### Playback controls

- **Command line.** Open files or folders with `Koukei.exe "D:\Music\Album"`. Use `Koukei.exe --enqueue "D:\Music\Track.flac"` to append. Use absolute paths when another instance is running.
- **Manage the queue.** Choose Edit queue to drag, move or remove selected items together. The current item stays in the queue. Save to apply the changes. When locating an offline file, you can reconnect matching names from the same original folder in one step.
- **Local tags.** Music titles, artists and albums are read in the background. Explicit CUE and Sonar titles are preserved. Queue search includes the tags.
- **Windows controls.** The taskbar preview offers previous, play or pause and next. In General, optionally minimize to the notification area, hide titles and artwork from Windows media controls, or remember music mini player pinning. Right-click the notification icon for playback controls and Quit.
- **Mini player.** Open the independent music window from More. Its menu offers nearby queue entries, shuffle, repeat and speed. For video, choose picture-in-picture for a separate topmost window. Closing it returns the same session to the main window. Back uses the in-app corner tile.
- **Portable playback preferences.** General can export and import a versioned JSON preset. It covers playback, video, subtitles, lyric reading and audio effects. Devices, volume and speed values, history, privacy, shortcuts, app language and window state stay local.
- **Music tools.** In the music player, Ctrl+G seeks to a time, Ctrl+Shift+G edits a loop, Ctrl+Shift+L clears it and Ctrl+B bookmarks a position. More also saves loop ranges. CUE tracks keep separate bookmarks.
- **Video navigation.** Ctrl+Left/Right changes queue entries and Ctrl+Page Up/Down changes chapters. When multiple video streams are available, choose one under the window menu. You can reset saved track choices and timing for a single video without deleting bookmarks or skip ranges.
- **Caption search.** The transcript indexes local Matroska UTF-8, ASS/SSA and WebVTT text with explicit block durations, plus unfragmented MP4 timed text with supported sample and edit tables. Complex layouts or incomplete reads fall back to the loaded lines with a warning. Indexing is cancellable and leaves playback in place.
- **Open or append.** Ctrl+O and normal drops open media. Use the menu beside Open to append files without interrupting playback, open a folder in natural filename order, or clean up the queue. Folder playback scans one level. The row menu can move a specific occurrence up, down or after the current item. Removing played items keeps the current item.
- **Local playlists.** Open, append or drop an M3U or M3U8 playlist. The queue menu saves UTF-8 playlists with relative paths where possible, including repeated entries. Only local media entries are expanded. Streams, nested playlists and HLS manifests are skipped. Search the queue by title, artist, album or path. Select a result to play that occurrence without reordering the queue.
- **Resume and privacy.** Music and video each remember volume and mute, with independent resume switches. Speed persistence is opt-in. Turning off history stops local recording and lookup of resume positions. Remove existing entries individually or clear them in Storage & privacy. Queue restoration is a separate opt-in. It remembers the last local occurrence, played items and shuffle history without starting playback. Sonar requests stay outside the snapshot. Missing files remain in place and are skipped during automatic playback. Retry from the queue menu when the drive returns, or locate a moved file from the row menu.
- **Speed.** Choose a preset or enter a speed from 0.25× to 4×. Ctrl+- and Ctrl+= adjust by 0.05×. Ctrl+0 restores normal speed. The three shortcuts can be changed independently for music and video.
- **Drop a companion file.** Drop a single LRC or TXT file while playing music, or a single SRT, ASS, SSA, VTT, SUB, IDX or SUP file while watching a video. This attaches it to the current media without replacing the queue.
- **Video.** Use More to jump to a time or chapter, step while paused, or adjust the picture. Configure audio and subtitle languages, external subtitle matching, subtitle style, aspect ratio and video output in Settings. Track defaults apply at file open. A manual local selection or explicit Sonar request takes precedence.
- **Subtitle appearance.** In Settings → Subtitles and audio, expand Subtitle style to compare light and dark samples, search installed fonts, or adjust text color, outline, size, position and background. During playback use V → Subtitle style for a live preview. Changes last for this video, including mini mode and sleep recovery. Choose Set as default to keep them for other videos.
- **Subtitle position.** Drag either text subtitle in any direction in the main player. Drag near the vertical guide to snap to the horizontal center. If the controls cover it or both tracks overlap, use **V → Subtitle position → Drag to position subtitles** and drag the left (primary) or right (secondary) label. Release to save for this video or press Esc during a drag to cancel. Position changes in the style panel are also remembered for this video. Use Ctrl+Comma / Ctrl+Period for left / right and Ctrl+Up / Ctrl+Down for up / down in 1% steps. Keyboard adjustments bypass snapping. Ctrl+Backspace centers the primary track and restores its global height. Add Shift for the secondary track, which resets to the top center. You can remap these keys, and they work when the video mini player has focus. Switch ASS/SSA to uniform styling before moving it. Bitmap subtitles retain their authored layout. While text is offset horizontally, screenshots with subtitles use the current video viewport, including any black bars. Original-frame captures keep the source resolution.
- **Styled and dual subtitles.** Both ASS/SSA tracks keep their scripts by default. Choose Uniform styling to use plain text when effects or overlapping captions get in the way. Bitmap subtitles keep their original appearance. A separate secondary color is available for external SRT only and follows the secondary slot when tracks are swapped.
- **Subtitle encoding.** In the subtitle menu, select the active external SRT, VTT, ASS or SSA track's encoding, compare sample text and apply. Automatic detection checks Unicode first and estimates GB18030, Big5, Shift-JIS or Windows-1252 for legacy text. The manual choice is local to the file and expires when its size or modification time changes. Choose Use automatic and apply to forget it. Koukei only processes text files up to 32 MiB for preview and conversion. Temporary UTF-8 copies are stored under the app cache and removed when the video closes. Originals stay unchanged.
- **Music shortcuts.** Open Settings → Mouse and keys → Keyboard shortcuts → Music to edit keys independently from video. The music page and Home share Space for play/pause, M for mute, ↑/↓ for volume, ←/→ for seeking, Ctrl+←/→ for changing tracks, S for shuffle and R for repeat. Switching songs on Home keeps you there. Ctrl+Q opens the current queue, Ctrl+L returns to the current lyric and Alt+← goes back to Home. On the music page, Ctrl+[ and Ctrl+] shift synchronized lyrics by 0.1 seconds and Ctrl+Backspace resets both the offset and timing scale. Music overrides are stored in `music-shortcuts.json`.
- **Video shortcuts.** Open Settings → Mouse and keys → Keyboard shortcuts → Video and mini player to search, record, clear or reset a binding. Confirm a transfer to remove the previous assignment. Click the mini player or tab into it to reuse the same keys. The full-screen and transcript commands apply only in the main player. Enter expands the mini player. Tab, Esc, Ctrl+O and Ctrl+U keep their navigation roles. Unassigned keys never fall through to mpv. Only overrides are stored in `shortcuts.json` in the user data directory.
- **A–B repeat.** By default, press `Ctrl+[` to mark A and `Ctrl+]` to mark B. Playback returns to A and keeps the current paused or playing state. Use More → Navigate and loop → Edit A–B loop to enter both times. The editor and Jump to time accept seconds, minutes and seconds, or hours, minutes and seconds, with up to three fractional digits (e.g. `1:23.450`). The bracket above the timeline also shows subtitle repeats and follows the video into the mini player. Press `Ctrl+L` or use the mini player menu to clear it. A manual jump outside the range, undoing a jump, or changing videos also ends the loop.
- **Music.** Adjust lyric timing in 0.1 second steps or align a line to the current position. Translation visibility applies to lines sharing a timestamp. Choose track or album ReplayGain and adjust the three-band equalizer in Settings. The sleep timer can pause after 15, 30 or 60 minutes or stop at the end of the current item. It is never restored on startup.
- **Lyrics sources.** Open the gear beside Lyrics to choose automatic matching, embedded lyrics, a matching LRC, or a specific file. Automatic matching checks the linked file, numbered CUE lyrics, the audio file’s matching LRC, then embedded text. Preview a different encoding for a text file and apply it to remember the choice locally. Selecting automatic detection removes that file’s override. The originals stay untouched.
- **Multilingual lyrics.** Place a translation directly under a timed line, repeat its timestamp, or put timed translations in `song.zh.lrc`. Add romanization in `song.romaji.lrc` or `song.roma.lrc`. Companion timestamps can differ by up to 250 ms, with a tighter limit for rapid lines.
- **Reading.** The active line comes into focus as the next lines scroll into place. Enhanced LRC such as `[00:05.00]<00:05.00>Morning <00:05.50>light<00:06.50>` fills each timed word progressively on the music page and in white desktop lyrics. Wrapped lines on the music page highlight whole words. Ordinary LRC follows each line. Settings → Music and lyrics controls typography, languages, lyric highlighting, scrolling, follow position and countdowns for known vocal gaps. Turn off smooth scrolling for instant transitions. Scroll manually to read at full contrast with timestamps and use Ctrl+L to resume following.
- **Search and practice.** Press Ctrl+F on the music page to search all three layers, including hidden ones. Use ↑ or ↓ to cycle through matches, Enter to seek a timed line and Esc to close. The shortcut is customizable. Right-click a line to copy text or loop a timed phrase. Seeking, changing timing or source, switching songs or leaving the music page ends the loop. The queue repeat mode stays unchanged.
- **Export.** The lyrics menu saves a new UTF-8 file with the loaded track times, calibrated times or plain text. Both LRC formats include word times and use the Koukei-specific `[romaji]` marker for romanization. Other readers may display this marker as text. Export protects the current source and companion files.
- **Timing.** Click a synchronized line to seek. Right-click any line to align it to the current playback position without seeking. For progressive drift, set the first point when you hear one line and apply the second point when you hear a later line. Pick lines at least five seconds apart. The scale and offset affect lyrics only.
- **Desktop lyrics.** Enable the transparent overlay from the lyrics menu or Settings → Music and lyrics. It follows timed lyrics on Home and while minimized, holds the current line on pause and hides for video or untimed lyrics. Choose one line, the current and next line, or a translation with romanization as a fallback. Font, size, outline, color and width are independent of page typography. White text supports word highlighting. Custom colors stay uniform.
- **Position and lock.** Drag the overlay to move it. Right-click for always-on-top, lock, reset or close. Locking lets clicks pass through to the desktop. Unlock or reset the position from the lyrics menu or settings. Koukei remembers placement per display in `desktop-lyrics-placement.json`.
- **CUE lyrics.** For `disc.flac`, use `disc.lrc` with album timestamps or `disc.02.lrc` with track-relative times for the second track. The cue sheet stem also works for numbered files. Sources and timing are remembered separately for each sheet and track number.
- **Cue sheets.** Open an audio `.cue` file to queue its tracks. Koukei reads `INDEX 01` boundaries in CD frames, including sheets spanning multiple files. FLAC, WAV and modern APE sources with an exact sample count support track-relative seeking. Opening a folder queues the audio files once. Saved M3U playlists use a `#KOUKEI-TRACK:` comment before a cue sheet path to identify a specific track.
- **Experimental gapless playback** is off by default. Preloading follows the queue, shuffle history and repeat mode. A resume point on the next item or stop-after-current prevents preloading. Compatible tracks can share a libmpv timeline. Music → More → Audio information shows the decoded and output rates and whether the next track shares that timeline or is queued separately. Shared output can keep the mixer open across rate changes. Exclusive output reopens the device for a new PCM source rate by default. To keep one stream across rate changes, enable resampling under Music and lyrics. Subsequent tracks use the first negotiated output rate until the stream closes.
- **DSD playback.** PCM conversion remains the default for existing and new settings. In exclusive mode, raw DSD64 through DSD512 target 352.8 kHz PCM. Shared mode follows the Windows mix format. For stereo uncompressed DSF and DFF, select a specific exclusive device in Audio output, then choose **Auto (prefer DoP)** or **DoP only**. Changing the device or switching to shared mode resets this choice. Auto opens a fresh PCM session if DoP negotiation fails. DoP only stops and offers a one-time PCM retry. Audio information shows the original one-bit rate and either the carrier or the conversion rates. Adjacent compatible tracks share a read-only stream. Rate changes require a new session.
- **DoP safety.** Use a DAC known to support DoP at the requested rate. Turn hardware volume down and isolate fixed outputs before first use. An incompatible receiver can play the carrier as noise. A successful Windows format check cannot detect DAC lock. Verify the DAC format indicator before listening. Software volume, mute, speed, ReplayGain and EQ are bypassed during DoP and restored for PCM. Starting muted or at zero software volume prevents passthrough. ASIO Native DSD is outside this output path.
- **Bookmarks and saved loops.** In the main video player's More menu, save the current time or a completed A–B loop. Select an entry to jump, loop, rename or delete it. These entries belong to the local video.
- **Skip intro and credits.** Enter durations from the start and end of a local video. Choose this episode or the recognized series. Resume positions and sleep recovery take precedence over intro skipping. The credits rule applies during normal playback outside a loop. Set either duration to zero to disable it.
- **Two-point subtitle sync.** In the subtitle menu, select an active external SRT, VTT, ASS or SSA track. Enter the original timestamps of two lines and the corresponding video times. Koukei applies a linear correction to a temporary copy. Any track delay still applies separately. Reset timing to clear the correction. A change in the source file's length or modification time also invalidates it.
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

Use `-Part States` to repeat focus transitions with simulated activation events. Use `-Part Foreground` for real switches between Koukei and a test window hosted by the PowerShell launcher. If the taskbar icon flashes, select the Koukei test window once and leave both windows undisturbed for about 25 seconds. The test checks Windows foreground ownership in both directions, keyboard focus, and automatic hiding during playback and pause. Switching pauses if another application takes over. Use `-Part ForegroundVideo` to run just the video portion.

Use `-Part DesktopLyrics` for the native lyric window, synchronized rendering, click-through, placement and switching between music and video. The test saves the overlay pixels without capturing other windows.

Use `-Part MiniAudio` to send Windows media transport requests to the uniquely identified test session. Use `-Part ShellMessages` for taskbar button notifications sent to the test window, checks on the native notification menu and a restore callback. These checks run without physical input. Use `-Part MediaControls` for an attended run with silent test tracks. Follow the prompts to pause, play, skip forward and go back with the physical media keys, the taskbar preview and the notification menu. Restore with the tray icon and pause once more using the taskbar. `-Part MediaKeys` and `-Part ShellControls` run the two stages separately. The attended checks never synthesize input.

Use `-Part Shortcuts` for isolated editor, shortcut routing, layout and playback checks for both music and video. Use `-Part MusicKeys` for an attended keyboard test with three silent local tracks and synchronized lyrics. Activate the test window from the taskbar and press the displayed key once per prompt. The four rounds cover default and remapped bindings on Now playing and Home, including the old Space key after reassignment. Only the requested key in the foreground test window is observed. The test changes bindings in an isolated data directory and verifies the player state after each key.

Run `./tests/Koukei.UI.Tests/Run-WinUIRegression.ps1 -Part Settings -Theme Light` for category navigation, search, responsive settings rows and scroll restoration. Use `-Theme Dark -English` for the English dark theme.

Run `./tests/Koukei.UI.Tests/Run-WinUIRegression.ps1 -Part Subtitles -Theme Dark` for the isolated settings and live subtitle checks. Add `-English` for English resources. The run captures WinUI panels separately from a subtitle-inclusive mpv frame. The native subtitle tests also compare decoded pixels on dark and light fixtures.

Run `./tests/Koukei.UI.Tests/Run-WinUIRegression.ps1 -Part VideoPreferences` for settings, mouse command routing, seek gestures, window minimize and restore, and end-of-queue actions. Lock and audio endpoint changes in this test are simulated.

Run `./tests/Koukei.UI.Tests/Run-WinUIRegression.ps1 -Part VideoAdvanced` for language fallback settings, two episodes with separate external subtitles, transform controls, rendering properties, presentation rate and simulated recovery. Add `-Theme Dark -English` to exercise the English dark theme.

Run `./tests/Koukei.UI.Tests/Run-WinUIRegression.ps1 -Part Hdr -Theme Dark` for monitor detection, live HDR preferences, a simulated SDR transition and mini-player rebinding. The separate native tests read 10-bit and 8-bit DXGI buffers using synthetic PQ and HLG charts. Pixel codes verify the rendered signal. Physical luminance requires a meter.

To regenerate the bundled chart and local 4K60 HEVC Main 10 motion clips, run `python tests/Koukei.Application.Tests/Fixtures/generate-hdr-quality.py --ffmpeg <path-to-ffmpeg> --stress` with a local libx265-enabled FFmpeg. The app itself uses the prebuilt chart. For the optional physical HDR stress test, set `$env:KOUKEI_HDR_STRESS = (Resolve-Path artifacts/hdr-quality/hdr-4k60-detail.mkv).Path` before running the Hdr check. Set `KOUKEI_HDR_INSPECT=1` for a 25-second visual check. The runner logs the transition separately from steady-state playback.

Set `$env:KOUKEI_HDR_ADVANCED='1'` together with the 4K60 stress clip for a live HDR PNG export and matched SDR replays with dynamic peak detection off and on. Logs report application CPU time, frame submissions and decoder/output drop counts. Regenerate the small HDR10+, Dolby Vision configuration, PGS and dark-scene probes with `python tests/Koukei.Application.Tests/Fixtures/generate-hdr-advanced.py --ffmpeg <path-to-ffmpeg>`. The Dolby Vision fixture tests the container declaration only.

With the stress clip set, run `./tests/Koukei.UI.Tests/Run-WinUIRegression.ps1 -Part Hdr -Theme Dark -HdrBursts 5 -FrameTrace Watch` to repeat the transition in one process. Each round opens and closes both metadata probes, starts the 4K60 clip from the beginning and requests fullscreen in the first second. Leave the window undisturbed. A single decoder or output drop fails the run, including drops before the resize. The log separates startup from eight seconds of steady playback. The optional trace writes `hdr-presents-<round>.csv` in the isolated run directory. Compare presentation intervals with sampler stalls and changes in the cumulative frame count. These submissions do not measure physical scanout. Advanced export and SDR checks run once after the final round.

For a same-build comparison on supported NVIDIA hardware, run the stress test with `-GpuBoost Off` and repeat with `-GpuBoost Verify -NoBuild`. Off sets the process-local `Koukei.Video.DisableGpuBoost` AppContext switch. Verify requires a successful device request before fullscreen and at the end of playback, and checks pause, resume, half speed, preset changes and teardown. The final pause lasts ten seconds for external clock sampling. The default `Auto` uses the shipping policy. Check frequency and power separately from the [NVAPI request result](https://docs.nvidia.com/nvapi/group__dx.html). A successful request does not guarantee a particular clock rate.

The same launcher supports these isolated hardware checks with a silent 1080p PQ clip. Use extended desktop with HDR enabled on one screen and disabled on the other for mixed-display coverage. The launcher does not change Windows HDR or put the machine to sleep.

| Part | Procedure |
| --- | --- |
| `HdrDisplays` | Move the playing, paused and mini views between two screens and read the bound DXGI format on each. Add `-FrameTrace Watch` to record Presents and run the two seek controls. |
| `HdrHotplug` | Unplug the secondary screen at `HOTPLUG READY`. The test verifies pause and minimize, restores the window and checks the paused frame. With `-HotplugPointer`, restore the window yourself at `HOTPLUG MINIMIZED`, hover over the video and click Play, then Pause. Reconnect at `HOTPLUG REMOVED`. Both modes verify the output formats, paused position and drop counters. Add `-FrameTrace Watch` for native pause, window state and frame submissions. |
| `HdrRecovery`, `HdrMiniRecovery` | Exercise the coordinator's suspend and resume paths without changing Windows power state. |
| `HdrSleep -FrameTrace Watch` | Suspend Windows at `SLEEP READY`, then wake and unlock. Keep the player visible for 31 seconds to measure frame submission and playback drift. |

Use `-Part MusicSwitch` for the attended rapid navigation check. Hold Ctrl and type L Q L Q. After the next prompt, hold left Alt and type ← L Q ← Q L ←. Finally hold Ctrl and type Q L Q L. The middle round remaps the two tab commands only in the test profile. Left arrow with Alt returns to Home. Check the logged key intervals and the visible pages after the animation settles. For a shorter two-handed check, use `-Part MusicSwitch -MusicSwitchBurst`. Hold left Alt and alternate A ← A ← Q ← Q ← with both hands. A positive `rapidPageChanges` count confirms a return within one page animation interval.

Use `-Part LoopKeys` for the attended video keyboard check. Activate the test window and follow each prompt. First use `Ctrl+[`, `Ctrl+]`, `Ctrl+L`, then `Ctrl+J`, `Ctrl+K`, `Ctrl+U`. Click the center of the mini player when it appears and repeat both sets. The test observes these keys inside the isolated WinUI window and checks markers, loop wraps and cancellation. It never injects keystrokes.

### Audio recovery and waveform checks

The WinUI runner and the xUnit audio device collection share a test-only file lock in the user's temporary directory. A host waits up to 60 seconds before starting its device checks. This prevents a concurrent exclusive-mode test from invalidating the WinUI player's shared stream. A real output failure still fails the WinUI precondition. The normal suite also simulates a lost shared output and verifies both paused and playing retries.

The following opt-in test plays quiet synthetic stereo WAV files. Use Windows build 20348 or newer, a working shared endpoint and the standard x64 test host. The test captures only the test process tree in memory. It does not change the system volume or save recordings. Allow about 80 seconds for the seven cases, including continuous CUE tracks at 44.1 and 48 kHz.

```powershell
$env:KOUKEI_GAPLESS_ACCEPTANCE = '1'
try {
    dotnet test tests/Koukei.Application.Tests/Koukei.Application.Tests.csproj --filter 'FullyQualifiedName~GaplessOutputMatchesUnsplitRecording|FullyQualifiedName~DynamicAppendMatchesUnsplitRecording' --logger 'console;verbosity=detailed'
} finally {
    Remove-Item Env:KOUKEI_GAPLESS_ACCEPTANCE
}
```

The process loopback runs at 48 kHz. The test compares each 100 ms splice window in both channels with uninterrupted playback of the same four-second signal. Sources include eight 44.1 kHz tracks, three 48 kHz tracks and three 96 kHz tracks. It requires zero frame shift, correlation above 0.999 and a peak difference of at most one 16-bit quantization step. It also checks the offset across the entire recording and verifies that both channels reach the expected end within four frames, allowing eight frames of filter ringing. A stop-after-current case checks that removing a prepared successor preserves the tail. With gapless disabled, the test requires a detectable gap and still checks that the preceding track plays to its end.

The player reads exact sample counts from PCM or float WAV, FLAC STREAMINFO, modern Monkey’s Audio (3980–3990), single-track ALAC in MP4 with ordinary packet timing, uncompressed AIFF and mono/stereo integer WavPack with a declared length. It also reads MP3 with valid Xing/Info and LAME-compatible delay metadata and simple AAC/M4A edit lists. Raw AAC-LC ADTS uses whole coded blocks when header scanning fits the read budget. This preserves padding already in the stream. No silence threshold is applied to music.

A timeline can contain up to 1,024 compatible lossless tracks or 64 compressed MP3/AAC tracks. These limits bound header reads and timestamp rounding, respectively. The player reads the headers up front and opens the streams lazily. Integer PCM sources with the same sample rate, channel count and bit depth can share a resampler across codec changes. A packing filter keeps planar and interleaved buffers consistent before the tail padding filter.

Each entry keeps its identity, time and history. Changing the successor cancels the preload and trims the old timeline before the final drain. Dynamic appends refresh the next batch even when its first item stays the same. Native-rate exclusive playback can reuse the device for an append with a verified compatible format. Unknown formats and rate changes require a new negotiation, which can be audible. Enable the fixed output rate to avoid reopening the endpoint on a rate change.

When compatible files of the same format require resampling, the player can start the next decoder on a short tail of the previous track. Both inputs switch at an exact frame on the input and output clocks. The new resampler discards its warm-up after conversion. This path needs normal speed, no audio effects and enough advance notice for the cut (at least 350 ms). Very late edits, short sources, unsupported headers and format changes have no sample-exact guarantee. ReplayGain keeps files separate to apply their tags. Dynamic tests compare both channels across the recording, including the append itself, subsequent edits, transitions and the tail.

#### CUE sample accuracy

The normal test suite decodes CUE ranges through the bundled mpv PCM output without opening an audio device. It compares every sample with the original signal. The two synthetic APE fixtures contain four seconds of 16-bit stereo at 44.1 and 48 kHz. They were generated from `WriteMarker` with `Signal(rate * 4)` and `Signal(rate * 4, 2905)`, encoded with the [Monkey’s Audio SDK](https://www.monkeysaudio.com/developers.html) at Normal compression and decoded back to byte-identical WAV files. The SDK is only used to author the fixtures.

The following optional run needs a default endpoint that supports WASAPI exclusive playback at both rates. It briefly interrupts other audio. Shared mode compares process loopback samples, both edges and splice locations. Exclusive mode verifies the negotiated stream, checks for underruns and compares the final filter's PCM checksums with an independently assembled WAV. The order `231` starts at the second track and wraps to the first. The order `212` plays the second track twice with the first in between.

```powershell
$env:KOUKEI_GAPLESS_ACCEPTANCE = '1'
$env:KOUKEI_EXCLUSIVE_SPLICE = '1'
try {
    dotnet test tests/Koukei.Application.Tests/Koukei.Application.Tests.csproj -p:Platform=x64 --filter 'FullyQualifiedName~CueMatchesAuthoredPcm' --logger 'console;verbosity=detailed'
} finally {
    Remove-Item Env:KOUKEI_GAPLESS_ACCEPTANCE, Env:KOUKEI_EXCLUSIVE_SPLICE
}
```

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

With both fixture variables set, run `dotnet test tests/Koukei.Application.Tests/Koukei.Application.Tests.csproj -p:Platform=x64 --filter FullyQualifiedName~DynamicEncodedAppend` to compare live MP3, AAC, FLAC and ALAC appends with the reference recordings.

The next checks take exclusive control of the default endpoint briefly. Use a device supporting 44.1, 48, 96 and 192 kHz stereo. They compare whole-file and split PCM block checksums before WASAPI, verify one exclusive stream per fixed-rate run and check both exclusive policies. The native policy reopens at the requested rate. The opt-in policy must keep the first rate, report the actual changing source rates, flag resampling, and log one successful exclusive stream negotiation without an underrun. Set the fixture directories to include MP3, AAC and the lossless checks. The 67-track ALAC test compares every PCM block with the original recording. [Windows loopback](https://learn.microsoft.com/en-us/windows/win32/coreaudio/loopback-recording) covers shared output only. Measuring analog continuity in exclusive mode requires separate capture hardware.

```powershell
$env:KOUKEI_EXCLUSIVE_SPLICE = '1'
$env:KOUKEI_LOSSLESS_FIXTURES = (Resolve-Path artifacts/lossless).Path
$env:KOUKEI_GAPLESS_FIXTURES = (Resolve-Path artifacts/codec-fixtures).Path
try {
    dotnet test tests/Koukei.Application.Tests/Koukei.Application.Tests.csproj --filter 'FullyQualifiedName~ExclusiveSpliceChecksums|FullyQualifiedName~ExclusiveEncodedChecksums|FullyQualifiedName~ExclusiveAppendKeepsAllSamples|FullyQualifiedName~ExclusiveRateChangesRespect' --logger 'console;verbosity=detailed'
} finally {
    Remove-Item Env:KOUKEI_EXCLUSIVE_SPLICE, Env:KOUKEI_GAPLESS_FIXTURES, Env:KOUKEI_LOSSLESS_FIXTURES
}
```

#### High-resolution PCM and DSD

Generate quiet stereo fixtures with Python 3 and an FFmpeg executable available on the test machine. Select a unique endpoint name that accepts stereo integer PCM at 192, 352.8 and 384 kHz. The opt-in run briefly takes exclusive control of that endpoint. Use a fresh PowerShell session.

```powershell
python tests/Koukei.Application.Tests/Fixtures/generate-hires.py --ffmpeg ffmpeg --output artifacts/hires/fixtures
$env:KOUKEI_HIRES_FIXTURES = (Resolve-Path artifacts/hires/fixtures).Path
$env:KOUKEI_HIRES_DEVICE = 'ZEN DAC 3'
$env:KOUKEI_EXCLUSIVE_SPLICE = '1'
try {
    dotnet test tests/Koukei.Application.Tests/Koukei.Application.Tests.csproj -p:Platform=x64 --filter 'FullyQualifiedName~HighResolution' --logger 'console;verbosity=detailed'
    ./tests/Koukei.UI.Tests/Run-WinUIRegression.ps1 -Part Queues -Theme Dark
    ./tests/Koukei.UI.Tests/Run-WinUIRegression.ps1 -Part Queues -Theme Light -English
} finally {
    Remove-Item Env:KOUKEI_EXCLUSIVE_SPLICE, Env:KOUKEI_HIRES_FIXTURES, Env:KOUKEI_HIRES_DEVICE
}
```

The exclusive tests check negotiation, underruns, track identities, live append and filter checksums. Separate libmpv PCM file renders compare packed samples byte for byte with the signed 24-bit reference or the continuous DSD recording after conversion. Proving end-to-end PCM identity requires an independent digital capture at the hardware boundary.

For opt-in DoP acceptance, isolate all analog outputs including fixed line outputs, remove headphones, turn hardware volume down and connect the selected DoP-capable DAC. Set the three environment variables above after generating the fixtures, then run the following in a dedicated PowerShell session. The indicator sequence plays DSD64, DSD128 and DSD256 in order, about 20 seconds each. For a separate confirmation dialog before each 30-second stage, also set `$env:KOUKEI_DOP_PROMPT = '1'`. Record the receiver's format independently. On the [ZEN DAC 3](https://ifi-audio.com/wp-content/uploads/2024/04/ZEN-DAC-3-User-Manual_Ver1.0-1.pdf#page=5), expect cyan, cyan and red.

```powershell
$env:KOUKEI_DOP_CHECK = (New-Item -ItemType Directory -Force artifacts/dop).FullName
$env:KOUKEI_DOP_LEDS = '1'
dotnet test tests/Koukei.Application.Tests/Koukei.Application.Tests.csproj -p:Platform=x64 --filter 'FullyQualifiedName~.DoP' --logger 'console;verbosity=detailed'
```

## Media services

Common libmpv bindings and the D3D11 renderer come from the independent `LibMpv.Managed` package, pinned to `0.1.0-preview.6`. The standard upstream mpv 0.42.0 runtime comes from `LibMpv.Managed.Native.WinX64` version `0.42.0-preview.2`. `Koukei.Mpv` contains player-specific sessions, metadata/artwork policies and runtime selection. Koukei no longer maintains a native engine fork, private ABI exports, native patches or a native build workflow.

`NuGet.Config` maps both packages to the checked-in `dependencies/nuget` feed. It includes exact source snapshots and SHA-256 manifests, so building Koukei does not require a sibling checkout or an unpublished remote package. Editable library code and the standard runtime's build recipe live in the separate [LibMpv.Managed repository](https://github.com/AliceClock/LibMpv.Managed). After changes there, use `scripts/update-managed-mpv-package.ps1 -SourcePath <checkout>` and `scripts/update-native-mpv-package.ps1 -SourcePath <checkout> -Artifacts <native-build-output>` to update the pinned packages. The corresponding `validate-*-mpv-package.ps1` scripts verify them. These commands do not publish packages. Bump the package version and matching project pin when distributing a new revision.

Stereo DSD timelines use the standard [libmpv read-only stream API](https://github.com/mpv-player/mpv/blob/v0.42.0/include/mpv/stream_cb.h) through the managed package's export resolver. The session registers opaque album IDs, opens one source at a time and repacks DSF blocks into a seekable DSDIFF stream in memory. libmpv handles decoding and PCM conversion. For DoP, Koukei first probes the native libmpv 32/24 exclusive format. If only 32/32 works, a seekable in-memory RF64 view presents the same left-aligned DoP words as stereo s32. Both paths require an exact carrier rate and matching source and output formats while paused. A change in DSD rate ends the shared timeline.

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
