# 特殊集编号与播放顺序

当前实现保留 `MediaItems.IndexNumber`（集号）和 `ParentIndexNumber`（季号）作为整数身份，供 TMDB 等元数据来源匹配使用。两者允许 0；未知编号仍使用 null。特殊集保持 `TvEpisode` 类型，通过原有 `MediaMembership` 归属剧或季，不另外创建一种媒体类别。

## 新增字段

| 字段 | 类型 | 含义 |
| --- | --- | --- |
| `EpisodeNumberText` | nullable TEXT，最多 64 字符 | 原始展示编号，例如 `12.5`、`01A`、`SP01`、`OVA02` |
| `EpisodeType` | nullable TEXT | `regular`、`special`、`ova`、`oad`、`recap`、`extra`；null 表示未指定 |
| `AirsBeforeSeasonNumber` | nullable INTEGER | 在指定季之前，或与下一字段组成“在某集之前” |
| `AirsBeforeEpisodeNumber` | nullable INTEGER | 在目标季的这一集之前 |
| `AirsAfterSeasonNumber` | nullable INTEGER | 在指定季之后，或与下一字段组成“在某集之后” |
| `AirsAfterEpisodeNumber` | nullable INTEGER | 在目标季的这一集之后 |

显示编号与整数身份相互独立。例如，一个来源编号为 S00E01 的总集篇可保留 `ParentIndexNumber=0, IndexNumber=1`，同时用 `EpisodeNumberText="12.5"` 展示，并通过 `AirsAfterSeasonNumber=1, AirsAfterEpisodeNumber=12` 插在 S01E12 后面。只有 `12.5` 而没有来源整数集号时，`IndexNumber` 保持 null，不截断为 12；需要按季集号刮削的来源必须先取得可靠的整数身份。

同一记录不能同时使用 before 和 after；指定目标集时必须指定目标季。所有编号必须是非负的 32 位整数。EF 写入校验、SQLite 触发器和数据库校验器共同维护这些规则，防止直接 SQL 或归档恢复绕过。新字段仅适用于 `TvEpisode`。

## 导入与文件名

- `Show S00E01.mkv`：第 0 季第 1 集，类型 `special`。
- `Show S01E00.mkv`：保留第 0 集。
- `Show [SP01].mkv`、`Show OVA02.mkv`、`Show [OAD].mkv`：默认第 0 季，保留标签和类型；无数字的 OAD 不伪造整数集号。
- `Show [12.5].mkv`、`Show S02E12.5.mkv`、`Show [01A].mkv`：保留原始编号，推断排在对应季第 12／1 集之后；不生成整数集号。
- 年份、分辨率不作为集号；普通 `[07]` 仍支持。分组建议使用完整编号区分作品，不把 E12、E12.5 和 E12.75 作为同一集的多个版本。

本地 NFO 优先于文件名；显式排序信息优先于文件名推断。字段贯通导入请求、确认快照、草稿、分组恢复、元数据编辑服务、字段锁及来源记录，媒体库卡片查询也返回这些字段。现有页面布局未增加特殊集手动编辑控件；可通过文件名、NFO、导入请求或元数据服务提供这些信息。

## NFO

读取与导出 `<season>`、`<episode>` 作为整数身份。TV 集的非整数 `<episode>12.5</episode>` 会保存为原始展示编号，不作为整数使用。

扩展字段为 `<episodenumbertext>`、`<episodetype>`、`<airsbefore_season>`、`<airsbefore_episode>`、`<airsafter_season>`、`<airsafter_episode>`。其中展示编号、类型和 after-episode 属于 Koukei 扩展，并不宣称所有外部媒体软件都能识别。空的排序元素表示显式清空；未知扩展节点继续由现有 NFO 写入器保留。

## 顺序、归属与迁移

整剧及单季列表使用相同的数据库排序键：目标季、目标集、before／正篇／after、来源集号、展示编号、首播时间、名称、ID。仅指定季的 before 放在该季开头，after 放在该季末尾。每页一条与整页查询使用同一顺序；分页游标版本升级为 3，旧游标需重新查询。

排序不改变归属：第 0 季的特殊集在整剧列表中可插入第 1 季正篇之间，在第 0 季列表中仍然存在，在第 1 季列表中不会重复出现。播放列表自己的用户排序不变。没有显式顺序的第 0 季仍按季集号排列。

`20261016010000_SpecialEpisodeNumbering` 为增量迁移，保留现有作品 ID、季集号、归属、版本及播放状态，只将已有第 0 季剧集的类型补为 `special`。媒体重新分类时清除不适用字段；整理撤销恢复全部特殊集字段。开发验证使用隔离数据库，不会自动修改真实用户库。
