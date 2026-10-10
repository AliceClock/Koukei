# InfoBar 统一：实施与验收记录

日期：2026-09-11。基于任务开始时工作区实施，保留已有未提交修改；没有新增数据库结构、业务接口、系统通知或用户设置。

## 已实现

- 全部现有 28 个 InfoBar 使用共享 `KoukeiInfoBarStyle`，明确声明操作反馈、持续状态、进度、确认或建议语义。覆盖导入、管理、媒体库、首页、详情、播放列表、设置和相关弹窗。
- 共享样式复用 `KoukeiRadiusControl` 和系统焦点，保留 WinUI 原生模板、语义图标、严重程度颜色及 High Contrast 边界；不设置固定高度或覆盖原生背景。
- `InfoBarFeedback` 统一消息发布、操作版本、关闭、计时及焦点恢复；`InfoBarFeedbackState` 是不依赖窗口的策略模型。
- 普通／成功且不带操作或自定义内容的反馈使用 5 秒有效阅读时间。鼠标位于提示上、提示内有键盘焦点、所属窗口不在前台时暂停；警告、错误、带操作的反馈和持续状态不自动消失。
- 同一操作更新原消息，重试结果可解除该操作的旧错误；不同操作的普通反馈不覆盖警告或错误，同级保留最近结果，不排队。
- 相同消息不重新计时或重复打开；新操作或真实内容变化可以再次显示。旧请求版本不能覆盖新请求结果，卸载后旧请求失效。
- 局部可关闭的状态提示记住用户关闭的内容，相同状态刷新不立即重开；状态解除或内容变化后可以重新显示。必填校验、进度等保留不可关闭语义。
- InfoBar 本体在关闭时折叠；单条提示的 Scaffold 同步收起提示槽及专属间距。设置页外层残留间距、识别视图通知行间距同步调整。
- 导入的混合通知区继续分别展示分析阶段、来源处理命令、读取进度和结果摘要，不以 StatusInfoBar 的开关控制整个区域。海报页提示仍位于虚拟化列表头部。
- 保留现有 AutomationId、ActionButton 和业务关闭回调。反馈不抢焦点，键盘关闭后返回可见控件；继续使用原生无障碍通知，没有叠加重复的主动播报。
- 分散的操作提示发布接入统一控制器；异步生产者使用操作范围，周期性草稿保存使用稳定消息身份，恢复成功清除对应失败。新增通用提示标题同步中英文。

## 主要文件与资源

- `Koukei.UI/Controls/InfoBarFeedback.cs`：原生控件附加行为及反馈适配器。
- `Koukei.UI/Services/InfoBarFeedbackState.cs`：优先级、去重、版本、显示时长策略。
- `Koukei.UI/Resources/ControlStyles.xaml`：共享和默认 InfoBar 样式。
- `PageScaffold`、`KoukeiDialogScaffold` 增加兼容默认值的 `IsNoticeVisible` UI 属性，已有业务 API 不变。
- 几何资源集中于 `Koukei.Theme.xaml`：`KoukeiInfoBarLocalMargin`、`KoukeiInfoBarSectionMargin`、`KoukeiInfoBarBottomMargin`；未新增颜色资源。
- 新增 `InfoBarFeedbackTests`、`InfoBarContractTests`，扩展现有管理窗口测试验证反馈行为。

鼠标暂停使用窗口客户区内、经 DPI 换算的位置检查。这也覆盖提示在静止鼠标下出现、或控件在指针进入时暂时不可交互的情况。仅在可自动收起的提示显示期间运行轻量计时检查，不重新绑定或测量媒体列表。

## 验证结果

| 检查 | 结果 |
| --- | --- |
| 修改前 UI 确定性基线 | 248 通过，2 既有失败 |
| 修改后 UI 确定性回归 | 261 通过，2 相同既有失败 |
| InfoBar 策略及契约 | 新增 13 项通过 |
| 专项验收 | 18 项通过，包括上述 13 项及 5 项真实窗口用例 |

真实窗口用例在独立测试数据下执行，覆盖：

- 管理窗口 Light/Dark、四档宽度、草稿关闭恢复、信息保存、归组预览与撤销。
- 悬停超过 5 秒仍显示、移开后自动收起、正文回收提示空间。
- 新操作重新显示提示、切换到后台暂停、键盘焦点暂停、Enter 关闭及可见焦点恢复。
- 导入向导 Light/Dark、仅暂存不扫描、恢复与补扫、混合提示内容及结果流程。
- 1,000 项列表的跨页选择、筛选隐藏选择、滚动和虚拟化。

两项既有失败保持不变：

1. `OwnedWindowContractTests.Secondary_windows_are_owned_by_the_main_window_without_becoming_embedded_controls`：导入窗口缺少契约期待的旧关闭调用文本。
2. `UiContainerFoundationContractTests.Dialogs_use_the_shared_dialog_scaffold_without_fixed_minimum_widths`：既有 MetadataDialog 未使用契约期待的 Scaffold。

记录：`tests/Koukei.UI.Tests/TestResults/infobar-baseline.trx`、`infobar-final.trx`、`infobar-acceptance.trx`。真实窗口截图保存在被忽略的 `TestResults/management` 和 `TestResults/import-wizard` 目录。

## 尚待实机验收

- High Contrast 实际显示、200% 系统文本、屏幕阅读器实际播报及跨显示器 DPI 切换。当前保留并检查原生主题与自动化语义，未将这些检查等同于实机通过。
- 所有页面上长错误正文与每一种操作按钮组合的逐项人工检查；在线服务真实失败与恢复、触控交互。
- 千项列表验证了虚拟化和滚动，未进行帧率或峰值内存基准测试。

本次未改变系统主题或文字大小设置；上述未验证项目保持明确待验收。
