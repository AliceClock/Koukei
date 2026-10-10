# 媒体管理改进：实施与验收记录

日期：2026-09-10。基于任务开始时的工作区实施，保留此前未提交修改。以下记录限定于媒体管理窗口及其必要共享资源；未更改公开导航参数、业务接口或数据库结构。

## 第一轮：操作范围与草稿

- 新增内部 `MediaManagementSession`，分离当前编辑项目、跨筛选勾选、固定批量对象、信息草稿、归组草稿和视图。点击行打开编辑，复选框只改变勾选范围。
- 单项保存仅写入当前项目的信息修改；归组预览收集全部归组草稿，包含筛选隐藏项。底部持续显示勾选总数、隐藏数以及两类草稿数量。
- 全选匹配结果按每页 100 个项目收集 ID，提供进度和取消；批量编辑从固定 ID 集合取对象，不依赖可见行。
- 按数据库路径隔离本地 v1 草稿；保存原始文本、未完成编号、字段锁、基准数据、勾选、筛选、加载范围及滚动位置。合并延迟写入，原子替换并保留备份；切换入口和关闭前等待保存，失败提供重试。
- 恢复和刷新使用三方字段比较：未编辑字段跟随最新数据，相同修改合并，不同修改保留冲突并要求明确选择。刷新版本号不会解除未解决冲突。
- 信息保存、归组应用和撤销共享写入锁。部分成功只清理成功草稿；已创建目标的真实 ID 回填全部剩余草稿，避免重试重复创建。

验证：新增会话行为测试覆盖编辑与勾选分离、固定批量范围、原始无效输入、字段锁、三方冲突及再次刷新、部分成功与隐藏草稿共享目标、原子存储备份、跨页收集与取消。真实窗口测试覆盖空标题离开编辑、关闭恢复、保存当前项目及勾选保持。

## 第二轮：列表和编辑工作区

- 统一名称为“媒体管理”，移除只有一个选项的范围选择器。标题保留数量，搜索与筛选紧凑排列，次要命令集中进入菜单。
- Expanded/Wide 列表与编辑器并排；Wide 在有单项信息时显示文件与封面检查栏。Medium/Compact 列表、单项和批量编辑切换显示，返回时恢复列表位置。
- 保留默认窗口尺寸，新增按 DPI 换算的 560×520 最小客户区约束。
- 信息、分类与归组、高级三个编辑区域；窄屏用紧凑区域选择器，表单可滚动。外部标识、字段锁、来源记录及高级归组信息按需展开。
- 列表保留原生虚拟化、100 项分页与加载更多，显示标题、分类、归属和文字状态。完整路径保留 Tooltip。
- 搜索合并输入请求，新输入取消旧查询，过期结果不能回写。列表勾选不自动替换编辑器。
- `Esc` 返回列表并保留草稿，`Ctrl+F` 返回列表并聚焦搜索，`F5` 保留草稿刷新，`Ctrl+S` 在信息区域保存当前项，在归组区域仅打开预览。
- 错误靠近字段显示，冲突有定位与解决入口；恢复和返回移动焦点到可见控件。状态使用礼貌级无障碍播报。

验证：真实窗口自动化在 Light/Dark 下检查 1400、1200、800、560 四档宽度，最小窗口列表可用高度至少容纳两条完整项目；执行 Esc 返回和草稿恢复流程。1,000 项数据测试完成跨页全选、搜索后显示隐藏勾选数、固定批量对象及滚动到末尾，并断言已实现的列表容器数量保持在虚拟化范围。

## 第三轮：批量、预览、结果与历史

- 批量不同值显示占位提示，未操作字段保持不变；可空编号提供明确清空按钮。一个项目的批量编辑也遵循批量范围语义。
- 合集和季提供可搜索、分页的目标选择器，保留创建入口；初始加载 100 项，后续按需加载，不再截断为前 500 个目标。当前目标和入口指定目标可独立按 ID 获取。
- 本地建议先展示当前值、建议值与理由，再明确加入草稿。“保持现状”生成有效决策；“保持独立”仅适用于无关联项目。
- 归组预览、结果和历史在管理窗口内展示，使用虚拟化列表，无 80 条文本截断。预览搜索只改变显示范围，应用仍针对冻结预览的有效修改；草稿变化使旧预览失效。
- 结果显示成功与未完成数量，可定位项目继续处理；成功项从草稿移除，失败原因保留。
- 归组历史每页 50 条，撤销前显示可恢复项目、冲突及受影响结构，撤销后显示逐项结果。历史明确仅针对归组操作。
- 修复音乐更换专辑时实际提交清空未修改盘号的问题；信息保存与归组操作后重新对照共享编号等字段，保留并发修改冲突。

验证：Core 新增专辑切换的预览/提交盘号保持回归测试；真实窗口测试在 Light/Dark 下执行保持现状、预览搜索隐藏全部行后应用原范围、结果检查、历史预览和撤销。部分成功及共享目标回填由会话行为测试验证。

## 资源与主要文件

