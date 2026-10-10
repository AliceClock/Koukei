# 导入与管理共享工作台实施记录

本轮以当前工作区为基线，保留已有未提交修改。两个窗口、业务接口、数据库和草稿格式未合并或升级。

## 实际实现

- `KoukeiMediaWorkspaceTemplate` 用原生 Grid、ContentPresenter 和细分隔线组合列表、编辑、全宽内容槽。列表状态占满主体；编辑状态在 Expanded／Wide 分栏，Medium／Compact 单页切换。左侧列表为 320 DIP。
- `KoukeiMediaEditorTemplate` 组合原生 SelectorBar、ComboBox、ScrollViewer 和承载原页面字段的 MediaEditorSection。信息、分类与归组、高级的字段仍声明在宿主页中，保留绑定、事件和名称。编辑区自身不足 640 DIP 时使用区域选择器及单列字段。
- 管理页移除整体卡片和第三检查栏；文件信息移到高级折叠区；更多菜单放在标题区。点击打开与批量勾选分离，信息保存和归组预览继续由原业务实现负责。
- 导入改为单页工作台，移除所有步骤条、步骤菜单及上一步按钮。默认类型和来源列表放入原生 Expander；分析后自动收起，补充来源保留当前候选列表和编辑。底部按状态显示分析、导入或完成编辑。原草稿版本及枚举值保留用于兼容，旧类型步骤恢复为来源草稿，不再对应独立页面。工具栏位于列表区域；版本和关联进入归组区，文件详情及入库后元数据入口进入高级区。
- 切换布局只改变既有对象的可见性和尺寸，不重新创建候选列表、管理列表或字段。保留原生 ItemsStackPanel 虚拟化，保留编辑区域滚动位置和导入队列滚动位置。Esc 可收起来源区或退出单项编辑，Ctrl+F 收起来源区并定位队列搜索。
- 导入编辑期间继续禁用整批提交及 Ctrl+Enter，完成编辑返回队列并保存草稿；管理 Ctrl+S 继续按当前区域保存信息或打开归组预览。
- 修复 `WrappingCommandPanel` 在非整数 DPI 下测量与排列舍入差异造成的额外换行，防止操作按钮被底部裁切。

## 主题与无障碍

新增几何资源集中在 `Themes/Koukei.Theme.xaml`：`KoukeiWorkspaceListWidth`、`DividerWidth`、`DividerMargin`、`SectionMargin`、`FormPadding`、`FormTwoColumnWidth`、`ToolbarStackWidth`、`RowMinHeight`、`ArtworkSize`（均带 `KoukeiWorkspace` 前缀），以及用于来源折叠区高度计算的 `KoukeiImportSourceHeaderAllowance`。行最小高度为 72 DIP，辅助封面为 48 DIP，文字可以增长。

没有增加颜色或第三方框架；沿用原生控件、Koukei 主题资源及焦点效果。新增区域名称及辅助说明提供中英文。原 `ManagementSection` 自动化标识由模板内原生 ComboBox 承接；其他有效 AutomationId 保留。错误定位由共享编辑模板切换区域、滚动并聚焦可见字段。

## 验证记录

先建立 DEBUG 隔离 WinUI 样例 `Controls/WorkspaceTemplatePreview.cs`，实际查看窄屏与宽屏窗口后迁移页面。样例仅在同时设置隔离数据目录和 `KOUKEI_WORKSPACE_PREVIEW` 时打开。

- 编译：已通过。
- Core：98 项通过。
- Metadata：60 项通过。
- 管理布局：Light／Dark、1400／1200／800／560 宽度，列表、单项编辑、批量编辑共两项真实窗口测试通过。
- 导入：Light／Dark 的草稿恢复、暂存后分析、补扫、编辑禁止提交、跨筛选勾选、1,000 项虚拟化与滚动测试通过；双栏编辑导航与单页来源管理也通过真实窗口回归。
- 最终单页导入联合回归 workspace-single-page-final.trx：270 项中 268 项通过、2 项既有静态契约失败。其中 267 项确定性测试为 265 项通过；导入 Light／Dark 两项实机流程及通用入口内联类型实机测试全部通过。
- 管理完整交互回归 workspace-final-two-stage.trx：Dark 主题通过，Light 主题的既有 InfoBar 悬停计时断言再次失败（ManagementWindowSmokeTests.cs:229）。本轮不将此前的通过结果视为该问题已修复。
- 管理 1,000 项列表、跨筛选勾选及批量范围回归在 workspace-final-regression.trx 中通过。通用入口内联类型选择、快捷选择文件后不扫描、四档尺寸及关闭保存已通过独立实机回归；测试在线程恢复后建立 DPI 上下文，窗口截图仅捕获测试窗口本身。

实际截图位于 `TestResults/management/theme-1`、`theme-2` 、`TestResults/import-wizard/theme-1`、`theme-2`，以及 `TestResults/import-inline-type`。这些是隔离 WinUI 应用截图，测试目录不纳入源码。

## 验收边界

本次真实窗口检查使用默认文字大小和当前系统 DPI。High Contrast、系统文字 200%、触控及完整纯键盘遍历尚未完成实机验收；主题资源复用和静态契约不能代替这些检查。

