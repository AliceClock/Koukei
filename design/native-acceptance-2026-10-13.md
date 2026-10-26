# Koukei 原生运行库与实机验收记录

## 环境与构建

- 系统：Windows 11 专业工作站版，10.0.26200。
- GPU：NVIDIA GeForce RTX 4070 SUPER，驱动 32.0.16.1664；另有 USB Mobile Monitor Virtual Display。
- Docker：29.6.2，Linux x86_64。容器 digest 和完整依赖提交见 `build/native-mpv/sources.lock.json`。
- mpv：`3f1b23abd07464b95f2260880f85a57ea02e641e`，Koukei 扩展 ABI v1。
- 本次构建使用独立 Docker volume `koukei-native-abi1-20261013`，完整 LLVM 和 Clang/MinGW 工具链已安装。
- 首次构建遇到上游清理脚本要求跟踪分支的问题，已改为保留构建证据；xz 下载遇到一次 TLS 中断，重试成功，锁定提交未改变。
- 当前状态：新 DLL、依赖闭包、源码与符号打包、Windows 原生验证及 Release 发布已完成。构建中修复了上游清理步骤、固定 GIT_RESET 提交、重复补丁执行、ABI 声明顺序及 ANGLE 扩展常量兼容问题。

## 发布与恢复

- 预发布：[libmpv-koukei-v1.0.0](https://github.com/AliceClock/Koukei/releases/tag/libmpv-koukei-v1.0.0)，14 个上传资产（另有 GitHub 自动生成的两个源码资产）。保持 Pre-release。
- 运行 ZIP：128,493,650 字节，SHA-256 `dbf9b42183d8afae0f90d47a5d0e9629985e42ce237deb87a2961820a904debe`。
- `libmpv-2.dll`：101,558,272 字节，SHA-256 `f8a8c83146da1f43e4507f616081f66b1e6c1f78db3d029b2fec500c1ba11c92`。
- 对应源码、构建记录、符号、许可证、Vulkan loader、补丁、依赖锁文件及三个原生验证报告均已随 Release 保存。
- `build/native-mpv/runtime-release.json` 已固定公开下载 URL 和哈希。恢复脚本从 Release 下载、验证并替换 `native/mpv/win-x64` 成功；再次运行 `scripts/validate-mpv-runtime.ps1` 通过。旧运行库保留在 `win-x64.previous`。
- 发布页面证据：`.benchmark/native-acceptance/release-published.png`；下载恢复日志：`release-restore.log`。

## 已确认结果

- 原始 DLL 缺少 ABI v1，启动时显示“播放运行库不兼容”和恢复入口；隔离实例没有打开真实用户数据库。
- Application 非设备回归 379/379，播放专项 33/33；UI 非自动化回归 152/152。
- 最新 WinUI 编译 0 警告、0 错误。构建 Python 脚本语法检查通过。
- 新 DLL 的 Windows 加载、扩展 ABI v1、无输出、无效参数、未初始化状态检查通过。
- D3D11 composition 的 WARP 与 RTX 4070 SUPER 两种输出各持有 17 个独立引用，跨尺寸调整、停止销毁 VO、重新加载重建 VO、销毁 mpv 后仍可 QueryInterface/AddRef/Release；两种验证均通过。报告位于 `artifacts/native-mpv/verification-*.json`，均记录实际 DLL SHA-256。
- 新 DLL 的真实托管 NativeIntegration 3/3；真实 WASAPI DeviceIntegration（排除指定硬件 DeviceAcceptance）10/10，包括共享输出、控制值与输出重建，以及独占实际格式成功或明确失败后共享重试。共享输出格式不证明物理 DAC 能力或 bit-perfect。
- 新运行库 WinUI 编译 0 警告、0 错误；日志为 `.benchmark/native-acceptance/ui-new-runtime-build.log`。真实原生与 WASAPI 结果分别为 `native-integration.xml/.log`、`wasapi.xml/.log`。
- 所有测试媒体和实例数据位于 `.benchmark/native-acceptance/`。

## 尚未确认的项目

- UI 队列积压及获取引用与关闭的并发交错，完整原生竞态矩阵。
- 实际视频画面、硬解与回退、PiP、全屏、队列、延迟、截图、窗口关闭。
- SMTC 元数据、时间轴、系统操作与耳机媒体键。
- 电源请求、真实休眠/唤醒、设备热插拔及交错操作。
- Light/Dark/High Contrast、键盘、窄窗口与 200% 缩放。
- 干净 Windows 10/11 环境、指定 HiFi 设备支持率。
- 首次 GitHub Actions 完整执行（本次实际构建在本机固定 digest 的 Docker 容器中完成）。
- 第二次洁净构建和字节比较。

2026-10-13 用户明确选择“稍后做界面验收”，因此本轮不继续占用前台进行这些项目，也不将它们计入通过结果。隔离实例启动和测试数据准备不能证明实际视频画面或系统控制已通过。未验证项目不得作为验收通过；预发布不等于正式硬件验收完成。`hardware_acceptance` 保持 false；第二次洁净构建比较前不声称字节可复现。
