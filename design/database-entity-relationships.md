# Koukei 当前数据库关系

核对日期：2026-10-01。依据当前 Data 实体、KoukeiDbContext、ArtworkModelConfiguration、CreditMetadataConfiguration 和迁移；不代表实际用户数据库已执行本轮新迁移。此前描述旧父级外键及按顺序组成关联主键的图已过时，由本文件替换。

## 作品身份与包含树

```mermaid
flowchart LR
    L[MediaLibrary 媒体库] --> LM[LibraryMembership 收录关系]
    M[MediaItem 作品/合集 GUID] --> LM
    M -->|父作品| H[MediaMembership 包含关系]
    H -->|子作品（至多一个直接父级）| M
    M --> R[MediaRelation 横向关系]
    R --> M
    M --> RV[MediaRelatedVideo 花絮归属]
    RV --> M
```

- 所有媒体类型共享 MediaItems，通过 ItemKind 区分。名称与 SortName 不唯一，Disambiguation 用于辨识，不决定身份。
- LibraryMembership 的主键为 LibraryId + ItemId。作品可明确收录到多个库；物理文件位置与收录独立。
- MediaMembership 以 ChildId 为主键，一个子作品至多一个直接父级；SortOrder 属于包含关系。父级外键、自引用检查、数据库循环触发器与事务内类型校验配合使用。MediaRoots 是递归读取的视图，不另存 TopParentId、AlbumId、SeriesId、SeasonId 等父级副本。
- MediaRelation 的稳定 Id 表示书籍/有声书改编及歌曲/MV 等横向关系，唯一键为 SourceId + TargetId + Kind，独立于包含树。
- MediaRelatedVideo 为现有电影/季的花絮关系，以 VideoItemId 为主键，同一花絮视频至多一个所属作品。它不是包含关系；修改接口要求视频、新旧所属作品的预期 Revision，事务校验后统一更新；过期或缺失版本拒绝，失败回滚，解除不删除作品。

## 人物、公司、分类与资料

```mermaid
flowchart LR
    M[MediaItem] --> C[ItemPerson CreditId]
    P[Person GUID] --> C
    M --> S[ItemStudio]
    ST[Studio GUID] --> S
    P --> CP[CreditMetadataProfile]
    ST --> CP
    CP --> CI[CreditExternalIdentity]
    CP --> CL[CreditExternalLink]
    CP --> CF[CreditFieldState]
    M --> IT[ItemTag] --> T[Tag]
    M --> IG[ItemGenre] --> G[Genre]
    M --> EI[MediaMetadataExternalId]
    M --> NE[MediaNfoExport 提交后导出请求]
```

- 人物、公司名称不唯一，身份为 GUID。ItemPerson 以 CreditId 为主键；人物、职务、RoleNameKey 唯一；GroupOrder 与 SortOrder 分开，CreditedAs 仅属于当前署名。数据库用与 Data 相同的 trim/NFC/大小写规则校验 RoleNameKey 与 RoleName 一致，拒绝伪造键值绕过唯一约束；所需 koukei_role_key 函数由应用连接、迁移与自检注册。
- ItemStudio 的主键为 ItemId + StudioId，顺序不参与身份。同名独立公司允许存在，不按名字隐式复用。
- 人物/公司资料主表可缺省，且恰好关联其中一种实体，有真实外键。资料身份使用 ProviderKey + ResourceType + ExternalId 唯一，不能绑定到两个本地人物/公司。ProviderKey 与 ResourceType 由服务规范化为小写，ExternalId 保留大小写；数据库校验非空、长度和首尾空格，拒绝 ASCII 大写的键与类型，防止大小写变体绕过唯一索引。
- 标签、流派通过规范化名称唯一索引复用；其他业务实体不采用这个规则。
- MediaNfoExports 使用独立请求 ID 和真实作品外键，随资料修改同事务提交，作品删除级联撤销请求。请求时间与最后尝试时间为 UTC 毫秒，次数非负；导出只在无活动事务、无未保存草稿的上下文执行，失败保留请求，重试不触碰后续新请求。它是待执行业务操作，不按缓存生命周期删除。
- 媒体来源身份保存 ProviderKey + ResourceType + ExternalId，并建立非唯一反查索引；同一来源可以出现在多个独立本地作品中。每个作品每个提供方仍只保留一项绑定（ItemId + ProviderKey 唯一）。ResourceType 规范化为小写；未知历史来源保留 NULL，不从本地媒体类型猜测。人物/公司来源绑定唯一与媒体来源可重复是有意区分的业务规则。

