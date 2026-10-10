# 音频播放页实现与验证

## 实现

- `Koukei.UI/Pages/AudioPlayerPage.xaml(.cs)`：主内容区播放页，复用 PageScaffold、PlayerSeekBar、主题和全局队列。宽屏两栏；内容宽度小于 960 或页面高度小于 640 时采用小封面、歌词和底部控制区。次要播放命令进入更多菜单。
- `Koukei.UI/Services/AudioPlayerSession.cs`：悬浮栏与播放页共享事件合并、进度投影、拖动预览、定位和音量防抖；页面没有自己的播放计时器。MainWindow 移除旧展开覆盖层，保留悬浮栏样式。
- `AudioPlayerPageModel`、`AudioLyricsPreferenceStore` 与 `AudioLyricsPreferencesBus`：歌词加载、文件身份检查、偏好读写。库内按实际播放文件保存，库外按规范化音频路径原子写入配置目录；属性页共用该入口。
- `20260926090000_AudioLyricsPreferences`：仅增加两个偏好字段，保留数据和迁移链。验证使用隔离数据库，没有删除或重建用户数据库。
- 主题颜色均复用 ThemeResource，新增静态尺寸 token `KoukeiAudioPageCompactArtworkSize`（64）。中英文资源齐全；沿用 Light、Dark、High Contrast 资源。歌词当前行有指示条与字重，图标按钮具备自动化名称和提示，保留键盘操作与焦点恢复。

## 2026-09-26 验证记录

- WinUI x64 Debug 编译通过。现有 MediaDetailPage 仍有 WMC1506 绑定警告。
- Core 歌词、数据库迁移、专辑规则测试：35 项通过。
- 音频页、歌词偏好及导航等定向 UI 非自动化回归：19 项通过。
- UI 非自动化全量回归：315 项通过、3 项失败。失败为 `OwnedWindowContractTests.Secondary_windows_are_owned_by_the_main_window_without_becoming_embedded_controls`、`UiContainerFoundationContractTests.Dialogs_use_the_shared_dialog_scaffold_without_fixed_minimum_widths`、`MetadataScraperUiContractTests.Grid_and_list_items_expose_the_same_metadata_and_people_commands`，分别涉及现有导入窗口、元数据对话框与媒体库菜单契约。
- 测试包括歌词显式来源优先级、自动匹配、正负偏移、失效文件、不同文件版本独立保存、库外原子写入、取消及过期文件选择结果、迁移保留历史数据与外键、页面导航与订阅结构检查。
- 隔离测试库实际运行确认：专辑播放、缺失文件提示、进入播放页隐藏悬浮栏、歌词跟随、全局队列开关、换曲更新页面、返回专辑后恢复悬浮栏且播放继续。

## 尚未完成的实机验收

窗口自动化存在状态刷新延迟和拖动尺寸不生效，不能据此宣称全部视觉组合通过。480×520 最小窗口、三种主题、中英文、100%／150%／200% 文本缩放及完整键盘操作矩阵仍需补充。实机检查使用较早的测试构建；最后的页头合并、±15 秒文字、Esc 队列优先和焦点修正在最终构建中已编译，尚未全部重新实机检查。

构建与测试日志保存在 `artifacts/audio-page-build-final.log`、`artifacts/audio-page-core-final.log`、`artifacts/audio-page-ui-complete.log`，TRX 保存在 `artifacts/test-results/`。
