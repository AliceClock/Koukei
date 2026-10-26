# corresponding-source 精简与重建验证

2026-10-13：已生成通过验证的本地精简候选包，原 Release 资产、运行 ZIP、应用当前 DLL 和恢复清单保持不变。

## 结果

| 项目 | 原包 | 精简候选包 |
|---|---:|---:|
| 压缩字节数 | 825,884,037 | 530,953,849 |
| 十进制 MB | 825.88 | 530.95 |
| 解压文件内容字节数 | 2,974,402,462 | 1,959,076,873 |

压缩包减少 294,930,188 字节（35.71%）。候选包位于 `artifacts/native-mpv/source-compact/corresponding-source.tar.gz`，SHA-256：

```text
84a709f14a397eed3b36141c39affed226a93fca1599cdbce50db3e18b659eba
```

本次没有替换已有发布资产。后续发布宜使用新的源码资产名称或版本，保留原始完整包和哈希作为既有二进制的历史来源。

## 删除与保留边界

- 删除重复 Cargo registry（原包约 538 MB 的文件内容）；保留完整 vendor，255 个包的 `.cargo-checksum.json` 文件哈希及 Cargo.lock 包哈希全部核对。
- 删除 Rust `target`（构建卷约 265 MiB）和其他 Git 忽略的编译产物、Git 元数据、空占位目录、Python 字节码、编辑器备份及源码包中过时的 runtime-release.json。
- 删除 Opus `dnn` 中 21 个未跟踪的模型复制文件；逐文件核对它们与保留的固定哈希模型输入包中的内容完全一致。原模型包、权重输入及恢复复制步骤仍保留。
- 保留 Git 跟踪的补丁后源码、接口、文档和测试数据；不按大小或文件后缀裁剪源码。LLVM/MinGW 源码仍保留。
- 保留原始非 Git 下载源码包及其下载哈希，重建时本地展开，不需要重新下载这些依赖。
- 保留展开后的 Meson 子项目，仅删除重复 packagecache。离线重编译发现 Highway 即使 `tests=disabled` 仍配置 Googletest，因此完整保存其展开后的源码及 Meson overlay。
- 保留许可证和版权声明；忽略目录中的额外辅助声明放入 `supplemental-notices`。

LGPL 对完整对应源码的范围包含模块源码、接口定义，以及控制编译和安装的脚本，不能只保留 mpv 主源码。上述裁剪按这个边界保留材料。[LGPL 2.1 原文，第 0、1、4 节](https://opensource.org/license/lgpl-2-1)。本报告记录材料与构建验证，不将文件名检查等同于对所有发布义务的独立法律审计。

## 重建隐患与修复

1. 原包中的源码链接指向 `/native-work` 绝对路径：改为包内相对链接，校验目标确实存在且未逃出包。
2. Cargo vendor 配置在后续 Git reset 中被清除：普通构建的 subrandr 空补丁步骤不再追加 reset；vendor 配置使用相对路径。源码重建不重放补丁或 Git 操作。
3. libiconv、libopenmpt 和 Opus 模型只存于下载目录：快照重建入口先按原下载哈希校验，再本地安全展开并设置正确 SOURCE_DIR。
4. Opus 没有 Git 时必须有 package_version：从实际构建 checkout 导出。FFmpeg 的 FF_VERSION 同样导出，保留原版本。
5. MuJS 没有 Git 时把源码目录名当版本，导致 mpv 要求的 `>=1.0.0` 检查失败：导出原构建版本 `1.3.8-25-gd6432cd`，重建时通过 Make 变量传入，不修改上游 Makefile。

`source-manifest.json` 保存逐文件 SHA-256、相对链接、组件名单与可重建的模型复制项；`original-build-manifest.json` 保存原二进制的构建来源。包内 `koukei-build/SOURCE_README.md` 和 `rebuild-source.sh` 提供重建说明与入口。

## 已完成验证

- 最终压缩包 SHA-256、99,316 个条目、重复条目/路径逃逸/缺项检查通过；其中清单覆盖 99,315 个源码文件或链接，清单本身为另一个条目。
- 全新目录重新解包：逐文件和链接验证通过；最终包内重建准备、非 Git 输入展开、CMake 配置及 MuJS 版本注入通过。
- 原包 1,108 份许可证文件的内容哈希在候选包中均有保留，没有缺失；原构建清单中的组件没有缺失。非 Git 输入包保持原始下载哈希，其内部许可证随完整源码压缩包保留。
- 无网络、无 registry 的 Cargo 完整图解析通过：251 个解析包，其中 242 个来自 vendor，9 个来自工作区；全部 255 个 vendor 包仍独立通过校验。
- 在隔离 Docker 卷中，不挂载原构建源码、关闭网络，从快照重编译所有播放包与 libmpv 成功。仅编译器工具链复用了固定版本的原构建产物；其源码也包含在候选包中。
- 原构建与重编译的配置比较：mpv 132 个、FFmpeg 基础配置 787 个、组件配置 2,335 个功能宏，共 3,254 个，差异为零。
- 重编译 DLL：Windows 加载、ABI v1、错误和空输出检查、WARP 与真实 GPU 的独立 D3D11 引用跨 VO 重建和销毁检查通过；真实托管 NativeIntegration 3/3。
- 当前已发布运行库清单与 DLL 哈希再次验证通过，未被候选 DLL 替换。原生 Python 语法与 `git diff --check` 通过。

重编译 DLL SHA-256 为 `ae8aa33081818b3169222b505635b8f9ecce7a0787d2b7b522fd1368ac41ea9a`，与原发布 DLL 不同；不声称字节可复现。

## 证据与持续检查

- `artifacts/native-mpv/source-compact/`：候选源码、哈希、source-manifest、原包许可证对比、功能配置对比、源码归档验证和重编译 DLL 的三个原生验证报告。
- `.benchmark/native-acceptance/source-compact-*.log`：离线重编译、最终包解压/配置、Cargo 图和托管原生集成日志；XML 为 `source-compact-native-integration.xml`。
- 普通原生打包已迁移到 `source_archive.py`；原生 CI 新增 `verify_source_archive.py`，拒绝缺项、重复项、损坏文件、危险链接及重复 registry/target。

尚未执行全新编译器工具链的第二次完整洁净构建或 GitHub Actions 运行；完整重建入口仍需网络安装固定日期的 Rust 工具链二进制和首次获取容器。本次已验证的源码快照播放依赖重编译全程关闭网络。界面和设备实机验收继续按用户要求延后。
