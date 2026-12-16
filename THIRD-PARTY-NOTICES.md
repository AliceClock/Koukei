# Third-Party Notices

Koukei uses the following third-party media components:

- LibMpv.Managed 0.1.0-preview.3: the independent managed libmpv wrapper and D3D11 renderer, licensed under Apache-2.0. Native declarations follow upstream client/render headers under their ISC notices. The license and notice ship in `licenses/LibMpv.Managed.LICENSE.txt` and `licenses/LibMpv.Managed.NOTICES.txt`; the pinned package includes a matching source snapshot. See [LibMpv.Managed](https://github.com/AliceClock/LibMpv.Managed).
- LibMpv.Managed.Native.WinX64 0.42.0-preview.2: unmodified upstream mpv 0.42.0, built in LGPL mode with LGPL v3 FFmpeg, libplacebo, FreeType, FriBidi, HarfBuzz, libass, zlib-ng, dav1d and MIT-licensed LuaJIT. D3D11 shader compilation uses shaderc, glslang, SPIRV-Cross, SPIRV-Headers and SPIRV-Tools. The matching source archive and build recipe are bundled at `libmpv-notices/corresponding-source.tar.xz`; individual component notices are under `libmpv-notices/licenses`. `runtime.sha256`, `corresponding-source.tar.xz.sha256` and `sources.lock.tsv` identify the distributed binary and source. Native build maintenance belongs to the independent library; there are no Koukei-specific native patches or exports. See [upstream Copyright](https://github.com/mpv-player/mpv/blob/v0.42.0/Copyright) and [independent runtime instructions](https://github.com/AliceClock/LibMpv.Managed/blob/main/native/README.md).

Playback, metadata and artwork all use libmpv. Koukei does not separately bundle FFmpeg.AutoGen or the FFmpeg.LGPL NuGet runtime; FFmpeg remains a linked dependency of the libmpv build above, with its corresponding notices and source obligations.

The corresponding license texts and source information are available from the package authors:

- https://ffmpeg.org/legal.html
- https://github.com/mpv-player/mpv
- https://mpv.io/installation/

## Fonts

Koukei uses **HarmonyOS Sans SC** for Chinese text. Copyright 2021–2025 Huawei Device Co., Ltd. All Rights Reserved. The unmodified Regular, Medium and Semibold files from [Huawei](https://developer.huawei.com/consumer/cn/doc/design-guides/font-0000001828772001/) are bundled under the HarmonyOS Sans Fonts License Agreement. The copyright notice and full agreement accompany the fonts in `Assets/Fonts/LICENSE-HarmonyOS-Sans.txt`.

The following fonts use the SIL Open Font License 1.1. Their licenses ship alongside them in `Assets/Fonts`.

- Nunito (variable, `Assets/Fonts/Nunito-VF.ttf`), Copyright 2014 The Nunito Project Authors — https://github.com/googlefonts/nunito
- Inter (variable, `Assets/Fonts/Inter-VF.ttf`), Copyright 2020 The Inter Project Authors — https://github.com/rsms/inter
