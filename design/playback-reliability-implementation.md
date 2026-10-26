# 播放可靠性实现记录

本次保留音频服务、视频服务和 PlaybackCoordinator，未修改真实用户数据库，也没有数据库迁移。

## 已实现的代码

- 播放激活统一取消代次，选片、停止、重播在等待播放锁前取消旧加载；EOF 按会话/代次过滤并去重。末项保留 Stopped 和队列身份，再次播放重载文件。
- 队列播放、删除、移动改为 QueueEntryId；多分段按整个 VersionSequenceId 分组移动。同组目标不移动，跨组插入到组边界。删除非当前项不会取消当前激活。
- 失败后的音量、静音、速度保留到重试；同会话元数据更新保留控制请求。定位、暂停和速度通过协调器检查预期 SessionId；视频延迟还检查 QueueEntryId。
- 主 HWND 拥有唯一 SMTC 会话，系统播放/暂停/停止、上一项/下一项、定位、速度、随机和循环走协调器。系统继续播放使用后台激活意图。音频元数据、外部/内嵌封面和时间轴更新；关闭退订。libmpv 设置 media-controls=no，并移除重复硬件媒体键入口。
- 自动/软件硬解偏好存入用户数据文本文件，默认自动；显示实际硬件解码器。视频音频延迟、字幕延迟按媒体/版本/分段身份保留，同项重播和输出重建保留，切换项目归零。
- 电源请求按实际 Playing 状态更新：音频和最小化视频保持系统运行，可见视频还保持显示。暂停、停止、失败和关闭释放请求。休眠回调只投递事件；恢复暂停加载后还原位置、控制、轨道和同步值，再恢复原播放意图；新选择/停止取消恢复，已开始播放的项目不重复记历史。
- 设备列表独立通知、重复枚举合并、打开的设备选择器刷新并标识失效设备。截图返回路径和打开位置操作；轨道加载失败与无轨道区分。无封面媒体清空封面与氛围图。视频最小尺寸采用 360×240 DIP，并按 DPI/工作区约束窗口。
- 合并视频 Dispatcher 更新，缓存队列投影，抑制重复输出通知；有限量原生日志，事件溢出重读状态，事件线程失败进入 Failed。
- SafeHandle 和独立 UI lease 已接入新的原生获取接口；启动及创建 libmpv 会话验证 ABI。旧运行库会显示明确的不匹配错误。

新增界面复用现有 Koukei 主题、InfoBar 和中英文本资源，保留键盘及自动化名称。未新增品牌 token；视觉、High Contrast 和实际缩放效果仍需实机检查。

## API 迁移

`IPlaybackService` 的排队控制支持预期 SessionId，延迟 setter 还要求当前 QueueEntryId。调用方不得保存队列数组下标用于异步点击/拖动。`IVideoPlaybackService` 截图返回保存路径，换链事件必须通过 `AcquireReference()` 获取 lease，并结合 SessionId/OutputGeneration 验证。不得缓存原有借用的 swapchain 指针。

`VideoPlaybackState` 新增 Idle/Loading/Playing/Paused/Stopped/Failed、请求硬解模式、实际硬件解码器和两项延迟。恢复快照属于协调器内部，不作为数据库或跨启动队列状态。

## 当前交付边界

**新 DLL 与原生预发布已完成，界面实机验收按用户要求延后。** [libmpv-koukei-v1.0.0](https://github.com/AliceClock/Koukei/releases/tag/libmpv-koukei-v1.0.0) 包含对应源码、符号、许可证和构建记录；固定 URL/SHA-256 的下载恢复已成功，仓库运行库清单与 DLL 哈希再次校验通过。暂不作为完成全部实机验收的正式版本。详见 [原生构建说明](../build/native-mpv/README.md) 和 [本轮验收记录](native-acceptance-2026-10-13.md)。

2026-10-13 验证：Application 非设备回归 379/379（其中播放专项最新 33/33），UI 非自动化回归 152/152；最新 WinUI 编译 0 警告、0 错误。Python 构建脚本语法、PowerShell 恢复脚本语法、原生 patch 与固定提交匹配、洁净 recipe 准备步骤和下载哈希检查通过。旧 DLL 被 ABI 检查拒绝是预期结果。

纯托管回归使用 `.benchmark/playback-tests/temp` 中的隔离目录，日志保存到 `.benchmark/playback-tests/`。不能用这些结果代替 libmpv/WASAPI、D3D11 COM 引用或设备验收；历史 README 的旧计数不属于本轮结果。

新 DLL 的 Windows ABI、错误与空输出检查、WARP/真实 GPU 的独立 D3D11 引用跨 VO 重建和销毁检查通过；真实 libmpv 集成 3/3、WASAPI 集成 10/10，新运行库 WinUI 编译 0 警告、0 错误。

仍需完成：首次 CI 执行、完整原生并发竞态矩阵、设备/睡眠交错与轨道缺失的界面实机验收、系统媒体键和各主题/缩放检查、干净 Windows 10/11 环境及第二次洁净构建比较。无缝播放、ReplayGain/EQ、音频章节/CUE、跨启动队列恢复和高级字幕样式继续延后。
