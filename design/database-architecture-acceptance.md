# 数据库架构验收矩阵

核对日期：2026-10-01。范围按用户最新要求限定为 SQLite schema、Data 保存/维护服务及其数据契约。界面交互、播放器实际操作、联网提供方改造和规模性能优化不作为本次架构验收门槛。这里的“具备”表示已有代码与自动化测试，不表示实际用户库已执行本轮新增迁移。

| 架构项 | 当前实现与约束 | 自动化证据 |
|---|---|---|
| 名称与身份分离 | 媒体、合集、人物、公司、媒体库、播放列表使用 GUID；人物/公司名称普通索引，媒体名称不唯一；标签/流派按规范化名称复用 | StudioIdentityTests、PersonIdentitySearchTests、MediaCardIdentityTests、ClassificationIdentityTests |
| 多库收录 | LibraryMembership 独立收录；默认新建独立作品，明确复用才共享；收录变化更新库/作品版本；发现/临时媒体/探测新建不从扫描来源隐式收录 | LibraryInclusionBoundaryBusTests、LibraryMembershipTests、ProbeLibraryIdentityTests、ProbeAlbumInclusionTests、ProbeAlbumInclusionBusTests |
| 来源身份 | 人物/公司完整来源键唯一；来源键格式和长度有数据库级防护；媒体 ProviderKey/ResourceType/ExternalId 非唯一反查，同来源不合并本地作品；每作品每提供方一个绑定槽；未知类型为 NULL | QualifiedMediaSourceIdentityTests、SourceIdentityInvariantTests、StudioIdentityTests、CreditMetadataStoreTests |
| 权威包含树 | MediaMembership.ChildId 主键、父子外键、非负顺序、禁止自引用/循环；类型与移动事务校验；MediaRoots 递归视图，不存父级副本 | CanonicalMembershipTests、MediaHierarchyStoreTests、DatabaseRedesignIntegrityTests |
| 横向关联 | MediaRelation 独立于包含树；花絮 MediaRelatedVideo 独立归属，修改校验视频与新旧所属作品的预期 Revision，并在事务内联动版本 | MediaRelationBoundaryBusTests、MediaRelationStoreTests、MediaRelatedVideoServiceTests、AggregateStorageInvariantTests |
| 稳定参与记录 | ItemPerson.CreditId 稳定；GroupOrder/SortOrder 分开；人物/职务/规范化角色唯一；数据库校验角色键与原文一致，CreditedAs 不绕过重复；公司 ItemId/StudioId 唯一 | DatabaseRedesignIntegrityTests、CreditRoleConstraintTests、UnifiedPeopleCreditsTests、MediaCreditAssociationStoreTests |
| 原子与并发 | 人物参与/人物公司资料具备草稿保护及外层保存点，资料/参与编辑器/候选分段读取采用一致事务，提交通知归属 Bus；可编辑聚合整数 Revision；EF 条件更新及保存接口校验预期版本；新人物、关系、字段保护、管理状态一起提交；播放状态独立 | CreditReadTransactionTests、CreditTransactionBoundaryTests、CreditCommitNotificationTests、CreditConcurrentWriterTests、DatabaseRedesignIntegrityTests、AggregateStorageInvariantTests、CollectionAssignmentConcurrencyTests、ReclassificationWriteContractTests、CollectionCreationConcurrencyTests |
| 直接导入目标确认 | 除 Skip 外强制原始 ExpectedTargets，事务内复核目标/祖先媒体集合及 Revision/类型/父级、缺失显式 ID、正式收录库完整集合/版本和列表版本，已有草稿或季出现亦拒绝旧快照；失败保存点回滚与原请求重试，Bus 不提前通知 | DirectImportConfirmedSnapshotTests、DirectImportTargetSnapshotTests、DirectImportLibrarySnapshotTests、DirectImportInventorySnapshotTests、DirectImportNotificationTests |
| 整理导入文件确认 | v4 预览 token 绑定请求路径集合及已有文件修订/坐标/状态、存储根、扫描归属/根配置/库修订、版本分段占用和附件；提交事务内复核，变化拒绝原预览，故障整批回滚与同请求重试；不从扫描根推断正式收录 | OrganizationImportInventoryTests、MediaOrganizationServiceTests、MediaOrganizationBusTests |
| 删除与解除 | 显式预览 token，事务内复核范围及相关聚合版本，失败整批回滚；外层保存点不提前通知；旧无预览 Bus 接口移除 | MediaDeletionServiceTests、DeletionWriteContractTests、DeletionContractBusTests |
| 版本与分段 | MediaVersion 保存默认标记，过滤唯一索引；VersionPart 稳定 ID/文件外键/唯一顺序；默认引用不需要循环两次保存 | FileParticipationBoundaryBusTests、MediaVersionStorageTests、VersionFileLookupTests |
| 文件与附件 | StorageRoot + 相对路径唯一，文件身份独立于作品；显式更新 ID 缺失时拒绝，不复活已删除记录或接管同路径新身份；用户修订采用物理文件附件，自引用/重复/负序/循环受约束；合集 NFO 独立文档关系 | PreparedFileRegistrationTests、PreparedFileRegistrationBusTests、PreparedSidecarTests、PreparedSidecarBusTests、PreparedImportBusTests、PreparedImportProbeTests、ImportProbeConfirmationTests、PreparedFileFactsTests、PreparedFileFactsBusTests、PreparedProbeWriteTests、PreparedProbeBusTests、ProbeConfirmationTests、ProbeDerivedArtworkTests、ThumbnailPreparedBusTests、ProbeArtworkTests、ProbeArtworkBusTests、ArtworkInventoryPreparedTests、BatchFileStateBoundaryTests、BatchFileStateBoundaryBusTests、FileInventoryWriteBoundaryTests、FileInventoryPipelineBusTests、StorageRelocationConfirmationTests、StorageRelocationConfirmationBusTests、StorageLocationBoundaryTests、StorageLocationBoundaryBusTests、StorageLocationStoreTests、FileAttachmentStoreTests、PhysicalFileRolesTests、FileLocationBoundaryTests |
| 文件状态 | 文件坐标/内容修订/原状态一致快照提交；改址、人工排除、文件集合变化拒绝；不更新作品或版本关系 | FileAvailabilityStoreTests |
| 版本播放状态 | 版本/分段复合外键，不串到其他版本；状态更新不制造资料编辑冲突 | UserMediaStateServiceTests |
| 持久资产 | ArtworkAsset 哈希复用字节，三个真实实体图片外键表，Assets 相对位置；人物／公司两阶段请求绑定原版本/实体/数据库并保持图片租约，提交不读取图片；无引用宽限期与保存/归档互斥 | MetadataScraperBusTests、MediaPreparedMetadataTests、CreditPreparedImageTests、CreditPreparedWriteBusTests、CreditMetadataBusTests、ArtworkAssetStorageTests、ArtworkReferenceLifecycleTests、ArtworkMaintenanceTests |
| 派生缓存 | 源身份、内容修订、生成器版本和用途组成缓存键；2 GiB 回收及 24 小时负缓存，不改正式图片选择 | DerivedCacheKeyTests、DerivedCacheMaintenanceTests、DerivedCacheGenerationTests |
| 查询与搜索 | 数据库筛选/稳定排序/游标；FTS5 trigram 可重建，短搜索有数据库回退；卡片投影与详情/播放分开 | CollectionReadBoundaryTests、FileReadBoundaryTests、MediaBrowseReadBoundaryTests、PlaylistReadBoundaryTests、MediaLibraryCursorTests、MediaCreditsServiceTests、SearchIndexTests、PersonIdentitySearchTests |
| NFO 提交后请求 | MediaNfoExports 与资料同事务提交，真实作品外键/级联及时间/次数 CHECK；外层事务不导出，提交后显式重试/启动恢复，损坏 NFO 保留请求；导出后完成标记失败重试不覆盖原备份；应用内同路径串行、已观察文件变化拒绝，新出现文件不覆盖（外部程序最后复核后竞争限制见实施记录）；完整全量及故障测试见实施记录 | MediaNfoExportStoreTests、LocalMetadataExportBusTests、DatabaseMigrationTests |
| 后台任务与用户状态事务 | 整理建议五个写入、用户状态六个写入统一草稿保护、自有事务/外层保存点、失败回滚及 finally 清理；播放版本与作品汇总原子保存，不递增媒体资料 Revision | AudioLyricsPreferenceBoundaryTests、AudioLyricsPreferenceBoundaryBusTests、SuggestionQueueWriteBoundaryTests、UserStateWriteBoundaryTests、BackgroundStateBoundaryBusTests |
| 维护生命周期 | 过期提供方缓存及已结束任务分批清理；缓存直接写入拒绝业务草稿并支持外层保存点/故障重试；运行中任务、来源、撤销历史保留 | RefreshJobWriteBoundaryTests、RefreshJobReadBoundaryTests、RefreshJobBoundaryBusTests、ProviderCacheWriteBoundaryTests、ProviderCacheIsolationTests、DataRetentionTests |
| 归档与恢复 | SQLite Backup API 一致归档及图片清单；不包含外部媒体/派生缓存；新目录校验后发布，失败保留旧目录 | DatabaseArchiveTests、DatabaseRestoreTests、DatabaseRebuildTests、ArchivePublicationTests |
| schema 自检 | 列、主键、外键、索引谓词/定义、CHECK、视图、触发器、搜索结构及 SQLite 完整性/外键检查；新结构基线之后正常增量升级 | DatabaseMigrationTests、DatabaseRedesignIntegrityTests、AggregateStorageInvariantTests、QualifiedMediaSourceIdentityTests、SchemaUniquenessBoundaryTests、SchemaCheckBoundaryTests |