## 文件、版本、分段与附加文件

```mermaid
flowchart LR
    M[MediaItem] --> V[MediaVersion]
    V --> P[VersionPart]
    P --> F[MediaFile/FileEntry]
    SR[StorageRoot] --> F
    F --> FA[FileAttachment]
    FA --> AF[MediaFile 附加文件]
    M --> MD[MediaMetadataDocument]
    MD --> F
    F --> FS[MediaFileMetadataSnapshot 原始探测]
    F --> D[FileDiscoveryState 最后发现来源]
    V --> US[UserMediaVersionState]
    P --> US
```

- 文件登记以 StorageRootId + NormalizedRelativePath 唯一，根可改址；文件 GUID、版本及附件关系保持。哈希和文件系统身份是识别证据，不触发作品合并。
- 默认标记在 MediaVersion，唯一过滤索引限制每个作品至多一个默认版本；VersionPart 有稳定 Id、顺序和文件外键。单文件同样走版本/分段。
- 按用户修订，字幕、歌词等跟随物理文件，通过 FileAttachment 关联，不复制到每个版本。附件有稳定 Id，自引用、重复关联、负顺序和循环被拒绝。
- 无播放文件的合集可以通过 MediaMetadataDocument 显式关联 NFO 文件。
- FileDiscoveryState 仅表示最后的扫描观察，不是作品库归属，也不是另一套文件位置。创建临时媒体或探测新作品不会由此添加 LibraryMembership；正式收录需要明确提交。
- 续播记录 VersionId + PartId，复合外键保证分段属于对应版本。UserMediaFileState 只存文件歌词偏好；作品收藏、播放次数等在 UserMediaState，不参与资料 Revision。
- FileAvailabilityStore 在事务外取得观察结果，事务内完整复核目录、文件坐标、内容修订和原状态再提交；只更新 Availability/MissingSince，不改变作品身份和资料。权限/IO 等无法确认的观察以空值表示，保留原状态；手动 Excluded 不被恢复。

## 正式图片和派生缓存

```mermaid
flowchart LR
    M[MediaItem] --> MA[MediaArtwork]
    P[Person] --> PA[PersonArtwork]
    S[Studio] --> SA[StudioArtwork]
    MA --> A[ArtworkAsset]
    PA --> A
    SA --> A
    A --> AD[UserData/Assets 持久目录]
    F[MediaFile] --> DC[可重建派生缓存]
    A --> DC
```

- 三种正式图片关联表均有真实实体与资产外键。用途、顺序、来源及手动选择属于关联；内容哈希只复用图片字节，不合并业务实体。
- Assets 使用相对位置并参与数据库归档。派生缩略图/播放预览由缓存服务重建，缓存清理不改正式图片选择。
- ArtworkAsset 引用生命周期由数据库触发器维护；无引用满七天才允许回收，清理与保存/归档使用现有互斥协议。
- LinkedImages 保留的是派生图片文件关联，不是人物、公司或媒体正式图片的权威表。

## 版本、约束与迁移

- 可编辑媒体、媒体库、播放列表、存储根和人物/公司资料用整数 Revision；时间仅表示 UTC 审计，不当作并发令牌。空人物/公司资料与身份资料壳的版本 0 有明确语义，首次正式资料保存变为 1。
- 新增 AggregateStorageInvariants 增量迁移：数据库拒绝非法聚合版本和负播放列表顺序；升级遇到已有非法值停止，不静默修正记录。重排使用不重叠的正数临时区间，仍在一个事务中完成。
- schema 自检核对列、主键、外键、索引及其谓词、CHECK、自定义视图/触发器、全文索引，以及 SQLite 完整性和外键检查。
- 已有重建基线之后继续增量迁移。旧结构无自动破坏性升级；归档/重建需要明确流程，不在普通启动时静默删除。
