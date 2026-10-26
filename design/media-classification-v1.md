# 七大媒体分类首版实现与新库切换

## 分类模型

主要分类与文件媒介、实体继承、来源目录独立。稳定标识为 `film_tv`、`sports`、`performances`、`music`、`radio_podcasts`、`voice_sound`、`general`。`null` 是待分类；普通内容必须明确选为 `general`。来源为 User 或 Metadata；用户明确选择后，重新探测与元数据刷新不改写归属。

`ContentForm` 使用独立的小型目录：movie、episode、program、sports_event、sports_highlights、stage_performance、music_track、music_video、music_performance、podcast_episode、radio_episode、audiobook、audio_drama、voice_work、reading、soundscape。动画、ASMR、戏剧、舞蹈、喜剧继续使用标签；直播状态不进入主要分类。

现有 Movie、TvEpisode、Music、MusicAlbum 等实体保留其专用资料与组织关系。GenericMediaEntry 承载没有专用实体的内容。实体 Kind 不再决定新工作区归属或播放器。

主要分类修改使用 `IMediaLibraryBus.AssignPrimaryCategoriesAsync`，提供每个条目的预期修订号。整批在事务或调用方事务的保存点中执行，任意并发冲突整批回滚。不调用类型转换，不重建条目，不删除关系、收藏、历史、文件或版本。内容形式只有明确要求修改时才更新。

## 导航和导入

侧栏七个工作区默认进入全部。页内内容形式、音频／视频筛选均进入查询与分页游标范围；按拥有的版本匹配，一个内容只出现一次。分类与父集合独立，跨类成员直接在所属工作区可见，原有集合详情仍可浏览。音乐工作区保留专辑入口；播放列表有独立的侧栏辅助入口。

设置可显示／隐藏七类、上移／下移、恢复默认及隐藏空分类。默认全部显示，不自动隐藏空分类。偏好保存于当前资料目录 `media-navigation.json`。

导入继续采用选择文件／文件夹后分析、在媒体管理窗口预览、确认后写入正式库的流程。工作区入口固定主要分类并允许音视频混合；全局入口允许逐项分类或保留待分类。文件名仅提供原有候选信息，扩展名与探测只判断媒介。明确的本地 NFO 类型可提供元数据分类来源。重复导入与附加版本保留目标条目的用户分类；明确归属冲突会报错。

管理窗口增加主要分类筛选、仅待分类及批量修改归属／内容形式。待分类不会因为“保持独立”而消失。

导入草稿格式为 v6，记录工作区范围、分类来源和每个文件的媒介。v1–v5 明确拒绝读取，原草稿文件保留，不转换或覆盖。

## 版本与播放

每个 MediaVersion 必须有 MediaClass。同一版本分段必须同媒介；含音轨的视频仍为 Video。音视频合并必须由用户明确执行，不按名称或时长自动合并。

选择顺序是：显式版本；否则当前媒介筛选内的默认版本；否则按版本 ID 的稳定顺序选择匹配版本。所选版本不可用时提示，不静默改选。进度只读取该版本对应分段的状态，没有状态从零开始。

新工作区与播放列表入队时固定 ItemId／VersionId／PartId。队列保留展示／选择顺序，按各版本媒介交给现有音频、视频协调器。默认版本后续变化不会改绑已经固定版本的队列项。

## 数据库兼容性与切换

本版仅支持新建库，不提供旧库迁移。新建基线标记为 `20261014070731_SevenCategoryBaseline`；创建过程保留现有建表链及约束、触发器、全文索引。初始化首先用只读连接检查兼容性，非空旧库在迁移、身份写入与维护之前被拒绝。归档恢复同样检查基线和完整 schema，旧归档不会发布为新资料目录。

已有资料目录请保留原样。启动遇到旧库后进入设置，可选择“新建媒体库”的父目录。应用为新库建立唯一子目录，在新库初始化成功后才更新资料目录设置；原数据库与原目录不归档、不删除、不覆盖。选择取消或关闭窗口即可继续保留旧库。重新选择旧目录仍会触发兼容性拒绝，需要与旧格式兼容的应用才能使用它。

开发与验收必须指定隔离目录，例如：

```powershell
$env:KOUKEI_USER_DATA_HOME = Join-Path $PWD 'build\classification-manual-data'
& '.\Koukei.UI\bin\x64\Debug\net8.0-windows10.0.19041.0\win-x64\Koukei.UI.exe'
```

先按仓库现有 WinUI unpackaged 构建配置生成可执行程序。环境覆盖生效时，应用禁用修改真实资料目录设置。自动化使用独立临时目录；不得将示例路径替换为真实媒体库进行测试。

## 验证证据与边界

新增回归位于 PrimaryMediaClassificationTests、CrossMediumClassificationTests、PrimaryWorkspaceRouteTests、PrimaryWorkspaceSmokeTests。覆盖分类与媒介独立、General／待分类、批量并发回滚、跨工作区游标隔离、音视频版本去重与独立进度、混合队列顺序、混合草稿、旧库字节保持及工作区实际截图。

界面沿用 Koukei 主题与原有虚拟化列表；新增的筛选器最小宽度使用 KoukeiWorkspaceFormMinWidth／KoukeiWorkspaceMediumMinWidth 几何 token；不增加品牌颜色。导航排序使用可键盘操作的原生按钮，筛选器与图标操作有自动化名称。

完整验证结果以本次交付说明为准。Light／Dark 的工作区空状态可进行真实截图检查；High Contrast、200% 文本缩放、真实音视频设备连续切换和完整手动导入仍需单独验收，不能由 schema 或源码契约测试替代。

## 后续范围

发布记录、资源多位置、片段引用、记录集、电台频道、复杂赛事与舞台组织不在本轮。现有专用实体不扩张为这些未来模型。仅增加分类归属不会自动构造这些组织关系。

## 2026-10-14 本次验证记录

所有数据库与应用启动测试均使用隔离资料目录，没有连接真实媒体库。工作区原有未提交修改保留。

| 验证 | 结果 | 证据文件（仓库内） |
|---|---|---|
| 核心全量 | 1027 / 1027 通过 | build/classification-core-full5.xml |
| 后续管理计数、分类完整性及 schema 回归 | 67 / 67 通过 | build/classification-core-target7.xml |
| 最终分类与旧归档保护回归 | 26 / 26 通过 | build/classification-core-target8.xml |
| 应用全量 | 398 通过，4 项硬件验收跳过，0 失败 | build/classification-app-final.xml |
| 后续导入／组织／播放列表回归 | 127 / 127 通过 | build/classification-app-target6.xml |
| 最终草稿来源与版本媒介回归 | 105 / 105 通过 | build/classification-app-target7.xml |
| 最终 WinUI 构建 | 0 错误，现有 xUnit 分析器警告 | build/classification-ui-build-delivery.log |
| 最终界面契约与选择规则回归 | 161 / 161 通过 | build/classification-ui-unit-delivery3.xml |
| Light／Dark 实际工作区窗口 | 2 / 2 通过，七类 × 三档宽度 × 两种主题 | build/classification-smoke-final.xml |

1027 项完整核心与 402 项完整应用测试之后的收尾修改，使用上表对应的定向回归验证；不把多个重叠测试集合相加成独立用例总数。实际截图位于 TestResults/primary-workspaces/theme-1 与 theme-2，共 42 张，已查看音乐窄屏和广播与播客宽屏等实际渲染结果。测试程序集采用进程内 xUnit runner；本机常规 dotnet test 的 testhost 回环连接不可用。
