# 数据库架构最终逐项核验

日期：2026-10-01。依据为用户数据库重整计划及后续明确修订：附件绑定物理文件；暂不考虑交互；不要求严格大规模性能指标。本文件逐项记录架构实现与证据，不把原计划的交互、联网业务接入或实际用户库操作声明为完成。

当前结论：按用户最新限定的数据库架构范围，原条款的源码/专项核对及最新完整回归均已完成。最新 schema 唯一索引/CHECK 修复相关专项 62/62 通过；Core 全量 1111/1111（schema-constraint-final-core-full.log，9 分 44 秒）、WinUI 构建及确定性全量 516/516（schema-constraint-final-bus-full.log，4 分 23 秒）通过，均无失败或跳过，两个进程退出码均为 0。此前 1096/1096 为修复前历史证据。Metadata 本轮未改动，最近全量 101/101；既有编译警告保留于日志。

## 原计划条款与证据

表中“实现/约束”来自当前源码核对；测试名称用于定位具体覆盖，完整命令与日志在 database-redesign-progress.md。历史执行计划/基准只作为相应历史版本证据，不作当前代码性能承诺。

| 原条款 | 当前源码 | 实现/约束 | 对应证据 |
|---|---|---|---|
| 2.1 独立身份与同名 | KoukeiDbContext、MediaItem/Person/Studio/Playlist/MediaLibrary | GUID、非唯一名称、可选 Disambiguation；同名不构成复用依据 | StudioIdentityTests、PersonIdentitySearchTests、MediaCardIdentityTests、ClassificationIdentityTests |
| 2.1 分类词典 | ClassificationResolver、KoukeiDbContext/迁移分类索引 | 规范化名称复用分类词，业务关联传 ID；跨作品及分批解析 | ClassificationIdentityTests、ClassificationBatchTests |
| 2.1 公司及合集结构化写入 | MetadataStudioResolver、MediaCollectionService | 显式已有 ID、新建草稿或提供方身份；不按同名隐式选择 | StudioIdentityTests、CollectionCreationConcurrencyTests、MediaCollectionServiceTests |
| 2.1 限定来源身份 | CreditIdentityLookup、CreditMetadataConfiguration、MetadataPersonResolver | 提供方/资源类型/外部 ID；人物公司绑定唯一、冲突拒绝；媒体来源非全局唯一 | QualifiedMediaSourceIdentityTests、SourceIdentityInvariantTests、CreditIdentityBatchTests |
| 2.1 多库收录 | LibraryMembershipStore、MediaImportService、MediaFileService | 正式库收录独立于文件发现；默认独立作品、明确复用后共享资料和关系 | LibraryMembershipTests、ProbeLibraryIdentityTests、DirectImportLibrarySnapshotTests、LibraryInclusionBoundaryBusTests |
| 2.2 权威包含关系 | MediaMembership、MediaHierarchyStore、MediaMembershipWriter、MediaRoots | 子项最多一个直接父级、顺序属于关系、递归祖先、无重复父级外键 | CanonicalMembershipTests、MediaHierarchyStoreTests、DatabaseRedesignIntegrityTests |
| 2.2 横向关联 | MediaRelationStore、MediaRelatedVideoService | 独立于包含树；关系及相关端点 Revision 原子修改 | MediaRelationStoreTests、MediaRelationBoundaryBusTests、MediaRelatedVideoServiceTests |
| 2.2 人员参与 | ItemPerson、MediaCreditAssociationStore | 稳定 CreditId、人物组/组内顺序分开；人物/职务/规范化角色唯一，署名不绕过重复 | UnifiedPeopleCreditsTests、CreditRoleConstraintTests、MediaCreditAssociationStoreTests |
| 2.2 公司与图关系约束 | KoukeiDbContext、SqliteHierarchyConstraints | 公司每作品唯一；自引用、负序、循环、跨类型关系按数据库及事务校验 | DatabaseRedesignIntegrityTests、AggregateStorageInvariantTests、MediaHierarchyStoreTests |
| 2.3 整数并发版本 | KoukeiDbContext、SqliteAggregateInvariants、各聚合保存服务 | ExpectedRevision/条件更新、关联联动版本、UTC 审计时间；冲突不覆盖草稿 | CreditConcurrentWriterTests、AggregateStorageInvariantTests、ReclassificationWriteContractTests、PlaylistServiceTests |
| 2.3 独立运行状态 | UserMediaStateService、AudioLyricsPreferenceStore、MetadataStore | 播放/版本进度、文件运行状态、任务缓存不制造媒体资料编辑冲突 | UserStateWriteBoundaryTests、AudioLyricsPreferenceBoundaryTests、BackgroundStateBoundaryBusTests |
| 2.3 正式署名 | MediaCreditProjection、MusicAlbumRules | 从直接人员关系生成，明确清空后不从原标签或子作品 Artist 回填 | UnifiedPeopleCreditsTests、MusicAlbumRulesTests、PersonIdentitySearchTests |
| 2.3 原子提交与准备 | Prepared*、MediaImportService、MetadataStore、MediaOrganizationService | 探测/网络/正式图片准备在写事务外；原确认冻结复核；自有事务/外层保存点及失败重试 | PreparedFileRegistrationTests、PreparedSidecarTests、MediaPreparedMetadataTests、OrganizationTransactionBoundaryTests、DirectImportConfirmedSnapshotTests |
| 3 版本与分段 | MediaVersion、VersionPart、MediaFileService | 版本名称/版次/默认标记、默认唯一索引；单文件亦按版本/分段登记，无循环默认文件引用 | MediaVersionStorageTests、VersionFileLookupTests、FileParticipationBoundaryBusTests |
| 3 附件及进度 | FileAttachment、MediaMetadataDocument、UserMediaVersionState | 按用户修订绑定物理文件；合集 NFO 独立文档；版本/分段进度复合外键 | FileAttachmentStoreTests、PhysicalFileRolesTests、UserMediaStateServiceTests |
| 3 物理文件与位置 | StorageLocationStore、FileLocationLookup、MediaFile | 稳定 ID、存储根/相对路径、位置唯一及重定位；未归库可登记；哈希/文件系统身份不合并作品 | StorageLocationStoreTests、StorageRelocationConfirmationTests、FileLocationBoundaryTests、PreparedFileRegistrationTests、DerivedCacheKeyTests |
| 3 图片资产 | ArtworkAssetStore、ArtworkModelConfiguration | 内容哈希/尺寸/格式/相对位置；媒体/人物/公司真实图片外键，选择/用途属于关联 | ArtworkAssetStorageTests、ArtworkReferenceLifecycleTests、CreditPreparedImageTests |
| 3 持久与派生分离 | ArtworkAssetStore、DerivedCacheKey、DerivedCacheMaintenanceService | Assets 持久目录；源 ID/修订/生成器/用途/尺寸/时间点缓存键；清缓存不清正式选择 | DerivedCacheKeyTests、DerivedCacheMaintenanceTests、DerivedCacheGenerationTests |
| 3 缓存及资产回收 | DerivedCacheMaintenanceService、ArtworkMaintenanceService、AssetLifecycleLease | 缓存默认 2 GiB 与最近使用回收、负缓存 24 小时；资产无引用 7 天、引用复核及保存/归档互斥 | DerivedCacheMaintenanceTests、ArtworkMaintenanceTests、DatabaseArchiveTests、MaintenanceUnitOfWorkTests |
| 3 图片发布与失败 | ArtworkAssetStore、PreparedCreditProfileWrite、ArtworkMaintenanceService | 暂存原子发布后提交引用；宽限期回收孤立文件；缺图保留选择；仅管理应用目录 | ArtworkAssetStorageTests、CreditPreparedImageTests、ArtworkInventoryPreparedTests、ArtworkMaintenanceTests |
| 4 专用查询 | MediaLibraryCardQuery、MediaLibraryService、MediaCollectionService、MediaCreditsService | 卡片/详情/播放分开；过滤计数分页在数据库；多段读取共用快照且保留外层事务与草稿 | MediaBrowseReadBoundaryTests、CollectionReadBoundaryTests、FileReadBoundaryTests、PlaylistReadBoundaryTests、MediaVisibilityQueryTests |
| 4 相似候选 | SimilarityCandidateQuery | SQL 候选过滤、排序评分及数量限制，之后读取少量卡片 | SqliteSimilarityTests、MediaVisibilityQueryTests；历史执行计划/隔离基准见实施记录 |
| 4 搜索与游标 | SqliteSearchIndex、*Cursor、有效排序索引 | 规范化搜索/排序、ID 稳定游标、已知总数不重复统计；trigram 及一二字符子串回退 | SearchIndexTests、MediaLibraryCursorTests、MediaCollectionCursorTests、MediaFileCursorTests、CreditWorksCursorTests、AttentionFileQueryTests |
| 4 索引与批量读取 | CreditIdentityLookup、ClassificationResolver、ImportInventorySnapshotReader | 库/类型排序/人员公司反查/来源键索引，分类词与精确身份批量读取；执行计划和 SQL 数量有专项证据 | ClassificationBatchTests、CreditIdentityBatchTests、ImportPreflightQueryTests、AttentionFileQueryTests；历史执行计划见实施记录 |
| 4 WAL 与启动 | KoukeiDatabaseInitializer、KoukeiDatabase、MediaOrganizationSuggestionTaskQueue | 保留 WAL；旧 schema 明确要求重建；不静默补齐旧结构；启动中断恢复父子状态原子更新 | DatabaseMigrationTests、SuggestionQueueWriteBoundaryTests、MediaOrganizationServiceTests |
| 4 维护生命周期 | DataRetentionService、MetadataStore | 过期提供方缓存分批、已结束任务 30 天；活动任务/来源/撤销历史保留 | DataRetentionTests、ProviderCacheWriteBoundaryTests、RefreshJobWriteBoundaryTests、MaintenanceUnitOfWorkTests |
| 4 Bus 分层与契约 | Bus 接口/DTO、Data 准备/保存服务 | 读写职责分开，实体 ID/辨识信息/来源身份、版本与文件 DTO 分离，分页有游标；UI 不直接写数据库 | BusPublicApiBoundaryTests、MediaFileBoundaryContractTests、PreparedFileRegistrationBusTests、PreparedSidecarBusTests、PreparedImportBusTests、CreditReadTransactionTests |
| 4 NFO 数据库身份与导出 | MetadataPersonResolver、MediaNfoExportStore、MetadataStore | 本地 ID 校验数据库来源；资料同事务记录导出请求，实际 NFO 写入只在提交后；完整提供方/NFO 资源类型自动传递另属业务接入 | MediaNfoExportStoreTests、LocalMetadataExportBusTests、CreditIdentityBatchTests；Metadata 最近全量 101/101，未改动 |
| 4 重建归档 | DatabaseArchiveService、AssetLifecycleLease | Backup API 一致快照及图片清单，包含持久资产、排除派生缓存和外部媒体；引用图片缺失或校验失败不发布归档 | DatabaseArchiveTests、ArchivePublicationTests |
| 4 新目录与恢复 | DatabaseArchiveService.Rebuild/Restore、KoukeiSchemaVerifier | 新 schema/来源标识/Assets 目录；完整性校验后原子发布，失败保留旧目录及归档，恢复保留库身份和图片 | DatabaseRebuildTests、DatabaseRestoreTests、ArchivePublicationTests |
| 4 离线切换与退役 | DatabaseArchiveService.Retire | 有效归档、来源未变、完整 schema、独占/离线条件满足后才替换/退役；不删除归档恢复副本 | DatabaseRebuildTests（已关闭 WAL、来源变更、锁占用、归档损坏及原位切换） |
| 4 schema 全面自检 | SchemaDefinitionVerifier、KoukeiSchemaVerifier、Migrations | 列/类型/可空/主键/外键/唯一及过滤索引/CHECK/触发器/视图/FTS；实际数据不变量、foreign_key_check/integrity_check；单一新基线后增量迁移 | DatabaseMigrationTests、DatabaseRedesignIntegrityTests、AggregateStorageInvariantTests、SourceIdentityInvariantTests、SchemaUniquenessBoundaryTests、SchemaCheckBoundaryTests |

## 完成门槛与暂缓项

- 架构：上述模型、事务、资产、查询、维护、归档恢复及契约源代码/专项核对已完成；最新 schema 修复专项 62/62 与最终全量 Core 1111/1111 均通过，当前架构验收门槛已满足。
- WinUI：当前版本构建及确定性全量 516/516 通过（schema-constraint-final-bus-full.log）；原有编译警告见日志。没有手动桌面主题、文本放大、键盘和实际播放验收证据。
- 业务：导入 UI 完整传递原预览版本、完整提供方/NFO 资源类型自动传递、恢复目录扫描入口、实际交互与返回状态，按最新要求暂缓，不记为本次架构已完成。
- 性能：十万媒体/百万关系及当前 Release P95/内存/锁等待目标暂缓；历史隔离基准和普通分页/SQL 数量/执行计划证据不替代当前实测。
- 用户数据：所有本轮验证仅用隔离临时目录；不主动迁移、删除或重建实际用户库，不删除归档、原始媒体、字幕或 NFO。已具备工具不等于已部署操作。
- 工作区：保留全部已有未提交修改，不重置、清理或提交其他工作。
