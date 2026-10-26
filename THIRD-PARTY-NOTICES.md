# Third-Party Notices

Koukei uses the following third-party media components:

- mpv / libmpv: the Koukei ABI v1 build based on mpv 3f1b23abd is configured with GPL/nonfree disabled and excludes GPL-only dependencies. The Windows-validated [v1.0.0 native pre-release](https://github.com/AliceClock/Koukei/releases/tag/libmpv-koukei-v1.0.0) includes corresponding source, patches, licenses, symbols and build provenance; its linked FFmpeg reports LGPL v3 or later. Full UI/device acceptance and a second clean build comparison remain pending. The original DLL's full dependency provenance is unknown. Upstream provides an LGPL v2.1 or later build mode; actual linked dependencies and corresponding source determine redistribution terms. See [upstream Copyright](https://github.com/mpv-player/mpv/blob/master/Copyright), [LGPL license](https://github.com/mpv-player/mpv/blob/master/LICENSE.LGPL), and [native build instructions](build/native-mpv/README.md).
- FFmpeg.AutoGen 8.0.0.1, licensed under the MIT License, provides the managed FFmpeg bindings used by Koukei.Ffmpeg.
- FFmpeg.LGPL 20251118.1.0 distributes the dynamically linked FFmpeg 8 native libraries used by Koukei.Ffmpeg under the LGPL v3 or later.

The corresponding license texts and source information are available from the package authors:

- https://github.com/Ruslan-B/FFmpeg.AutoGen
- https://github.com/BtbN/FFmpeg-Builds
- https://ffmpeg.org/legal.html
- https://github.com/mpv-player/mpv
- https://mpv.io/installation/

Koukei bundles the following fonts, both licensed under the SIL Open Font License 1.1. The license texts ship beside the fonts in `Assets/Fonts`:

- Inter (variable, `Assets/Fonts/Inter-VF.ttf`), Copyright 2020 The Inter Project Authors — https://github.com/rsms/inter
- Noto Sans SC / 思源黑体 (variable, `Assets/Fonts/NotoSansSC-VF.ttf`), Copyright 2014-2021 Adobe — https://github.com/notofonts/noto-cjk
