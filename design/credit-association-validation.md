# 媒体与人物关联管理 — 实现与验证

验证日期：2026-09-20。以现有工作区为基线，保留此前未提交修改。

## 已实现行为

- 媒体详情演职员区提供“添加人物／管理人物”；专辑、其他合集和视频详情复用人员展示控件。媒体库网格、列表及海报菜单均可打开同一编辑器。
- 人物详情作品菜单提供“编辑本作品的人员”，定位当前人物。原有作品点击和返回路由继续使用；没有新增人物列表、侧栏或人物侧关联作品主操作。
- 编辑器按人物分组，支持多个职务和角色、人物与职务上移／下移、解除关联。允许同一职务不同角色，拒绝重复组合。保留全部现有职务。
- 本地人物搜索包含零作品实体，展示头像、代表作品、数量及来源身份；数据库分页每批 60 条。新建人物必须明确操作，可与已有实体同名。
- 所有编辑先进入草稿；新人物随关联在事务内保存。取消不产生人物记录；解除关联不删除实体；失败和版本冲突保留草稿。
- 保存后发布现有媒体库变更通知。媒体详情保留纵向位置，人物页保留搜索、筛选、分页和作品位置；合集人员更新不重新加载成员分页。
- 专辑艺术家从通用资料表单进入同一人物编辑器。未保存的其他资料不会被隐式提交；提示先保存或取消。

## 数据与资料更新

- 新增只负责关系的 `IMediaCreditAssociationBus`，UI 不直接访问 Data。`IMediaCreditsBus` 保持只读，`ICreditMetadataBus` 继续负责人物／公司资料。
- 复用 `Person`、`ItemPerson`、图片和资料身份表；新增 `20260920090000_PersonIdentityNames` 迁移，将姓名唯一索引改为普通索引，保留原 ID 和关联。
- 写入前校验作品版本、实体存在性、新人物草稿及重复参与记录；事务统一提交人物、关联、顺序和字段保护。
- 手动保存将 People 标记为用户来源并锁定；专辑同时保护 Artist。普通资料编辑不会清掉这些锁；联网覆盖必须在预览中明确选择。
- 元数据映射保留本地人物 ID、提供方 ID 和全部职务。来源身份唯一匹配才复用；多重匹配或冲突身份保留完整人员关系并产生预览／既有刷新任务警告。无来源 ID 时优先保留作品已有明确关系，同名候选交由人员编辑器处理。
- 只维护直接关系，不向歌曲、季、单集传播；作品数量仍按作品 ID 去重。

## 主要文件

- Data：`MediaCreditAssociationStore`、`MetadataPersonResolver`、`MetadataStore`、关联 DTO、姓名索引迁移及模型快照。
- Bus：`IMediaCreditAssociationBus`、`MediaCreditAssociationBus`、关联 DTO、元数据映射／预览及 DI 注册。
- UI：`MediaCreditAssociationDialog`、`MediaCreditAssociationDraft`、`CreditCandidateViewModel`、`MediaPeopleSection`；媒体／合集／视频详情、媒体库菜单、人物作品菜单、资料编辑器及刷新任务提示。
- 资源：中英文 `Association_*` 文案；沿用页面、卡片、搜索框、文字和间距样式。仅新增编辑器高度和窗口留白几何 token：`KoukeiAssociationBodyHeight`、`KoukeiAssociationBodyMinimumHeight`、`KoukeiAssociationChromeHeight`、`KoukeiAssociationChromeWidth`，没有新增颜色。

## 视觉与输入

- 使用原生 ContentDialog、ListView、ComboBox、TextBox 和按钮。候选列表与人物组保持虚拟化，头像按尺寸解码，缺图使用现有占位控件。
- 窄窗口纵向排列，命令自动换行；编辑区域在有限高度内滚动，保存／取消保持可见。按窗口变化调整宽度，未设置固定最小宽度。
- 明暗主题复用现有主题资源；高对比度复用系统颜色与边界。图标操作提供可访问名称和 Tooltip；人物行以实体 ID 标识，新增与排序后恢复焦点。
- 查询变化和离开时取消旧请求，并用请求序号防止过期结果覆盖。没有新增自定义动画。

## 验证结果

| 检查 | 结果 |
| --- | --- |
| WinUI x64 构建 | 通过，0 警告、0 错误 |
| Core 测试 | 118 通过 |
| Metadata 测试 | 64 通过 |
| UI 确定性测试 | 284 通过，2 项既有失败 |
| 人物编辑桌面流程 | Light / Dark 共 2 项通过；新建取消、同名保存、零作品候选分页、人物页快捷编辑、搜索保持、专辑入口、键盘输入和双字段锁定 |
| 人物／公司详情回归 | Light / Dark 共 2 项通过，含展开、分类作品、分页及纵横滚动恢复 |
| 480 / 800 / 1280 宽度 | 已检查边界并人工查看截图；新人物行布局问题已修复 |

确定性测试覆盖：旧库升级及 ID 保留、同名人物、多职务／角色、顺序、重复组合、直接关系、零作品候选、删除实体、并发冲突、事务失败、取消、身份绑定／歧义、手动保护和明确覆盖、完整职务及 ID 映射、公共接口边界、草稿顺序和元数据任务警告。

截图位于 `TestResults/credit-associations/theme-1` 和 `theme-2`；详情回归截图位于 `TestResults/person-details`。UI 全套结果为 `tests/Koukei.UI.Tests/TestResults/credit-association-deterministic.trx`。诊断目录保留修复前的错误日志，最终人员编辑桌面测试为 2/2 通过，耗时 22 秒。

键盘自动化为临时应用窗口指定英文输入语言，避免系统输入法以空格提交拉丁字母候选影响断言；未更改应用键盘处理。角色文字以逐键输入后实际落库的值验证。

## 既有失败及验证边界

保留原工作区已有的两项失败，未为通过测试改写无关窗口：

1. `OwnedWindowContractTests.Secondary_windows_are_owned_by_the_main_window_without_becoming_embedded_controls`：原有导入窗口关闭实现与契约不一致。
2. `UiContainerFoundationContractTests.Dialogs_use_the_shared_dialog_scaffold_without_fixed_minimum_widths`：原有 `MetadataIdentifyDialog` 未使用契约要求的框架。

未切换用户系统高对比度或文字大小，因此系统级高对比度／文本放大尚未实测；已检查资源回退、换行与原生控件支持。没有使用真实凭据请求在线服务；身份映射、预览、保护和更新使用确定性响应验证。候选桌面测试覆盖跨 60 条分页，未进行万级人物压力测试。
