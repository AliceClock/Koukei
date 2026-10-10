# 跨媒体人物关联：实现与验证

日期：2026-09-26。基于当前工作区实施，保留已有未提交修改；没有提交、重置或清理其他任务的文件。

## 实现

- `ItemPerson.CreditedAs` 贯穿 Data、Bus、提供方、草稿、详情和 NFO。身份名称不随作品署名改变，重复检查仍以人物 ID、职务、角色／工作为准。
- 职务枚举末尾追加 `Narrator`、`Performer`。共享编辑器按音乐、影视、书籍、有声书调整标题、推荐职务和辅助字段名称。分组展示保留同名不同人物，并分别显示作者和朗读者。
- 增量迁移 `20260926120000_UnifiedPeopleCredits` 增加署名列、`PeopleResolutionState`、数据库来源标识；已有 People 用户来源／锁定初始化为 Managed。保留历史 ID、关系和原始 Artist，不重写旧职务。
- 统一署名投影用于媒体列表、详情、整理、元数据快照及两条播放查询路径。Managed 明确清空后没有原始 Artist 回退；专辑不再从歌曲推断艺人。普通资料、整理和导入表单中的署名文字改为只读。
- People 与 Artist 投影共享保护规则。包括旧 Artist 锁、手动保存、文件资料提升和重新探测；读取锁定记录后再判断。版本比较使用数据库日期转换精度，并检查实际存储版本。
- MusicBrainz 分开歌曲 Artist／专辑 AlbumArtist，保存身份名、credit 名称和来源 ID。Google Books 有声书仅生成 Author；TMDB 保留来源、角色、工作和顺序。
- 本地导入读取结构化 NFO 人员，在导入事务中经同一身份解析器保存；新专辑只使用自己的 NFO 人员。歧义保留关系并产生现有导入警告；重复导入或附加版本不恢复已清空关系。父系列原始 Artist 不再投射到子作品。
- Book／BookSeries 增加本地元数据类型与 NFO 路径。识别界面提供“读取本地 NFO”，无需联网提供方即可预览并应用。
- NFO 使用通用标签和 `urn:koukei:metadata:v1` 扩展；保存完整职务、角色、署名、顺序、数据库范围内的本地 ID 和提供方 ID。有效空扩展表示清空，缺失表示未提供。损坏／未知版本或通用人员投影冲突跳过整组 People，并阻止联网资料绕过冲突。
- NFO 写入保留未知节点、根属性、注释及可匹配受管节点上的扩展属性，使用安全 XML 读取、备份和原子替换。预览指纹覆盖作品署名及人物／数据库 ID。写入仍受现有 `NfoWriteOptions.Enabled` 控制，自动写入默认关闭。

主要文件：

- Data：`Entities/ItemPerson.cs`、`Entities/MediaItem.cs`、`Entities/DatabaseIdentity.cs`、`Services/MediaCreditProjection.cs`、`MediaCreditAssociationStore.cs`、`MetadataStore.cs`、`MetadataPersonResolver.cs`、`MediaFileService.cs`、`MediaImportService.cs`、迁移及模型快照。
- Bus：`Models/MediaCreditAssociationModels.cs`、`MediaCreditPresentation.cs`、`MetadataModels.cs`、`Services/MetadataBusMapper.cs`、`MetadataScraperBus.cs`、`MediaImportBus.cs` 和媒体映射。
- Metadata：MusicBrainz／TMDB／Google Books 提供方、`Local/NfoCredits.cs`、`NfoMetadataProvider.cs`、`NfoMetadataWriter.cs`、`ImportLocalMetadata.cs`。
- UI：共享人物编辑器、`MediaPeopleSection`、媒体详情／列表／整理／导入、元数据预览以及中英文资源。

## 界面约束

使用现有 `KoukeiDetailCardStyle`、`KoukeiShelfItemContainerStyle`、`KoukeiDialogScaffold`、`KoukeiCaptionTextStyle`、`KoukeiBodyStrongTextStyle` 和间距资源，无新增品牌颜色。Light、Dark、High Contrast 继续由现有主题字典提供资源；新增输入使用原生 ComboBox／TextBox，保留自动化 ID、键盘排序和原生焦点。