既有 InfoBar 悬停／失活计时两项窗口测试在 workspace-final-regression.trx 中复核通过，但最新联合回归的 Light 主题悬停断言再次失败，Dark 主题通过；不能认定计时问题已经修复。本轮没有更改 InfoBar 计时逻辑，这一结果与布局验收分别记录。另有两项既有静态契约失败：OwnedWindow 的关闭代码文字匹配，以及 MetadataEditorDialog 尚未使用共享对话框框架；不属于本轮工作台迁移。

## 2026-09-19：与主界面视觉对齐

本轮在原工作台基础上调整，保留当前工作区其他未提交修改。导入保持单页操作，没有恢复三步向导。

### 代码变化

- `MediaImportWindow.xaml/.xaml.cs`、`MediaOrganizationWindow.xaml/.xaml.cs`：采用与主窗口相同的原生 WinUI `TitleBar`、Logo 和本地化标题，保留窗口所属关系、最小尺寸、DPI 和关闭流程。
- `Controls/KoukeiMediaEditorTemplate.xaml/.xaml.cs`、`Controls/MediaEditorSection.cs`：固定编辑区域改用主媒体库同款 `SelectorBar`；窄编辑区继续使用原生 `ComboBox`。各区域内容常驻，通过可见性切换；保留草稿、字段实例、滚动位置和有效自动化标识。窗口缩放隐藏当前导航时，将键盘焦点交给可见导航。移除查找 TabView 内部模板元素的代码。
- `Pages/MediaOrganizationPage.xaml/.xaml.cs/.Session.cs`：刷新并入列表搜索工具栏；实际封面移回身份摘要，按 48 DIP 和当前 DPI 解码；单项显示标题、分类与归属，批量只显示一次所选数量。信息保存和归组预览继续由原页面负责。
- 导入搜索框与管理搜索框共用媒体库的 440 DIP 宽度上限；表单复用 840 DIP 阅读宽度上限，修复从窄窗口放大时表单宽度未及时更新。导入必填错误会先切到相应区域，再滚动并聚焦字段。
- `Controls/WorkspaceTemplatePreview.cs` 与四个受影响的测试文件同步适配原生区域导航和实际可见表单视口。

未增加主题颜色、几何 token、第三方框架、数据库字段或草稿版本。复用 `KoukeiLibrarySearchMaxWidth`、`KoukeiReadingContentMaxWidth`、`KoukeiWorkspaceArtworkSize` 及已有间距、焦点和语义色。原生控件随 Light、Dark、High Contrast 主题响应；本轮实窗检查范围为 Light、Dark。

### 实窗与行为记录

- 在 1400、1200、800、560 四档宽度检查列表、单项和批量编辑。导入最小 560×480、管理最小 560×520 下列表至少保留两条完整项目，底部操作可见。
- 导入 Light/Dark 流程通过：暂存不扫描、草稿恢复、补充来源、编辑禁止整批提交、跨筛选勾选、1,000 项虚拟化及滚动。通用入口内联类型测试也通过。
- 管理 Light/Dark 完整流程通过：区域切换保留文字与滚动、空标题草稿关闭恢复、单项保存、归组预览和应用、历史撤销。批量表单滚到末尾后，状态文字和操作均可见；管理 1,000 项与跨筛选勾选测试通过。
- 实窗检查修复了表单缩放后宽度滞留的问题。旧 TabItem 定位和以聚合容器 UIA 矩形推断空白的断言已适配；UIA 聚合矩形会包含不可见范围，不能等同于截图中的可见视口。保留实际表单滚动、末端可达、按钮可见和截图验证。
- 既有 InfoBar 悬停/焦点/失活计时在本轮两种主题的完整流程中通过；因以往有间歇失败，不能据此宣布计时问题已永久修复。

测试记录：`main-style-baseline.trx`、`main-style-window-layout.trx`（导入两项通过）、`main-style-window-regression.trx`（通用入口通过）、`main-style-final-management.trx`（1,000 项通过）、`main-style-management-interaction.trx`（管理完整流程 2/2）。最终布局及确定性复核见 `main-style-final-contracts-layout.trx`。

编译通过，0 警告、0 错误。确定性基线为 267 项中的 265 项通过，保留两项既有失败：OwnedWindow 关闭代码文字匹配、MetadataEditorDialog 未采用共享对话框框架。Core/Metadata 业务代码未改，本轮没有重复运行它们；上文中的 98/60 为前轮结果。

High Contrast、系统文字 200%、触控及完整纯键盘遍历仍未完成实机验收，不以资源复用或截图代替。当前截图保存在 `TestResults/management/theme-1`、`theme-2` 和 `TestResults/import-wizard/theme-1`、`theme-2`，均来自隔离测试数据的真实 WinUI 窗口。

最终复核 `main-style-final-contracts-layout.trx`：269 项中 267 项通过、2 项上述既有失败；其中确定性 265/267，管理 Light/Dark 四档宽度布局 2/2。区域原有自动化标识已由原生 SelectorBarItem 承接并通过实际切换检查。