- 页面：`Koukei.UI/Pages/MediaOrganizationPage.xaml`、`.xaml.cs`，以及新增的 `.Session.cs`、`.Review.cs`、`.Targets.cs`。
- 会话与存储：`Koukei.UI/Services/MediaManagementSession.cs`。
- 窗口与断点：`Koukei.UI/MediaOrganizationWindow.xaml.cs`、`Koukei.UI/Helpers/ResponsiveLayout.cs`。
- 主题：复用 Koukei 画布、表面、文字、边框、焦点、按钮和间距资源；仅新增 `KoukeiManagementListWidth`（320）和 `KoukeiManagementInspectorWidth`（280）几何资源。
- 本地化：`Koukei.UI/Strings/zh-CN/Resources.resw` 与 `en-US/Resources.resw` 同步新增管理文案。
- 数据修正：`Koukei.Data/Services/MediaOrganizationService.cs` 保持未修改盘号。
- 测试：新增 `MediaManagementSessionTests.cs`、`ManagementWindowSmokeTests.cs`，更新管理 UI 契约及 Core 归组回归测试。

Light、Dark 和 High Contrast 均沿用现有主题资源及原生焦点、复选框和文字状态，不以颜色作为唯一反馈。未新增第三方框架、品牌色或持续动画。

## 测试结果

| 检查 | 结果 | 记录 |
| --- | --- | --- |
| 修改前 UI 确定性基线 | 239 通过，2 既有失败 | `tests/Koukei.UI.Tests/TestResults/management-baseline.trx` |
| 修改后 UI 确定性测试 | 248 通过，2 相同既有失败 | `tests/Koukei.UI.Tests/TestResults/management-final.trx` |
| Core | 98 通过 | `tests/Koukei.Core.Tests/TestResults/management-final.trx` |
| Metadata | 60 通过 | `Koukei.Metadata/Tests/TestResults/management-final.trx` |
| 管理专项（行为、契约、真实窗口） | 24 通过 | `tests/Koukei.UI.Tests/TestResults/management-acceptance.trx` |

既有失败未在本任务中改动：

1. `OwnedWindowContractTests.Secondary_windows_are_owned_by_the_main_window_without_becoming_embedded_controls`：导入窗口缺少契约期待的旧关闭调用文本。
2. `UiContainerFoundationContractTests.Dialogs_use_the_shared_dialog_scaffold_without_fixed_minimum_widths`：既有 MetadataDialog 未使用契约期待的 Scaffold。

运行记录和截图位于被忽略的 TestResults 目录。真实窗口使用独立测试数据库，不操作用户媒体库。截图只是辅助证据，部分调整尺寸瞬间的帧可能尚未完成合成，不能代替操作和布局断言。

## 尚未完成的实机验收

- High Contrast 实际显示与屏幕阅读器播报；当前仅检查资源与自动化语义。
- 系统文本大小 200%、跨显示器 DPI 切换、触控和完整纯键盘流程。Esc 已执行，其余快捷键实现有契约检查，未全部实机走通。
- 超过 500 个真实合集/季的选择器交互、多用户真实并发修改、在线识别/图片/刷新后的端到端冲突解决，以及存储失败时的系统级故障注入。
- 千项滚动已验证虚拟化，未测量帧率、峰值内存或缩略图压力。

以上项目保持待验收，不将静态契约或模型测试表述为完整视觉与交互验收通过。

## 2026-09-12：管理工作区上下留白修正

实际管理窗口截图确认：顶部额外的 12 DIP 外边距与页头间距叠加；底部正文 24 DIP 内边距和旧的零高度布局行仍产生的 12 DIP 行间距叠加，造成面板与操作栏之间的空白带。

- `MediaOrganizationPage.xaml` 改用仅水平正文内边距，移除工作区顶部外边距和不再使用的第二行；`MediaOrganizationPage.Session.cs` 移除对应行高度设置。列表、单项编辑及批量归组共用修复，释放 48 DIP 垂直空间。
- 提示与面板之间的间距改由提示自身的 `KoukeiInfoBarBottomMargin` 承担，关闭后一起收起；继续使用现有 `KoukeiSpace12`，没有新增主题资源或修改颜色、焦点、命令及业务状态。
- 管理及 InfoBar 契约 14 项通过（`management-spacing-contract.trx`）。独立真实窗口布局用例 2 项通过（`management-spacing-visual.trx`），覆盖 Light/Dark、1400/1200/800/560 宽度、520 高度，以及列表、单项编辑和批量归组；查看了实际截图，底部空白带已消除，主要操作可见。
- 完整管理交互回归本次两项未通过，分别停在提示条悬停保留及悬停后关闭计时检查（`management-spacing-windows.trx`）。截图中的鼠标位置发生了变化，存在桌面输入/焦点干扰的可能；未将这两项记录为通过，也未修改提示计时实现。
- 修改前截图：`TestResults/management-spacing-before`；修改后：`TestResults/management/theme-1` 和 `theme-2` 中的 `list-*.png`、`editor-spacing-*.png`、`batch-spacing-*.png`。High Contrast、200% 文本仍待实机验收。当前调试中的应用需重新编译启动以加载新布局。
