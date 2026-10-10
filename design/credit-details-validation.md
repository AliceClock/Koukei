# 人物与公司详情页验证记录

日期：2026-09-19。基于当前工作区继续修改，未重置既有未提交内容。

## 实现范围

- `KoukeiCinematicHero` 提取媒体详情的横幅、高度规则与遮罩，不包含滚动容器。原媒体详情仍使用原有纵向滚动器及内容插槽。
- `MediaCreditsView` 与 `MediaCreditShelf` 共用于人物、公司详情：居中身份信息、独立肖像／完整 Logo、四行简介及展开、有名称的外链、资料操作、分类作品横排。
- 外层 `ListView / ItemsStackPanel`、内层 `GridView / ItemsWrapGrid`；内层单行、关闭纵向滚动。各区进入视口加载，每批 60 条，独立错误与重试。
- 来源导航分类不变，沿用返回栈。路由保存搜索、筛选、简介展开、纵向位置、分区横向位置、加载页及焦点作品。
- 恢复公司详情及媒体资料中的公司链接，保留人物入口；没有人物／公司目录页或侧栏入口，也没有实体播放／随机播放／收藏操作。
- 只读 credits 接口增加简介、外链、背景及分区查询；独立 metadata 接口负责候选、预览、应用和手动保存。
- 新增可选资料主表、外部身份、链接、字段来源／锁定表及增量迁移。旧实体默认读取空资料，不猜测来源 ID；名称、排序名称及作品关系不参与编辑。
- TMDB 人物／公司与 MusicBrainz 艺人／厂牌使用原有 provider 实例、凭据、缓存和限流。只有用户操作才联网；MusicBrainz 备注不当传记，外链不抓取。图片写入复用现有缓存和 Artwork 记录。
- 预览内容与版本校验、手动／锁定保护、显式清空、原子写入及图片下载失败回滚均有确定性测试。

## 视觉与输入

- 复用 `KoukeiCanvasFallbackBrush`、`KoukeiCinematicBackdropScrimBrush`、页面／卡片／文字／间距资源。
- 新增几何 token：`KoukeiCreditBackdropDecodeWidth`（横幅解码上限）、`KoukeiCreditShelfTextHeight`（卡片文字及滚动条空间，随系统文本比例增加）。
- 宽屏与标准窗口容纳更多横排作品；窄窗口将搜索和筛选分行，操作按钮使用原生可换行命令面板。
- 使用原生焦点及键盘行为、操作名称、图片名称、按钮 Tooltip。保留现有卡片的系统动画降级。
- 明暗主题完成实际桌面检查；高对比度继续使用共用主题中的系统纯色遮罩、文字和边界资源。

## 已完成验证

| 检查 | 结果 |
| --- | --- |
| WinUI x64 构建 | 通过，零警告、零错误 |
| Core 确定性测试 | 111 项通过 |
| Metadata 确定性测试 | 64 项通过 |
| UI 确定性全套 | 277 项通过，2 项已有失败（见下） |
| 本次资料、导航、共用详情、接口边界及主题相关测试 | 31 项通过 |
| Light / Dark 桌面流程 | 2 项通过，使用临时媒体库 |
| 480 / 800 / 1280 宽度 | 实际检查并保存截图，包含筛选框完整边界断言 |
| 人物／公司入口、键盘、编辑简介、展开、搜索、60→75 分页、刷新、纵横滚动与返回 | 桌面测试通过 |
| 新增 XAML、本地化资源及重复键检查 | 通过 |

截图位于 `TestResults/person-details/theme-1` 和 `theme-2`，包括横幅及三种窗口宽度。

## 既有失败与验证边界

以下两项失败与本次新增实现无关，未改动相关旧窗口／对话框实现：

1. `OwnedWindowContractTests.Secondary_windows_are_owned_by_the_main_window_without_becoming_embedded_controls`：既有导入窗口的关闭实现不符合测试要求。
2. `UiContainerFoundationContractTests.Dialogs_use_the_shared_dialog_scaffold_without_fixed_minimum_widths`：既有 `MetadataIdentifyDialog` 未使用测试要求的共用对话框框架。新增人物／公司资料对话框使用 `KoukeiDialogScaffold`。

未修改用户的系统高对比度或文本大小设置，因此这两项尚未完成系统级桌面实测；已检查系统色回退、文本换行及按系统文本比例计算横排高度。未进行带真实账户凭据的联网请求，来源解析、预览一致性、图片失败及身份绑定使用确定性响应验证。现有 HTTP 缓存、凭据与限流基础设施的测试仍通过。
