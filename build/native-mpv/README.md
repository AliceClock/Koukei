# Koukei libmpv ABI v1

当前状态：ABI v1 运行包已通过 Windows 原生验证，并发布为 [libmpv-koukei-v1.0.0 预发布](https://github.com/AliceClock/Koukei/releases/tag/libmpv-koukei-v1.0.0)。`runtime-release.json` 已固定下载 URL、ZIP SHA-256、构建清单和 DLL 哈希；从公开 Release 下载恢复并校验成功。原始 DLL 缺少扩展导出，不能用于本次托管端实现。界面实机验收由用户明确延后，预发布暂不提升为正式版本。

## 构建与分发

1. 在能运行 Linux 容器的环境执行 `.github/workflows/native-mpv.yml`，不填写 release_tag 时仅生成构建产物。镜像 digest、winbuild 提交、mpv 提交、依赖提交和下载哈希位于 `sources.lock.json`。
2. `prepare.py` 覆盖上游默认配置：通用 x86-64、Clang/MinGW、关闭 GPL/nonfree 选项及 GPL-only 依赖，启用 Vulkan loader DLL，并使用 libmpv 专用打包目标。Rust 工具链和 Cargo 依赖单独锁定。`resolve-lock.py` 仅供维护者有意更新锁文件，CI 不运行它。
3. `package.py` 验证导出和非系统依赖闭包，收集 DLL、符号、许可证、补丁、完整构建清单和对应源码。Windows 作业验证 ABI、无输出状态和 D3D11 WARP 引用跨 VO 重建/销毁后仍能 QueryInterface 和 Release，成功后 `finalize.py` 写入验证标记和最终 SHA-256。
4. `release_tag` 必须为 `libmpv-koukei-vX.Y.Z`，只能向 `AliceClock/Koukei` 发布。流程创建**预发布**资产；实机验收记录完成后才能转正式版本。将生成的 `runtime-release.json` 纳入同一应用版本，再运行 `scripts/restore-mpv-runtime.ps1`。
5. 普通测试入口 `scripts/test.ps1` 和应用发布都会检查运行包清单。直接运行隔离的纯托管测试不等于运行包验证。

2026-10-13 本机 Docker 构建完成：固定 digest 镜像、LLVM/Clang/MinGW、播放依赖及 libmpv 专用目标均已构建。Release 附带运行包、Vulkan loader、符号、许可证、对应源码、补丁、构建记录、依赖锁文件及验证报告。Windows ABI/错误/空输出检查、WARP 与 RTX 4070 SUPER 的独立 D3D11 引用跨重建和销毁验证通过；真实 libmpv 集成 3/3、WASAPI 集成 10/10。首次 GitHub Actions 执行及第二次洁净构建尚待验证，不声称字节可复现。详见 [验收记录](../../design/native-acceptance-2026-10-13.md)。

## 原生扩展契约

源码打包采用 `source_archive.py`：保留补丁后的完整源码与 Rust vendor，去掉重复 registry、编译输出与空目录；提供相对源码链接、逐文件校验清单和快照重建入口。非 Git 依赖的锁定原始压缩包保留，重建时校验并展开。具体范围和命令见 [源码包说明](SOURCE_README.md)。

`mpv_koukei_runtime_api_version()` 返回 1。`mpv_koukei_acquire_display_swapchain(ctx, out)` 先清空 out，参数错误返回 `MPV_ERROR_INVALID_PARAMETER`，未初始化返回 `MPV_ERROR_UNINITIALIZED`。当前无视频输出时成功并返回空引用；不支持该功能的 VO 返回 `MPV_ERROR_UNSUPPORTED`。

实现以 mpv 客户端锁保护 MPContext/VO 生命周期，再通过 `vo_control` 同步到 VO 线程，对 D3D11 composition swapchain 执行 AddRef。成功的非空引用归调用方，调用方必须 Release。原有 display-swapchain 属性继续保持原语义，不用于托管 UI 绑定。

托管端 `SwapChainReference` 为 SafeHandle，每个 UI 排队回调持有独立 lease，同时捕获 SessionId 和输出代次。入队失败、过期、替换、解绑和关窗都释放引用。销毁先在专用生命周期锁内使输出失效，释放锁后等待事件线程，再销毁 native handle。UI 订阅者在生命周期锁外调用。

## 恢复与回退

恢复脚本只接受固定版本 Release URL 和 SHA-256，先在仓库内暂存、校验，再替换 `native/mpv/win-x64`。旧目录保留为 `win-x64.previous`。配置子目录随替换保留。恢复失败不应改动有效运行包。

回退必须同时回退应用、`runtime-release.json` 和对应运行库；旧应用与 ABI v1 DLL 的组合也必须重新验证。完整源码、许可证和符号应与二进制版本一起长期保存，不能只发布 DLL。

## 必须补做的验收

- Windows 10/11 干净环境的加载、WASAPI、实际硬解/软件回退与 Vulkan 非系统依赖。
- UI 队列积压、获取引用与关闭并发交错；原生持有旧引用跨 VO 重建/销毁已通过 WARP 和真实 GPU 验证。
- 缩放、全屏、PiP、设备热插拔、休眠、SMTC 和耳机媒体键。
- Light/Dark/High Contrast、键盘、窄窗口、200% 缩放。
- 两次洁净构建及 SHA-256 对比；记录产物来源和实机结果后再提升 Release。