## 当前验收与范围边界

- 最新已完成全量：Core 1111/1111、WinUI 构建及确定性测试 516/516；最新 schema 修复专项 62/62 已通过；Metadata 最近全量 101/101（本轮未修改）。当前数据库架构范围的逐项核验及最终结论见 database-architecture-final-audit.md 和 database-redesign-progress.md 顶部；暂缓业务和实测另列。
- 媒体库、卡片、播放及人物/公司查询现共享 DataReadSnapshot，新增 48 例及两例不跟踪详情草稿保护测试；首轮相关专项 76/76 通过，追加详情及文件服务回归 105/105 通过，该阶段全量 Core 1034/1034、WinUI 516/516 通过；合集摘要/详情/作品分页和文件多段读取现亦接入，专项及本阶段最终结果见实施记录，不用旧阶段全量替代本阶段验收。
- 播放列表摘要/封面及多段详情已接通一致读取事务，新八例与既有 Core 播放列表专项 13/13、WinUI 构建及 Bus 专项 4/4 通过；其后媒体浏览阶段全量 Core 1034/1034、WinUI 516/516 已覆盖，详见实施记录。
- 启动恢复已移至队列 InterruptActiveAsync：原活动任务及其未完成参与项共用草稿保护、自有事务/外层保存点和失败清理；不改变终态父任务、已完成参与项或媒体资料 Revision。新增故障、重试、外层回滚和分批隔离及迁移回归专项 46/46、WinUI 全量 516/516 已通过，Core 阶段全量 976/976 通过，尚不据此宣告整个架构验收完成。
- 包含树保存已冻结原关系列表/预期版本，新增两例及包含/完整性/合集并发专项 28/28 通过，WinUI 最新构建及相关契约专项 19/19 通过，阶段最终全量 Core 1096/1096、WinUI 516/516 已确认。
- 库收录、存储根、文件登记/附件/探测、图片准备、后台队列/用户状态、横向关系通知及维护服务已分别完成对应专项。上述原计划架构条款的最终逐项核验已记录于 database-architecture-final-audit.md，已由最新 schema 修复后 Core 1111/1111、WinUI 516/516 全量确认；测试证据范围保留，不扩大为所有外部程序/文件系统竞争场景的保证。历史阶段的问题及修复过程保留在实施记录，本节不把已修复问题继续列为当前缺口。
- 直接导入 Data/Bus 要求原目标、文件库存、库及列表版本快照；现有 UI 导入会话仍未完整准备/传递全部快照。后续接入必须保留用户确认时的版本，不能保存时补取最新版本。该部分按用户要求暂缓交互，不作为本轮数据库架构实现范围。
- 媒体 ResourceType 已贯穿存储、编辑 DTO、快照、详情和整理 DTO，整理草稿显式类型已规范化及校验；旧提供方字符串 ID 仍可能缺少资源类型，以未知来源保存。联网提供方与 NFO 全链路完整类型传递属于后续业务接入，不声称已全部自动产生限定来源身份。
- 恢复目录扫描并发现新文件交给现有导入流程属于后续业务入口；文件发现/状态保存架构不等于该交互流程已完成。
- 附件按用户后续要求绑定物理文件，不再按最初计划绑定版本/分段；以当前文件关系为准。
- 严格十万媒体/百万关系基准已按用户要求暂缓。保留普通分页和约束正确性测试，不作未实测性能承诺。桌面主题、键盘、实际播放和返回状态仍需业务接入后手动验收。
- 测试使用隔离临时目录，不代表实际用户库已执行本轮迁移、重建或删除。保留用户库、归档、原始媒体和已有未提交修改；不根据自动化测试擅自宣告实际部署完成。

原计划条款逐项核验见 database-architecture-final-audit.md。详细测试命令、日志、历史失败和阶段结果见 database-redesign-progress.md。