人物候选保持有限视口中的 `ListView`／`ItemsStackPanel` 虚拟化；分组人物展示继续用原生分组列表。作品横向分页、候选每批 60、请求取消及来源页面的状态恢复沿用既有实现。窄窗口中的操作继续使用 `WrappingCommandPanel`，新署名输入纵向排列，图片沿用限定解码尺寸。

## 确定性验证

开始修改前记录的基线：Core 148 通过；Metadata 84 通过；UI／Bus 316 通过、2 项失败。

最终结果：WinUI x64 Debug 构建成功（0 错误；最终增量构建 0 警告，完整测试工程构建出现的 51 个 xUnit1051 警告来自已有测试）。Core 153/153 通过；Metadata 90/90 通过；UI／Bus 确定性测试 323 通过、2 项既有失败。确定性测试没有新增失败。

最终构建和测试日志保存在 `TestResults/cross-media-20260926-final/`。测试报告位于：

- `tests/Koukei.Core.Tests/TestResults/cross-media-data.trx`
- `Koukei.Metadata/Tests/TestResults/cross-media-metadata.trx`
- `tests/Koukei.UI.Tests/TestResults/cross-media-deterministic.trx`

新增／扩展覆盖迁移与旧资料、同名人物、多职务、作品署名、作者／朗读者分组、重复检查、清空和重新读取、文件资料提升与旧锁、跨数据库身份、预览内容变更、NFO 全职务往返、未知 XML 保留、明确清空与未提供、本地书籍预览、冲突保护及本地导入。

既有失败保持单独记录：

1. `UiContainerFoundationContractTests.Dialogs_use_the_shared_dialog_scaffold_without_fixed_minimum_widths`：已有 MetadataIdentifyDialog 未使用测试要求的 scaffold。
2. `OwnedWindowContractTests.Secondary_windows_are_owned_by_the_main_window_without_becoming_embedded_controls`：已有导入窗口缺少测试检查的关闭调用文本。

## 桌面验证限制

启动独立临时用户目录中的应用运行 Light／Dark、480／800／1280、候选分页、保存／取消、人物和公司导航回归。首轮 4 项未通过：人物导航等待超时、UIA 候选元素失效、首页等待超时，以及 Windows 拒绝键盘 `SendInput`（错误 5）。部分宽度检查和保存／取消断言已执行，但不能据此认定整条流程通过。

更新自动化以先滚动到虚拟化人物卡片后，单独重试人物关联测试，仍遇到候选选择的 `ElementNotAvailableException`。捕获截图为黑屏，不能用于判断视觉质量。这些桌面失败尚不能全部归因于环境，也没有被记为通过。

High Contrast 的实际视觉、文本放大、完整键盘路线和返回焦点仍需可正常绘制并接受键盘输入的交互桌面复验。没有修改用户全局主题、文本大小或键盘设置以绕过限制。

## 复现命令

```powershell
dotnet test tests/Koukei.Core.Tests/Koukei.Core.Tests.csproj --no-restore -v:q
dotnet test Koukei.Metadata/Tests/Koukei.Metadata.Tests.csproj --no-restore -v:q
dotnet build tests/Koukei.UI.Tests/Koukei.UI.Tests.csproj --no-restore -m:1 -c Debug -p:Platform=x64 -p:WindowsPackageType=None -p:WindowsAppSDKSelfContained=true -p:BaseOutputPath=bin/CreditsTests/ -v:q
dotnet test tests/Koukei.UI.Tests/Koukei.UI.Tests.csproj --no-build --no-restore -c Debug -p:Platform=x64 -p:WindowsPackageType=None -p:WindowsAppSDKSelfContained=true -p:BaseOutputPath=bin/CreditsTests/ --filter "FullyQualifiedName!~NavigationSmokeTests" -v:q
```

桌面测试需将 `KOUKEI_UI_EXE` 指向 `Koukei.UI/bin/CreditsTests/x64/Debug/net8.0-windows10.0.19041.0/win-x64/Koukei.UI.exe`；不指定时现有测试帮助类会使用另一个默认构建目录。
