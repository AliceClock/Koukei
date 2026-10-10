# 数据库重整实施记录

当前结论（2026-10-01）：按用户最新限定的数据库架构范围，逐项源码/专项核对及最终完整回归已完成。Core 1111/1111、WinUI 构建及确定性全量 516/516 通过；Metadata 未改动，最近全量 101/101。原计划条款与暂缓边界见 database-architecture-final-audit.md。该结论不代表导入/扫描交互、完整提供方接入、严格规模实测或实际用户库切换完成。

### schema 额外唯一与 CHECK 约束收尾（2026-10-01）

- 最终逐项核验继续检查实现细节时发现：旧 SchemaDefinitionVerifier 只验证预期索引及 CHECK 存在，可能漏过额外 UNIQUE/CHECK，从而把重新禁止同名实体或附加限制的库视为有效。此前候选最终验收结论已撤回；本节记录修复及最新全量证据，不将此前全量作为修复后证据。
- 增加每表完整非主键唯一索引集合比较，包括内联 UNIQUE 自动索引；已有预期唯一索引同样检查标志/列/定义，额外普通查询索引允许。新增七例覆盖五类实体姓名额外唯一、内联 UNIQUE 及普通非唯一索引。相关 schema/迁移/恢复/重建专项 50/50（schema-extra-uniqueness-focused.log，24 秒）通过。
- 新增 SqliteCheckDefinitions，按 SQL 引号/转义/注释识别 CHECK 及嵌套括号，比较完整表达式集合，保留字符串字面值及重复规则；等价字段引号/关键词大小写/空白/规则顺序可规范化，不把字面值中的 CHECK 当成约束。删除旧按模型表达式 Contains 的部分检查，避免漏掉额外规则以及字符串空白变化。首轮合并专项 61/61（schema-constraint-definitions-focused.log，27 秒）通过；追加等价数据库定义回归后，最终相关专项 62/62（schema-constraint-definitions-verified.log，27 秒）通过，无失败或跳过。
- 该阶段不修改 schema/迁移基线或实际数据库，只增强验证器及隔离测试；使用 bin/SchemaUniqueVerify/。当前源码 WinUI 构建及确定性全量 516/516（schema-constraint-final-bus-full.log，4 分 23 秒）通过，无失败或跳过；Core 最终全量 1111/1111（schema-constraint-final-core-full.log，9 分 44 秒）通过，无失败或跳过。两个原测试进程均取得退出码 0，当前阶段验收完成，不用旧全量替代当前代码证据。
- 保留既有未提交修改、历史日志、归档、用户库、资料图片及原始媒体。

### 当前数据库架构范围候选验收（2026-10-01，已被后续 schema 核对撤回）

- 以用户最新要求“暂时不用考虑交互，只要把数据库架构完成就行了”及“不要那么高的性能”为范围，完成原数据库重整计划模型/事务/文件/资产/查询/维护/归档恢复/契约条款逐项源码与测试证据核对；见 database-architecture-final-audit.md。本结论不把暂缓的交互、完整提供方/NFO 自动类型传递、扫描入口及规模实测记为已完成。
- 当前源码最终 Core 全量 1096/1096（architecture-final-core-full.log，8 分 35 秒）通过，无失败或跳过；使用 bin/HierarchyFreezeVerify/ 中已由专项构建的当前程序集，覆盖最新包含树请求冻结两例以及此前全部修改。WinUI 当前源码已由契约专项构建，最终确定性全量 516/516（architecture-final-bus-full.log，4 分 9 秒）通过，无失败或跳过；使用 bin/CreditsTests/ 当前程序集。全部进程均已取得退出码 0，无未收尾测试句柄。Metadata 本轮未改动，最近全量仍为 101/101；既有编译警告与各阶段修正前夹具失败日志保留。
- 逐项证据文件记录独立身份/来源键/多库收录、权威树/横向关联/稳定参与 ID、整数并发及原子准备提交、版本分段/物理附件、持久资产/派生缓存及生命周期、投影/分页/搜索/批量查询、维护/NFO 请求、Backup API/重建恢复/离线退役与完整 schema 自检；不以一次全量或没有搜索命中推定结构完成。
- 后续业务范围仍包括导入 UI 原确认全链路、完整提供方/NFO 资源类型自动传递、恢复目录扫描入口、实际桌面主题/键盘/播放/返回验收；严格大规模 P95/内存/锁等待基准按用户要求暂缓。架构工具具备且有隔离测试不表示实际用户库已执行新增迁移、切换或删除。
- 本轮没有用户库、正式资料图片、归档或原始媒体/字幕/NFO 修改；保留全部已有未提交修改，不提交或清理其他工作。

### 包含树请求冻结与维护架构核对（2026-10-01）

- MediaHierarchyStore.SaveAsync 在首次异步数据库操作前复制关系列表和预期版本字典，避免调用方在查询/保存期间改写原请求后安装未经校验的关系；成功/失败均 finally 清理跟踪。现有保存点、类型/循环校验和原子版本联动不变，不新增兼容入口或 UI。
- 新增两例分别在 SavingChanges 修改原关系列表、在查询实体被跟踪时清空原版本字典，验证原目的父级/顺序/版本联动及请求依据不受影响；相关包含/完整性/合集并发专项 28/28（hierarchy-frozen-request-focused.log，12 秒）通过。WinUI 本轮构建及相关契约专项 19/19（hierarchy-frozen-request-bus-focused.log，11 秒）通过；Core/WinUI 本阶段最终全量现已启动、尚未获得终态；使用独立 BaseOutputPath=bin/HierarchyFreezeVerify/ 避免覆盖上一阶段仍在运行的程序集。
- 最终维护核对已检查：DataRetentionService 使用独立工作单元、一写事务及 256 条分批清理，任务默认保留 30 天且有活动参与项的终态任务亦保留；MediaNfoExportStore 拒绝草稿/外层事务，仅完成实际导出不可变请求 ID；LibraryMembershipStore 读快照及条件更新/保存点/实际变化通知；DerivedCacheMaintenanceService 限定派生命名空间、2 GiB 默认容量及 24 小时负缓存；DatabaseArchiveService 使用 Backup API，重建退役要求有效归档/完整性校验/原源指纹和离线独占。对应专项已记录在前述维护阶段，不把源码核对单独当成故障验收。
- SchemaDefinitionVerifier 当前对照迁移出的期望库检查列/类型/可空/主键、外键、唯一/过滤索引定义、CHECK、循环/来源/资产触发器、视图与搜索结构，另检查实际记录不变量；完整性及外键检查由 KoukeiSchemaVerifier 执行。最终逐项证据核对继续，不仅根据表名或一次全量测试推定完成。人物/公司解析已核对结构化 ID/新草稿/提供方身份分支、歧义拒绝和批量来源查询；Bus/UI 生产源代码没有直接 SaveChangesAsync/ExecuteUpdateAsync/ExecuteDeleteAsync 调用。包含树冻结修改后的专项通过，但原合集/文件 Core 全量 1094/1094（file-collection-read-core-full.log，8 分 37 秒）已确认；当前最新源码最终全量 Core 1096/1096、WinUI 516/516 已确认，见顶部最终验收。
- 不操作实际用户库、资产、归档、原始媒体，保留已有未提交修改。

### 合集与文件读取一致快照（2026-10-01）

- MediaCollectionService.SearchAsync/GetAsync/GetItemsAsync 接入 DataReadSnapshot，合集计数、资料、图片、专辑署名/时长、季号及成员页共用自有/借用读取事务；原有类型过滤、游标及写入规则不变。新增十二例验证第二段 SQL 故障、重试、外层此前工作/最终回滚、缺失详情及草稿保留，合集及既有浏览专项 94/94（collection-read-boundary-focused.log，49 秒）通过。
- MediaFileService 的技术详情、ID/路径详情、物理归属、文件分页、版本/分段播放、按路径播放、登记/导入路径分批读取及待处理分页接入相同快照；MediaRelatedVideoService.GetForOwnerAsync 的多段花絮资料也接入。保留内部写入依赖的跟踪语义与原公共契约，不改文件事实、作品版本或 UI。
- 新增四十八例验证上述十二类读取 × 自有/外层 × 成功/第二段 SQL 故障，登记/导入路径夹具含 401 路径以跨分批 SQL；检查事务身份、草稿保留及调用方最终回滚。首轮文件夹具错用播放 DTO ItemId 导致编译失败，已改为 MediaItemId，保留 file-collection-read-focused.log。修正后的相关专项 116/116（file-collection-read-verified.log，55 秒）通过；追加分批路径/待处理后的最终相关专项 128/128（file-collection-read-final-focused.log，1 分 3 秒）通过。
- Core 本轮专项使用 BaseOutputPath=bin/CollectionReadVerify/，保留上一轮仍在运行的程序集；上一轮媒体浏览 Core 全量最终 1034/1034 已确认。WinUI 本轮最终全量 516/516（file-collection-read-bus-full.log，4 分）通过，Core 本轮最终全量 1094/1094（file-collection-read-core-full.log，8 分 37 秒）通过。
- 不操作实际用户库、正式图片、归档或原始媒体，保留已有未提交修改；架构逐项验收继续，暂缓交互、完整提供方接入及严格规模基准的边界不变。

### 媒体浏览多段查询一致快照（2026-10-01）

- 新增 DataReadSnapshot 共用只读事务边界，复用到播放列表及媒体库搜索、详情、播放、相似候选、分类摘要、卡片资料和人物/公司目录、详情及作品查询。自有读取事务才提交，嵌套查询借用同一事务；不保存/清理调用方草稿、不提交外层事务。单 SQL 的筛选及分区统计保持原查询。
- 媒体详情改为 AsNoTracking，返回数据库资料而非上下文里未保存的对象；原实体草稿和跟踪状态保留。公共 Bus/分页/播放契约、schema 和 UI 不变。
- 新增 48 例覆盖十二类入口 × 自有/外层 × 成功/第二段 SQL 故障，观察全部读取 SQL 同一事务，验证故障重试、外层此前工作/最终回滚及草稿保留；另两例覆盖简略/完整详情保留实体草稿而返回持久值。
- 首轮媒体浏览/播放列表/人员目录/游标专项 76/76（media-browse-read-focused.log，37 秒）通过；追加详情及文件服务回归 105/105（media-browse-read-verified.log，53 秒）通过；Core 全量 1034/1034（media-browse-read-core-full.log，8 分 8 秒）及 WinUI 全量 516/516（media-browse-read-bus-full.log，4 分 10 秒）通过，无失败或跳过。上一阶段 Core 全量 976/976 已确认，不将旧阶段全量作为本阶段最终验收。
- 后续核对发现 MediaCollectionService.SearchAsync/GetAsync/GetItemsAsync 仍在独立 SQL 中拼接合集摘要、计数、图片和作品页；当前卡片快照不能覆盖其外部计数/分页读取。下一步将合集查询接入同一快照并验证失败/外层事务，不以本轮媒体查询测试证明合集已验收。
- 本轮继续架构逐项核验，未操作实际用户库、资产、归档或原始媒体；保留已有未提交修改。

### 播放列表一致读取收尾（2026-10-01）

- PlaylistService.ListAsync/GetAsync 增加共用读取边界：摘要与封面、多段详情/文件/附件查询使用同一自有/借用事务；只提交自有读取事务，不保存或清理调用方草稿，不提交/释放调用方外层事务。公共 Data/Bus 契约、播放列表写入和 UI 不变。
- 新增八例覆盖列表/详情 × 自有/外层 × 成功/第二段 SQL 故障，检查全部 SQL 的事务身份、失败后重试、此前外层工作/最终回滚、未保存草稿、缺失详情。Core 新增及既有播放列表专项 13/13（playlist-read-boundary-focused.log，10 秒）通过；为避免覆盖仍在运行的上一阶段程序集，使用独立 BaseOutputPath=bin/PlaylistReadVerify/。
- WinUI 构建及播放列表 Bus 专项 4/4（playlist-read-bus-focused.log，7 秒）通过；本阶段未重新运行全量，不将上一阶段全量作为本阶段最终代码的全量证据。
- 上一阶段启动恢复的 WinUI 最终全量 516/516（startup-suggestion-bus-full.log，4 分 2 秒）已确认；Core 最终全量 976/976（startup-suggestion-core-full.log，7 分 39 秒）已确认。所有日志保留，未操作实际用户库/资料图片/归档/原始媒体。

### 启动整理任务中断事务收尾（2026-10-01）

- 删除 MediaOrganizationService.InterruptActiveSuggestionTasksAsync，将启动恢复移至 MediaOrganizationSuggestionTaskQueue.InterruptActiveAsync，初始化器直接调用队列；不保留旧便捷方法。父任务/参与项共用已有草稿保护、自有事务/外层保存点及 finally 清理。
- 一致事务内读取原活动任务 ID，每批 400 项更新对应父任务及未完成参与项；保留已完成参与项和终态父任务下的参与项，重复恢复返回零且不改审计值。不递增媒体资料 Revision。
- 新增自有/外层故障回滚与同请求重试、草稿保留、401 任务分批/终态隔离及幂等四例；扩展既有边界夹具并迁移服务历史测试。首轮相关专项 37/37（startup-suggestion-boundary-focused.log，23 秒）通过；追加分批及迁移回归 46/46（startup-suggestion-boundary-final-focused.log，27 秒）通过。中间一轮分批夹具用高于存储精度的当前时间导致断言失败，已改为固定整秒时间，保留原失败日志 startup-suggestion-boundary-verified.log。
- 上一轮最终全量已确认 Core 972/972、WinUI 516/516；本轮 WinUI 最终全量 516/516（startup-suggestion-bus-full.log，4 分 2 秒）通过，Core 最终全量 976/976（startup-suggestion-core-full.log，7 分 39 秒）通过。不操作用户库、资产、归档或原始媒体，保留已有未提交修改。

### 横向媒体关联通知及维护入口核对（2026-10-01）

- MediaRelationStore.SaveAsync 复制原关系/版本输入，返回实际变化并统一 finally 清理；无变化仍复核原请求各端点版本，关系和两端版本继续共用事务/保存点。MediaRelationsBus 仅在自有实际提交后发布通知，外层、失败和无变化不通知。
- 新增 Bus 四例覆盖添加/解除 × 自有/外层，在关系修改及首个媒体版本改变后让第二个版本更新故障，验证关系/两端版本/审计值恢复、此前外层工作及最终回滚、原请求重试、重复/过期保存及草稿保留。首轮夹具 MediaRelation 引用歧义导致编译失败，已限定 Bus DTO 修正；WinUI 构建及相关专项 26/26（relation-boundary-bus-verified.log，26 秒）通过。关联及整理/撤销 Core 回归 42/42（relation-boundary-core-focused.log，21 秒）通过。
- 资产/缓存/归档/恢复/重建/保留期限专项 53/53（maintenance-final-audit-focused.log，17 秒）通过。已核对正式资产清理的租约/引用复核/隔离恢复、派生缓存命名空间与占用保护、SQLite Backup API/引用图片清单、恢复校验及同级暂存目录发布；原始媒体不纳入派生缓存清理或归档复制。另新增维护单元边界四例，验证资产回收/记录清理拒绝草稿和外层事务且文件与记录保留，4/4（maintenance-unit-boundary-focused.log，5 秒）通过。
- WinUI 本轮构建/确定性全量 516/516（relation-boundary-bus-full.log，4 分 2 秒）通过，无失败或跳过；Core 最终全量 972/972（relation-maintenance-core-full.log，7 分 21 秒）通过，无失败或跳过。维护审计发现具体剩余入口：MediaOrganizationService.InterruptActiveSuggestionTasksAsync 启动恢复的父任务/参与项更新尚未共用事务，须移入队列保存边界并覆盖故障及外层回滚；不把上述已验证维护服务的专项视为所有启动写入的验收。
- 没有 schema/UI、实际用户库、资产、归档或原始媒体操作，保留已有未提交修改。

### 歌词偏好读写下沉 Data（2026-10-01）

- 新增 Data AudioLyricsPreferenceStore 和内部值 DTO，注册作用域服务；AudioLyricsPreferencesBus 仅做 Bus/Data 值映射，删除直接数据库查询/保存。保留文件专属偏好、路径规范化、±30000 ms 校验及既有公共 Bus 契约。UI 的外部文件偏好存储和播放交互不变。
- Data 读取采用一致自有/借用事务，音频参与资格校验和偏好读取共享快照。保存拒绝无关草稿，支持自有事务/外层保存点及 finally 清理；新建/更新失败保留此前外层工作，原请求可重试。不修改媒体资料 Revision、文件 ContentRevision、进度或附件。重复保存不改变审计时间。
- 新增 Core 11 例，覆盖插入/更新 × 自有/外层故障回滚/重试、此前工作和最终回滚、草稿保留、读取事务、未知/非音频文件及越界偏移。Core 专项 11/11（lyrics-boundary-core-verified.log，8 秒）通过；首轮夹具 Audio 别名与 Koukei.Audio 命名空间冲突导致编译失败，已修正，原日志保留。
- 新增 Bus 两例，覆盖上述自有/外层保存、失败重试、最终回滚及草稿读取不保存；WinUI 本轮构建及相关专项 9/9（lyrics-boundary-bus-focused.log，10 秒）通过。WinUI 本轮构建/确定性全量 512/512（lyrics-boundary-bus-full.log，4 分 18 秒）通过，无失败或跳过；Core 全量 968/968（lyrics-boundary-core-full.log，7 分 19 秒）亦通过，无失败或跳过，Metadata 未修改。
- 当前生产 Bus/UI 源码不再直接调用 SaveChangesAsync/ExecuteUpdateAsync/ExecuteDeleteAsync。通知审计定位下一项 MediaRelationsBus：仍无条件发布，须区分自有提交、外层和无变化；不以本次分层收尾宣告整个架构完成。
- 本轮不改变 schema 或 UI，不操作实际用户库、资产、归档或原始媒体，保留已有未提交修改。

### 批量文件状态读取/保存与通知边界（2026-10-01）

- MediaFileService 的批量 SetAvailabilityAsync/RetryProbesAsync 复制 ID 输入，统一使用既有 WriteFileInventoryAsync。分段读取、目标存在性校验、状态修改及保存共享自有事务/外层保存点；删除 SaveBatchFileStatesAsync 旧的仅保存包装，finally 清理覆盖读取失败和无变化路径。重复请求返回实际变化标记，保持文件 ID/坐标/内容修订及媒体关系不变。
- MediaAttentionBus 注入同作用域数据库上下文，只在自有事务实际改变并提交后发布一次；外层、失败、草稿及无变化操作不提前通知。公共 Bus 命令签名保留，UI 未修改。
- 新增 Core 8 例：两类批量写入 × 自有/外层故障回滚与原请求重试、外层此前工作及最终回滚、无变化、草稿保护，以及 401 个文件两段 SQL 的读取事务检查。Core 新增/既有相关专项 35/35（batch-file-state-boundary-core-focused.log，19 秒）通过。
- 新增 Bus 四例覆盖上述通知规则及外层工作/最终回滚/草稿保留；本轮 WinUI 构建及相关专项 12/12（batch-file-state-boundary-bus-focused.log，15 秒）通过。WinUI 本轮构建/确定性全量 510/510（batch-file-state-boundary-bus-full.log，3 分 24 秒）通过，无失败或跳过；Core 最终全量 957/957（batch-file-state-boundary-core-full.log，5 分 53 秒）通过，无失败或跳过；既有警告保留，Metadata 未修改，最近全量仍为 101/101。
- 继续审计时定位 AudioLyricsPreferencesBus 仍直接保存数据库，需将其读写下沉 Data 并补齐草稿保护、失败清理及外层事务。这是下一项架构收尾，不因播放器交互暂缓而免除。
- 本轮没有 schema、UI、实际用户库、资产、归档或原始媒体操作，保留已有未提交修改。

### 整理建议任务与播放状态写入边界（2026-10-01）

- MediaOrganizationSuggestionTaskQueue 四个公开写入统一草稿保护、自有事务/外层保存点及 finally 清理。入队的 ID 数组先复制，查询去重与创建在同一事务内；领取不再强制新开事务，父任务与参与项一起改变；重新入队在同一事务中读取原任务并创建新任务。失败保留外层此前工作，原请求可重试。
- UserMediaStateService 六个保存入口采用同一边界，版本进度/播放次数与作品状态一次提交；失败一起回滚并清理跟踪，不连带提交无关草稿。播放与用户状态仍独立于媒体资料 Revision，公开 Bus 契约及现有播放行为保留。
- 新增 Core 故障及草稿测试 30 例，涵盖十类操作、自有/外层、最终回滚、原请求重试、状态/时间/计数恢复。队列专项 14/14（suggestion-queue-boundary-verified.log），合并播放/队列及既有 Core 专项 39/39（background-state-boundary-focused.log，15 秒）通过。队列第一轮夹具误用了没有 Id 属性的复合键实体导致编译失败，已修正；原日志 suggestion-queue-boundary-focused.log 保留。
- 新增 Bus 集成两例，覆盖自有/外层、去重入队/领取/完成、用户状态更新、最终外层回滚、无关草稿及媒体资料版本不变。WinUI 本轮构建及相关专项 26/26（background-state-boundary-bus-focused.log，28 秒）通过。WinUI 本轮构建/确定性全量 506/506（background-state-boundary-bus-full.log，3 分 28 秒）通过，无失败或跳过；Core 最终全量 949/949（background-state-boundary-core-full.log，5 分 47 秒）通过，无失败或跳过。既有编译警告保留；Metadata 未修改，最近全量仍为 101/101。
- 本轮不改变 schema 或 UI，不操作实际用户库、资产、归档或原始媒体。其他保存/维护入口的最终逐项审计仍需完成。已定位下一项：MediaFileService 的批量 SetAvailabilityAsync/RetryProbesAsync 在写事务外分段读取，虽已有故障批量回滚测试，仍需收拢为读取与保存同一边界并验证外层此前工作与最终回滚。

### 存储根改址原确认（2026-10-01）

- 新增数据库绑定的原始来源快照，包含选中根/嵌套根、文件位置/内容修订/扫描归属、扫描根配置与关联库 Revision；列表在一致读取事务中提供快照，编辑器保留所选行的原快照，刷新不自动替换草稿依据。
- 改址采用 ConfirmRelocationAsync → RelocateAsync：先复核原来源，再冻结目标根/扫描根/库身份及版本和目标文件位置；提交前整组复核。删除旧 ID＋Revision＋Path 改址重载，Bus 只暴露不透明确认对象，不泄漏 Data 类型。外层保存点、失败回滚、原请求重试和自有实际提交通知保持。
- 探测运行状态和无关存储根不制造改址冲突；源/目标相关变化、同版本目标库重新绑定及跨数据库请求均拒绝。改址只更新数据库位置，不移动原始文件。
- 最终 Core 专项 22/22（storage-confirmation-core-final-focused.log）；Bus/编辑器/公开接口专项 11/11（storage-confirmation-bus-focused.log）；本轮 WinUI 构建及确定性全量 504/504（storage-confirmation-bus-full.log，3 分 29 秒）通过。最终 Core 全量 919/919（storage-confirmation-core-final-full.log，5 分 41 秒）通过，无失败或跳过。修正前全量 918/918（storage-confirmation-core-full.log，5 分 56 秒）亦通过，但不作为最终代码验收。既有编译警告保留，Metadata 未修改，最近全量仍为 101/101。
- 下一轮逐项审计已定位 MediaOrganizationSuggestionTaskQueue 与 UserMediaStateService：部分公开保存直接调用 SaveChangesAsync，草稿保护、失败清理及外层边界尚无完整验证。本条不宣告整个架构完成；没有实际用户库、图片资产、归档或原始媒体操作。

### 媒体库收录事务与通知收尾（2026-10-01）

- LibraryMembershipStore.SetIncludedAsync 返回实际关系变化标记，仍在所有请求（包括无变化）前复核原 LibraryRevision 与 ItemRevision；收录/解除、库与作品 Revision 在同一事务/外层保存点提交。统一 finally 清理跟踪，失败整组回滚，保留原请求可重试；草稿保护保持在清理/事务之前。
- LibraryMembershipBus 移除外层事务拒绝，只在自有实际提交且关系改变时发布通知；外层、失败、无变化操作不通知。公共接口保持原两个实体及各自预期版本，不内部补取最新版本或推断包含树收录。
- Core 收录/发现归属/专辑收录专项 14/14（inclusion-boundary-core-focused.log，13 秒）、WinUI 构建及新增/既有收录专项 9/9（inclusion-boundary-bus-verified.log，15 秒）通过。新增五例覆盖添加/解除 × 自有/外层：在关系及库版本更新后让最终作品更新故障，验证关系/时间/两个版本一起恢复、外层此前工作及最终回滚、原请求重试、重复操作及过期无变化请求通知、草稿保留和实体删除。首轮八例通过，一例测试夹具 EF ExecuteDelete 翻译失败（未到保存逻辑），已用参数化 SQL 模拟外部删除并重跑全部专项通过；首轮日志 inclusion-boundary-bus-focused.log 保留。
- Core 全量 909/909（inclusion-boundary-core-full.log，7 分 42 秒）及 WinUI 本轮构建/确定性全量 502/502（inclusion-boundary-bus-full.log，3 分 58 秒）通过，无失败或跳过；使用上述专项已重建的当前程序集，既有警告保留。Metadata 未修改，最近全量 101/101。本轮没有 schema、UI、实际用户库、资产、归档或原始媒体操作。
- 存储根改址的嵌套根/扫描根/关联库原始完整确认和其他后台/资产写入逐项最终审计仍未完成，不以本入口通知收尾作为整个架构验收。

### 存储根事务边界与无变化通知（2026-10-01）

- StorageLocationStore.RegisterAsync/RelocateAsync 共用草稿保护、跟踪清理、自有事务/外层保存点边界。重复登记在同一事务读取状态后返回无变化；改址仍复核选中根 ExpectedRevision，无变化路径也不得绕过版本检查。HasChanges 为内部保存结果，读取页/状态显式投影 false，不改变公开 StorageLocation DTO。
- StorageLocationBus 在操作前记录是否拥有最终提交，只有自有实际变更时通知；重复登记、无变化改址、外层事务及失败不提前发布。关联文件坐标重分配、祖先存储根版本、扫描根路径、库版本及嵌套根修改仍一起提交，后期故障整批回滚并允许原请求重试；不移动物理媒体。
- Core 既有存储根/导入确认专项 18/18（storage-boundary-core-baseline.log，13 秒）、新增与既有存储根专项 12/12（storage-boundary-core-focused.log，8 秒）、WinUI 构建及存储根/编辑器 Bus 专项 7/7（storage-boundary-bus-focused.log，8 秒）通过。新增覆盖登记/改址 × 自有/外层晚期故障、原请求重试、原文件字节及 ContentRevision 保留、外层此前工作及最终回滚、无变化标记/通知、草稿与过期请求。初次构建发现 EF 表达式树不能省略新增可选构造参数，已显式投影 false 后重新构建与专项通过。
- Core 全量 909/909（storage-boundary-core-full.log，7 分 39 秒）及 WinUI 本轮构建/确定性全量 497/497（storage-boundary-bus-full.log，3 分 52 秒）通过，无失败或跳过；使用上述专项已重新构建的当前程序集，既有警告保留。Metadata 未改动，最近全量 101/101。没有 schema、UI、实际用户数据库、资产或原媒体操作。
- 此阶段只收拢事务与通知；改址目前仍由单个选中根 Revision 校验，涉及嵌套根、扫描根、关联媒体库的原始完整确认尚需接通，不把事务内读取这些当前版本当作用户原确认。最终审计另发现 LibraryMembershipBus.SetIncludedAsync 仍拒绝外层事务且无变化时通知，需继续处理；其他后台/资产入口逐项审计仍未完成。

### 文件登记原确认与公开准备/提交（2026-10-01）

- Data 删除旧 RegisterFileAsync，新增 ReadFileRegistrationConfirmationAsync/PrepareFileRegistrationAsync/CompleteFileRegistrationAsync。确认要求调用方原 ExpectedRevision，并在一致读取事务绑定数据库来源、目标路径原身份或缺失、作品及祖先/收录、附件父文件及全部共享所属作品状态；选项复制冻结，多文件附件必须明确选择父文件。准备拒绝无关草稿及已有事务，复核原确认后在事务外读取物理事实；附件复用 PreparedSidecarWrite，播放文件/独立 NFO 保存同样只使用冻结事实。
- 提交首先复核原目标和父文件，之后在单一事务/外层保存点登记文件及添加版本/文档/附件，失败清理并支持同冻结请求重试。既有文件复用不改其观测事实；HasChanges 区分重复参与与实际变化。Core 历史夹具改用显式命名的测试专用 RegisterFileFixtureAsync，正式 API 不保留旧无确认方法；外层事务夹具先准备再提交，文档故障改为同一冻结请求重试。
- IMediaFileBus 登记新增公开原确认、准备和提交；RegisterFileAsync 仅接收 FileRegistrationConfirmation 并组合两阶段方法，删除 GUID/路径便捷重载及内部补取当前 Revision/共享作品版本路径。两个只读 Bus DTO 内部持有 Data，不向公开属性泄漏。登记通知仅自有实际提交时一次；重复参与不通知，外层/失败无提前通知。
- 媒体库自动发现传递原列表条目的 Revision，并保留原确认至登记；播放器后台自动发现建立新的后台请求，通过媒体 Bus 获取该请求的作品版本后确认目标并提交。这里不增加交互/视觉功能，也不将后台当前请求读取作为用户编辑草稿的版本替代；已有后续界面确认传递范围仍按验收矩阵保留。
- Data 登记/版本相关专项 45/45（file-registration-prepared-core-focused.log，22 秒）及精确故障异常类型后的新增类 7/7（file-registration-prepared-core-verified.log，7 秒）通过；既有 Bus 版本/歌词/待处理/附件 23/23（file-registration-prepared-bus-baseline.log，26 秒），新增登记及业务相关专项 25/25（file-registration-prepared-bus-focused.log，30 秒）通过。新增覆盖播放/附件 × 自有/外层故障回滚、冻结文件删除后重试、共享版本联动、重复登记无变化、晚出现目标/父文件修订拒绝、原作品版本、草稿/外层准备、跨库、处置和旧公开重载不存在。首轮历史夹具仍在外层事务内准备导致一例失败，已改为事务前准备并重跑相关测试通过。
- Core 全量 904/904（file-registration-prepared-core-full.log，6 分 22 秒）及 WinUI 本轮构建/确定性全量 495/495（file-registration-prepared-bus-full.log，3 分 33 秒）通过，无失败或跳过；使用上述专项重建的当前程序集，既有警告保留。Metadata 未修改，最近全量仍为 101/101。本轮无 schema、布局、用户数据库、资产、归档或原始媒体修改。其他库/存储根/后台和资产写入的逐项最终审计仍未完成，不以完成登记契约代表完整架构验收。

### 附件原确认与事务外冻结准备（2026-10-01）

- FileAttachmentStore.ReadAsync 在一致事务内同时读取关系、全部共享所属作品版本及原文件确认；FileAttachmentEditState 改为内部构造的只读 Bus DTO，携带不公开 Data 类型的原确认。PrepareSidecarAsync 先冻结数组/版本字典，拒绝无关草稿与已有事务，复核原数据库/文件/所属作品/祖先和库存，再在同一读取事务确认目标路径原身份或缺失状态，关闭事务后读取文件事实。
- CompleteSidecarAsync 复核原确认与目标路径库存之后才登记新文件，文件长度/时间使用冻结值，不执行物理读取；新文件、关系及全部共享作品版本在同一事务/外层保存点提交，失败清理跟踪并保留原准备可重试。Data 的原字典式 SetSidecarAsync/RegisterSidecarAsync 切换为要求 FileAttachmentState 的准备/提交组合。
- IMediaFileBus 新增 PrepareSidecarAsync/CompletePreparedSidecarAsync；SetSidecarAsync 仅组合两阶段管线，外层事务必须提前准备。Bus 仅自有提交且 HasChanges 时通知，重复选择及重复清空不通知；处置后的准备对象和跨数据库请求拒绝。RegisterFileAsync 暂改用 Data 新签名以保持构建，但仍在内部取得最新状态并无条件通知，其公开原确认契约仍未完成。
- 既有 Core 附件/文件库存边界回归 33/33（sidecar-prepared-core-baseline.log，15 秒）通过；新增与既有附件专项 19/19（sidecar-prepared-core-focused.log，12 秒）、Bus 附件/歌词/版本/参与/待处理专项 36/36（sidecar-prepared-bus-focused.log，39 秒）通过。新增覆盖自有/外层故障回滚及同冻结请求重试、共享作品版本、文件删除后冻结事实、输入字典修改、原文件修订/晚出现路径、草稿/外层准备拒绝、外库及已处置对象、无变化通知和明确清空。首轮一例夹具试图在外层事务内准备无变化请求，按契约改为在自有事务用例验证无变化，重跑全部新类及相关回归通过；保留首轮失败属于夹具问题的记录。
- Core 全量 897/897（sidecar-prepared-core-full.log，5 分 29 秒）、WinUI 本轮构建及确定性全量 490/490（sidecar-prepared-bus-full.log，3 分 4 秒）通过，无失败或跳过；使用上述专项已重新构建的当前程序集，既有警告保留。Metadata 未修改，最近全量仍为 101/101。没有 schema、UI布局、用户数据库、资产、归档或外部媒体修改；实际界面用户选择前原确认传递属于后续业务接入范围。其他文件登记及后台/资产最终审计仍待完成。

### 删除旧无确认探测入口（2026-10-01）

- 删除 Data 的 CompleteProbeAsync，Data/Bus/测试均无该方法调用。六个 Core 历史测试文件改用仅存在于测试程序集的 ProbeFixtureExtensions，已知合成事实通过真正的 ReadProbeConfirmationAsync、PrepareConfirmedProbeAsync、CompletePreparedProbeAsync 管线提交；没有生产兼容重载。
- 外层事务及派生图片故障用例提前准备，失败后复用同一冻结请求，不在重试时读取新确认；缓存文件删除后仍使用原冻结事实。发现/正式收录用例先建立临时作品，再准备并打开外层事务，回滚恢复其初始 ID/Revision；临时作品本身的事务边界仍由既有文件库存测试覆盖。正式图片夹具保留外层图片租约，修改手选和清空时显式读取跟踪对象，以适配冻结提交返回脱离跟踪的对象。
- 相关专项 76/76（legacy-probe-removal-focused.log，29 秒）、Core 全量 892/892（legacy-probe-removal-core-full.log，5 分 28 秒）、WinUI 本轮构建及确定性全量 487/487（legacy-probe-removal-bus-full.log，3 分 5 秒）通过，无失败或跳过，既有警告保留。Core 使用专项已重建的当前程序集；Metadata 未修改，最近全量仍为 101/101。没有 schema、界面、用户库、资产、归档或原始媒体操作。
- RegisterFileAsync/SetSidecarAsync 的原请求版本、共享所属作品版本、事务外物理事实准备和提交通知仍需收尾；其他写入入口最终审计继续未完成，不把删除旧探测方法视为整个架构验收完成。

### 旧直接导入 Bus 调用路径切换（2026-10-01）

- IMediaFileBus.ImportFileAsync 强制接收 FileImportConfirmation；批量及 IMediaLifecycleBus.ImportFilesAsync 改为 IReadOnlyList<ConfirmedFileImport>。单文件/批量便捷提交只组合公开准备/提交，不内部读取新确认；有外层事务的调用须提前 PrepareFileImportsAsync，再在外层 CompletePreparedFileImportsAsync。移除旧 ImportFileFirstAsync/ImportPreparedProbeAsync 及整批旧登记/无确认探测逻辑，Bus 已无 CompleteProbeAsync 调用。
- 生命周期直接委托文件 Bus，不再按 AddedItems.Count 重复发布通知。准备允许显式 Skip 且相同原确认的批内重复路径，仅首项进入冻结准备，重复次数随准备对象保留并加入 SkippedDuplicateCount；原确认或策略冲突拒绝，仍在任何图片读取前完成全部映射与原确认验证。缺图重复项不准备无用图片。
- 媒体库既有辅助方法强制携带逐项原确认，不在保存时补取；保留分类规范化逻辑。这是调用数据契约修改，无布局/交互调整。现有实际导入窗口的其他原目标预览与专辑选择传递仍属于已记录的后续业务接入边界。
- UI 测试中的数据创建改用明确命名的 FileImportFixtureExtensions（仅测试程序集，输入为已知合成事实，读取原确认后调用生产新接口），生产没有旧无确认重载或兼容适配器。生命周期夹具通过同一文件 Bus 准备确认；事务故障夹具提前准备再借用外层事务，失败复用同准备重试。导入/生命周期/正式及派生图片/事务/分类专项 19/19（confirmed-import-cutover-focused.log，22 秒）通过；追加旧重载不存在、原确认过期及批内原确认冲突后契约类 6/6（confirmed-import-cutover-contract.log，11 秒）通过。
- WinUI 本轮构建及确定性全量 487/487（confirmed-import-cutover-bus-full.log，3 分 28 秒）通过，无失败或跳过，既有警告保留；使用契约专项已重新构建的当前程序集。Data/Metadata 本轮未改动，最近 Core 892/892、Metadata 101/101。Data CompleteProbeAsync 旧方法尚由 Core 历史测试夹具使用，虽无生产调用，仍需将其改为显式准备/提交后删除；不能声称旧方法已完全移除。RegisterFileAsync/SetSidecarAsync 契约亦继续待收尾。没有 schema、用户数据库/资产/归档或外部媒体修改。

### 直接文件导入的公开原确认与冻结提交接口（2026-10-01）

- IMediaFileBus 新增 ReadFileImportConfirmationAsync/PrepareFileImportsAsync/CompletePreparedFileImportsAsync。公开 FileImportConfirmation 显示规范化路径、原文件 ID（可空）及明确作品 ID；ConfirmedFileImport 强制原确认及请求，并冻结拒绝/跳过/复用策略。FileImportPreparedWrite 只公开只读路径列表，内部持有 Data 准备请求与图片租约，处置后拒绝提交，保留至重试或外层事务结束。
- 准备在首次 await 前映射全部调用方输入，拒绝缺失/无效确认、重复物理路径、草稿和已有事务。首先在一致读取事务中验证整批原确认，再进行任何可选图片准备；跳过已有作品的路径不会读取无用图片。每项随后交给 Data 冻结准备，期间失败释放全部已完成准备资源。保存复用 Data 整批原确认/库存复核与原子提交；自有事务有实际变化时通知一次，外层/失败/跳过/复用既有非音乐作品/空批次不通知。
- 既有准备 Bus 回归 6/6（prepared-import-bus-baseline.log，10 秒）、首轮新增故障/冻结/提前验证/跳过专项 3/3（prepared-import-bus-focused.log，6 秒）通过；增加跨库/复用/空批次/重复路径及公共接口递归类型检查后新类 5/5（prepared-import-bus-binding-focused.log，8 秒）通过。验证调用方修改列表与流数组不改变提交内容，后项 INSERT 故障整批回滚，原准备重试及外层最终回滚；公开 DTO/方法不泄漏 Data 类型。
- WinUI 本轮构建及确定性全量 486/486（prepared-import-bus-full.log，3 分 22 秒）通过，无失败或跳过；使用本轮专项重新构建的当前程序集，既有警告保留。Data/Metadata 本轮未修改，最近 Core 全量 892/892、Metadata 全量 101/101；不重复运行未改变的数据程序集全量。
- 新接口已具备原确认并发语义，但旧 ImportFileAsync/ImportFilesAsync、生命周期及媒体库辅助调用仍未切换；旧 CompleteProbeAsync 仍有三个生产调用，不能以新接口测试通过视为所有导入已经收拢。下一步切换调用方及旧方法签名并移除无确认路径，保留重复路径跳过及仅一次通知；RegisterFileAsync/SetSidecarAsync 继续待处理。没有 schema/UI、用户库、归档或外部媒体修改。

### 直接文件导入的 Data 冻结准备与整批提交（2026-10-01）

- 新增 PreparedImportProbeWrite：绑定探测前 ImportProbeConfirmation、冻结媒体/主文件/流/附件/图片集合和重复策略，记录原准备库存指纹及资产根。准备拒绝草稿及已有事务，在一致读取事务中复核原确认并记录新增路径库存，关闭事务后准备派生图片事实。注册探测与路径导入共用 PreparedProbeResourceLease，保留活动提交期间图片租约及处置延迟语义。
- MediaFileService 新增 PrepareImportProbeAsync/CompletePreparedImportProbesAsync。提交取得整批资源租约，统一在事务/外层保存点校验全部原确认、资产根和附件/缓存库存，然后才登记文件、保存作品和专辑；前项已计划的新文件/存储根/专辑不会使后项原确认被补取或重新解释。重复物理路径禁止在同一准备批次写入两次；策略在准备时冻结为拒绝/跳过/复用，已有非音乐作品复用返回完整既有资料，不重探整理后的文件事实。返回每项 HasChanges/Skipped 供后续 Bus 提交通知判断。
- 新增七例 Core：两条未登记歌曲共享新专辑草稿，后项 INSERT 故障回滚文件/存储根/作品/专辑，保留外层此前工作、同准备重试及外层最终回滚；输入流变动仍保存原冻结值；后项路径出现必须在任何前项登记前拒绝且原确认不能自动刷新；跨库/处置/草稿/外层准备保护；三类重复策略保留整理资料、事实和版本。相关专项 26/26（prepared-import-data-focused-final.log，13 秒）通过。测试清单 prepared-import-test-inventory.log 确认七例均被发现；测试方法可见性调整前后专项数量相同，不将其误记为缺失测试修复。
- Core 当前程序集全量 892/892（prepared-import-data-core-full.log，5 分 22 秒）通过，无失败或跳过。WinUI 首轮构建因 Audio Host 资产缺少 net8.0/win-x64 目标失败（prepared-import-data-bus-full.log）；默认及临时配置的沙箱还原均因用户 NuGet.Config 读取权限失败，随后经工具审批使用临时无源配置恢复 Audio Host 及引用项目的本地缓存依赖（prepared-import-audio-restore-approved.log），没有修改项目依赖版本。重新构建及确定性全量 481/481（prepared-import-data-bus-full-restored.log，2 分 56 秒）通过，无失败或跳过，既有警告保留。Metadata 未修改，最近全量仍为 101/101。
- 此阶段实现 Data 冻结提交，不等同于直接导入公开契约已经切换：ImportFileAsync/ImportFilesAsync 的旧生产路径和 CompleteProbeAsync 仍待替换；Bus 要先验证用户原确认再准备可选图片，批量去重/通知和 UI 数据传递须同步接通。RegisterFileAsync/SetSidecarAsync 亦继续待收拢。没有 schema/UI、用户数据库、归档或外部媒体修改。

### 文件参与和默认版本的事务与通知边界（2026-10-01）

- MediaFileService.AttachFileAsync 现返回实际保存后的作品 Revision，并统一使用已有 WriteFileInventoryAsync：拒绝无关草稿、清理跟踪、开启自有事务或外层保存点，故障回滚本次修改且保留外层此前工作。解除文件/分段和默认版本切换亦收拢至相同包装，覆盖保存前默认版本 SQL 更新及物理附件的共享作品版本写入。
- MediaFileBus 的 AttachFileAsync、DetachFileAsync、DetachVersionPartAsync、SetDefaultVersionAsync 仅在自有事务成功且实际版本改变时通知；借用外层事务、失败和无变化请求不发布。附加现依据 Data 提交结果判断变化，不在提交后补取当前版本来猜测本次修改。
- Data 基础回归 55/55（file-participation-boundary-baseline.log，22 秒）通过。新增九例 Bus 覆盖四类操作的自有/外层 SQL 故障回滚、原请求重试、外层此前工作/最终回滚、重复附加与重复默认选择、已有草稿与过期版本拒绝；连同版本/登记回归 22/22（file-participation-bus-focused.log，26 秒）通过。追加四例无播放作品 NFO 文档及共享物理文件附件，用原始 UPDATE 故障验证关系和全部所属作品版本回滚、相同请求重试及无变化通知；新增类合计 13/13（file-participation-all-branches-focused.log，18 秒）通过。
- Core 全量 885/885（file-participation-core-full.log，7 分钟）、WinUI 当前程序集确定性全量 481/481（file-participation-bus-full.log，3 分 47 秒）通过，无失败或跳过；使用本轮专项已重新构建的程序集，既有警告保留。Metadata 未修改，最近全量仍为 101/101。没有 schema、UI、用户数据库或媒体文件操作；专项使用临时隔离数据库。其他文件入口仍未完成最终审计，RegisterFileAsync 和 SetSidecarAsync 仍有通知及请求契约边界需要处理；本轮不声称它们已接通。未登记路径原确认尚待直接导入公开冻结准备/提交使用，旧 CompleteProbeAsync 生产调用仍需移除。

### 未登记导入路径的原始确认基础（2026-10-01）

- ProbeConfirmationService 新增 ReadImportAsync/ValidateImportAsync 和独立 ImportProbeTargetSelection/ImportProbeConfirmation，直接导入可在主文件尚未登记时记录路径不存在；已有路径记录原 FileId。确认绑定规范化路径、数据库路径/来源标识、明确作品/专辑/新专辑草稿选择，共用主文件库存、直接所属作品、祖先、正式库集合/版本快照。不为读取确认登记文件、选择作品或探测物理媒体。
- 原路径后来出现文件、原文件删除/同路径换身份、人员之外的作品/专辑版本与归属/收录变化、原先不存在草稿出现均拒绝旧确认。新增匹配存储根或匹配根迁移/版本变化亦纳入快照，避免未登记路径在保存时被悄然放入另一个存储根。已登记文件确认同时复用匹配根保护。
- 一致读取事务支持借用而不提交调用方事务；验证要求已有提交事务，拒绝其他目标/数据库及未保存草稿，拒绝后保留外层已完成工作和原草稿，不自动更新过期确认。
- 新增十一例 Core：路径出现、删除、同路径身份替换、目标专辑变更、新草稿出现、新文件所属作品、专辑收录变化、根迁移/新增、数据库/目标绑定及规范化等价路径、无物理文件读取或登记、已有草稿保护。首轮基础专项 28/28（import-probe-confirmation-focused.log，13 秒）通过；增加存储根保护后确认/准备/文件事实相关专项 30/30（import-probe-confirmation-root-focused.log，13 秒）通过。Core 全量 885/885（import-probe-confirmation-core-full.log，5 分 10 秒）、WinUI 重新构建及确定性全量 468/468（import-probe-confirmation-bus-full.log，2 分 42 秒）通过，无失败或跳过，既有警告保留。Metadata 未修改，最近全量仍为 101/101。
- 这是直接导入所需的原确认组件，尚未切换 ImportFileAsync/ImportFilesAsync；旧 CompleteProbeAsync 的三处生产调用仍保留，不能将组件测试通过视为导入契约完成。下一步需公开原确认、冻结整批输入/图片资源并在任何写入前验证全部原状态，再原子登记新文件与保存作品，最终删除旧入口。最终审计另发现文件附加/解除/默认版本 Bus 无条件通知问题，借用外层事务时会提前发布，尚待修正及专项验证。没有 schema/UI、用户数据库或外部媒体修改。

### 文件事实刷新整批原确认与冻结提交（2026-10-01）

- MediaFileProbeUpdate 强制携带实际探测前的 OriginalConfirmation；媒体库刷新在读取文件资料前捕获文件/作品原确认，保留到保存，不用提交时当前版本替代。IMediaFileBus 新增 PrepareFileFactsAsync/RefreshPreparedFileFactsAsync；公开 FileFactsPreparedWrite 仅携带文件 ID 和不透明准备内容，不泄漏 Data 类型。
- 准备同步复制整批输入和技术集合，拒绝重复物理文件、错误目标、业务草稿及已有事务；每项复核原确认并冻结新增附件库存。提交先取得全部准备资源租约，在单一事务或外层保存点内校验整批原确认、库存及所属作品，再执行任何写入。共享作品或附件受到本批前项修改时，不重新用最新状态替代后一项原确认。
- 故障回滚整批文件事实与共用核心产生的资料变化，保留外层此前工作；同一冻结请求可重试。跨数据库、已处置资源、过期确认拒绝；自有事务实际非空成功只通知一次，失败/外层/空批次不提前通知。提交不读取物理文件或联网。
- 新增 Core 自有/外层两例，多分段共用歌曲的后项故障回滚前项、歌曲派生专辑标题与版本，并验证原冻结重试及外层最终回滚；准备/专辑相关专项 12/12（prepared-file-facts-core-focused.log，9 秒）通过。新增 Bus 三例覆盖后项过期必须在前项写入前拒绝、原请求重复拒绝、输入冻结、草稿/外层准备/跨库/处置保护；连同既有文件事实专项 7/7（prepared-file-facts-new-focused.log，12 秒）通过。原文件事实/版本/准备回归 16/16（prepared-file-facts-focused-fixed.log，23 秒）通过；初版旧测试在非 async 断言委托中使用 await 的编译失败已修复，日志保留。
- 本轮 Core 全量 874/874（prepared-file-facts-core-full.log，5 分 5 秒）、WinUI 确定性全量 468/468（prepared-file-facts-bus-full.log，2 分 40 秒）通过，无失败或跳过；使用本轮专项重新构建的当前程序集运行，构建证据见对应专项日志。Metadata 未修改，最近全量仍为 101/101。本轮全量通过不代表旧导入入口或整个架构已经完成。没有 schema、布局、用户数据库、资产或外部媒体变更。批量/单文件直接导入仍有三处调用旧 CompleteProbeAsync；需新增主路径尚未登记时的原确认及整批冻结提交，再删除旧入口，其他后台写入最终审计继续待完成。

### 探测新建专辑的正式收录库版本联动（2026-10-01）

- CompleteProbeCoreAsync 在为已有歌曲创建新专辑前，读取歌曲正式收录库的完整版本集合；专辑沿用同一明确收录集合，歌曲/专辑/包含/文件事实保存后，在同一探测事务内条件递增各受影响库 Revision 并记录 UTC 审计时间。更新不命中即拒绝并回滚全部本次探测，不产生部分专辑或收录。已登记文件的冻结提交已先验证原确认中的完整收录集合及库版本，因此这里的读取不是用最新版本替代用户原确认。
- 仅实际创建有正式收录的新专辑时递增库版本；未收录歌曲的新专辑保持未收录、不改库版本；重探已有专辑不重复增加收录或递增库版本。扫描来源仍不解释为正式收录。此共用核心同时供现有旧探测入口使用，但不因此豁免旧入口仍缺少原确认的问题。
- 新增四例 Core（自有/外层 × 已收录/未收录）：库最终 UPDATE 故障回滚此前歌曲归属、专辑、收录、探测及所有版本，保留外层此前工作，原准备请求重试成功；外层最终回滚恢复原库/歌曲/专辑状态；已有专辑重探不重复联动库版本，未收录新专辑亦不自动收录。确认/准备/专辑专项 21/21（probe-album-inclusion-focused.log，12 秒）通过。
- 新增两个真实 Bus 用例，库版本最终故障时没有通知或部分关系，原冻结请求重试，自有成功通知一次、外层不提前通知，外层回滚恢复版本和关系；连同既有准备 Bus 回归 5/5（probe-album-inclusion-bus-focused.log，9 秒）通过。完整 Core 全量 872/872（probe-album-inclusion-core-full.log，6 分 14 秒）、WinUI 构建及确定性全量 465/465（probe-album-inclusion-bus-full.log，2 分 58 秒）通过，无失败或跳过，既有警告保留；两套全量使用本轮专项已重新构建的当前程序集。Metadata 未修改，最近全量仍为 101/101。
- 本轮没有 schema、UI、实际用户数据库、资产或外部媒体修改。下一步仍为 RefreshFileFactsAsync 的原确认/整批冻结提交，以及批量/单文件直接导入契约，最终删除旧 CompleteProbeAsync 无确认入口。

### 已登记文件的确认探测与公开冻结提交（2026-10-01）

- Data 新增 PrepareConfirmedProbeAsync/CompletePreparedProbeAsync。准备先复制媒体、主文件事实、流、附件和图片数组，复核探测前原确认，并在一致读取事务内记录本次新增附件/派生图片路径的库存指纹；关闭读取事务后捕获派生事实。提交只使用冻结字段与活动图片租约，在同一写事务/外层保存点校验原文件/关联作品/祖先/正式库状态和准备时附件/缓存库存，再提交完整探测；失败回滚本次修改，保留原请求可重试，成功/失败均清理本次跟踪。
- PreparedProbeWrite 绑定原确认与资产根，持有资源直到取消、提交或外层回滚后处置；并发 Dispose 延迟到活动提交结束再释放。正式图片必须持有活动读租约，并核对绝对位置、租约文件名和当前资产根，不能将其他数据库的相对资产位置当作当前图片。事务内不联网、不读取图片/主文件物理事实。
- IMediaFileBus 新增 ReadProbeConfirmationAsync、PrepareConfirmedProbeAsync、CompletePreparedProbeAsync；公开 DTO 只显示文件/所选作品 ID，不暴露 Data 类型。CompleteDiscoveredFileAsync 现强制接收原确认，不再接受仅文件 ID 的调用；准备先复核原确认，再处理可选图片，不用保存时补取最新状态。自有事务成功由 Bus 通知一次，外层/失败不提前通知。
- 媒体库文件导入、播放列表文件导入和待处理重试三个调用点改为实际探测前读取确认，保留到提交；只调整数据契约传递，不改布局或交互。移除对应媒体库导入两处与待处理重试页面的重复通知，通知由 Bus 发出。
- 新增六例 Core：输入集合变动仍提交原流/附件/图片，缓存准备后消失仍应用冻结事实，最终图片 SQL 故障整笔回滚、自有/外层同准备重试、外层此前工作与最终回滚、源库存过期和新增附件占用、跨数据库/处置/草稿/外层准备拒绝、正式资产跨根及关闭租约拒绝。确认/派生/准备基础专项 21/21（confirmed-probe-focused.log，12 秒）通过，追加资源用例后准备类 6/6（confirmed-probe-resource-focused-fixed.log，10 秒）通过。
- 新增三例真实 Bus 专项：原确认必需、准备后改动输入/删除原图片，正式图片租约持续保护文件，最终引用 SQL 失败/同请求重试及通知归属、外层回滚/处置解锁、原确认过期在读取可选图片前拒绝。专项 3/3（confirmed-probe-bus-focused-final.log，6 秒）通过；首次测试误用 Bus 流/容器字段名、未创建可生成临时作品的扫描库，以及资源测试误用 Data 的 Poster 枚举名，均已修正，原失败日志保留。完整 Core 全量 868/868（confirmed-probe-core-full.log，6 分 19 秒）、WinUI 构建及确定性全量 463/463（confirmed-probe-bus-full.log，2 分 58 秒）通过，无失败或跳过，既有警告保留。Metadata 未修改，最近全量仍为 101/101。
- 尚未收尾：批量文件导入、单文件直接导入和 RefreshFileFactsAsync 仍走旧 CompleteProbeAsync，必须继续接通探测前原始确认与整批冻结提交，再删除旧无确认方法。上述入口不能因已有保存点/图片准备或本阶段测试通过而视为已满足并发契约。另核对到 MusicAlbumRules 在探测中为已有正式收录歌曲新建专辑时会增加专辑收录，而该路径尚未显式联动库 Revision，需继续补齐及验证。UI 整理/直接确认导入的其他原预览版本传递亦继续属于后续业务接入。此阶段没有 schema、实际用户库、媒体原文件或归档变更。

### 主文件探测的原始数据库确认基础（2026-10-01）

- 新增 ProbeConfirmationService：探测开始前在一致读取事务中记录数据库来源标识、文件 GUID/原路径和共享库存指纹、全部直接文件所属作品、明确选择的作品/已有专辑/新专辑草稿、这些端点的祖先及 Revision/类型/父级/关系顺序，以及正式收录库完整集合和库版本。只读取数据库，不探测物理文件；不存在的显式草稿 ID 也保留在确认集合中。
- 校验必须在提交事务内进行，确认绑定数据库与身份选择，禁止用其他目标或其他数据库的确认。文件事实、文件删除、文件占用、作品/祖先版本、包含关系、库版本/收录、原先缺失草稿出现均使原确认失效；读取与校验拒绝并保留已有业务草稿，不提交/处置调用方外层事务，不产生写入或通知。
- 新增十一例确认基础专项，初版测试误用 MovieCollection 类型名，已改为现有 MovieSeries；原编译错误日志保留。专项 11/11（probe-confirmation-focused-final.log，8 秒）通过；随后加入关系顺序与校验草稿保护，完整 Core 回归 862/862（probe-confirmation-core-full.log，4 分 58 秒）通过，无失败或跳过，既有警告保留。本轮未运行 WinUI/Metadata 回归，最近结果分别仍为 460/460、101/101。
- 此阶段是完整探测提交所需的确认组件，尚未接入 CompleteProbeAsync 或公开 Bus，现有探测入口仍有原始确认缺口；不把基础测试当作业务探测并发已完成。下一阶段将强制原始确认、冻结探测请求，并接通 Data/Bus 与原请求重试。没有 schema/UI 或实际用户库变更。

### 探测与导入派生图片的事务外事实准备（2026-10-01）

- MediaArtworkFileProbeResult 增加内部冻结派生观察值，ProbeDerivedArtworkPreparation 在无业务草稿且无已有写事务时捕获路径/可用状态/大小/UTC 时间；Data CompleteProbe、整理导入提交及 Bus 整批图片准备均接通。已有外层事务需携带已准备的观察值，缺失时在文件读取前拒绝；Bus 准备亦先拒绝业务草稿，正式图片租约流程不变。
- MediaItemFactory 保存构造使用冻结观察，不调用文件系统。整理导入预览允许无事实的路径占位，不捕获缓存事实、不写库存，派生变化仍不影响原整理预览 token；提交前再准备。移除 ArtworkMediaFileInventory.ResolveAsync 原路径读取入口，解析及重用只调用 ResolvePreparedAsync；唯一文件事实捕获保留在观察准备入口。新作品与整理导入的派生图片按物理路径复用库存，共享缓存不合并作品。
- 修正 CopyProbedArtworkAsync 对已有手选 LinkedImage 的覆盖：在解析候选图片库存前保留 IsUserSelected 或受提供方保护的选择；缺少手选文件亦保留，不用生成图修复或清除选择。复制候选只应用观察值，不再次 File.Exists/FileInfo。
- 新增五例 Core：自有/外层探测的引用最终 SQL 故障、文件事实/图片/作品整批回滚、原准备请求重试、外层此前工作/最终回滚；缓存在准备后消失仍使用冻结大小；手选缩略图及手选缺图不替换且不登记无用候选；整理预览不观察缓存，两作品提交共享冻结缓存库存。新增真实生命周期批量 Bus 用例验证第二项失败整批回滚且无通知、同请求重试后两个作品共享一个缓存文件、无正式资产登记、源缓存不变。
- 初始 Core 基础 70/70（probe-derived-prepared-baseline.log，27 秒）、新增及相关回归 74/74（probe-derived-prepared-focused.log，28 秒）、追加整理用例后新类 5/5（probe-derived-prepared-organized-focused.log，8 秒）通过。Bus 首次新增测试使用了 Data 的 Thumb 拼写而 Bus 枚举为 Thumbnail，编译错误已修正，原日志保留；完整 Core 全量 851/851（probe-derived-prepared-core-full.log，4 分 55 秒）、WinUI 构建及确定性全量 460/460（probe-derived-prepared-bus-full.log，2 分 31 秒）通过，无失败或跳过，既有警告保留；Metadata 未修改，最近全量仍为 101/101。
- 本轮不新增 schema/UI，不操作实际用户数据库/归档或原始媒体。派生观察只包含可重建缓存事实，没有本地业务身份/资产字节租约，不等同于完整探测确认：主文件原始 ContentRevision、目标/关联作品 Revision、公开探测冻结提交契约及其他后台入口最终审计继续未完成。

### 缩略图 Data/Bus 的冻结准备与提交（2026-10-01）

- MediaLibraryService 新增 PrepareThumbnailAsync/SavePreparedThumbnailAsync；RegisterThumbnailAsync 复用同一两阶段流程。准备前拒绝业务草稿和已有写事务，在一致读取事务中取得作品原始 Revision、原缩略图 ID/文件 ID/手选状态/修改时间、数据库绑定及候选图片库存指纹，关闭读取事务后读取物理事实。已有手选缩略图忽略候选路径，不准备或登记候选文件。
- 保存使用自有事务或外层保存点，先复核数据库路径/来源标识、原作品版本及缩略图选择；随后复核原库存，调用 ResolvePreparedAsync 应用冻结事实，不读取 File.Exists/FileInfo。作品已删除/修改、手选变化、另一生成器更新引用或候选库存出现均拒绝旧请求。派生引用写入不递增作品资料 Revision，不发布媒体资料通知；最终引用 SQL 失败同时回滚图片文件登记，原准备请求可重试。
- IMediaFileBus 新增 PrepareThumbnailAsync/SavePreparedThumbnailAsync，公共 ThumbnailPreparedWrite 只公开 ItemId/ExpectedRevision，内部保存不透明 Data 请求，无文件资源无需 Dispose；SetThumbnailFileAsync 继续使用相同实现。外层事务调用需先准备再保存，不保留事务内读取图片事实的绕过路径。未修改 UI 布局/交互。
- 原创建/替换/清除故障回归改为准备后保存，覆盖自有/外层及原请求重试。新增五类过期请求验证作品变化/删除、手选、生成引用与库存变化；新增两例真实 Bus 自有/外层，证明候选派生文件清理后仍应用冻结大小、引用最终故障整批回滚/原请求重试、外层此前工作/最终回滚、无资料版本及通知变化，并检查公开 DTO 不泄漏 Data。首轮编译遗漏可空 DateModified 已修正，原日志保留。基础回归 47/47（thumbnail-prepared-baseline-fixed.log，22 秒）、新增 Core 专项 51/51（thumbnail-prepared-core-focused.log，23 秒，追加库存变化用例进入全量）、Bus 专项 7/7（thumbnail-prepared-bus-focused.log，7 秒）通过；完整 Core 全量 846/846（thumbnail-prepared-core-full.log）、WinUI 构建及确定性全量 459/459（thumbnail-prepared-bus-full.log，2 分 30 秒）通过，无失败或跳过，既有警告保留；Metadata 未修改，最近全量仍为 101/101。
- 本轮不新增 schema、不操作实际用户数据库/归档/原始媒体。缩略图与独立图片库存均具备事务外准备；探测/导入派生图片仍使用原路径事实读取，探测原始文件修订/目标版本确认及其余后台入口审计继续未完成。正式 ArtworkAsset 的内容字节租约与持久图片流程未修改。

### 独立图片库存的冻结准备与提交（2026-10-01）

- 新增 ArtworkInventoryPreparation 与 PreparedArtworkInventory：在无业务草稿/无已有写事务时，通过一致读取事务取得数据库来源标识和共用物理库存指纹，关闭读取事务后冻结图片路径、可用状态、大小与 UTC 文件时间。准备绑定数据库绝对路径及来源标识；提交在写事务内复核同一路径的库存、内容修订、位置/根、扫描来源、版本占用、双向附件与图片引用，不自动补取新确认值。
- MediaFileService.UpsertArtworkAsync 使用 PrepareArtworkAsync/SavePreparedArtworkAsync 同一流程；调用方已有事务时需先在事务外准备，再参与外层保存点。保存使用 ResolvePreparedAsync，只应用冻结物理事实，不重新 File.Exists/FileInfo，不读图片字节。ArtworkMediaFileInventory 原路径入口共用冻结事实应用方法，避免更新已有库存时再读取第二次文件事实；缩略图/探测的原路径调用仍需接通完整准备契约。
- 新增六例覆盖自有/外层最终库存 SQL 故障、原准备请求重试、外层此前工作/最终回滚；准备后的派生文件消失仍提交原观察并保留库存引用供占位/重建处理，证明保存不重新读取文件时间/大小（这不是正式图片字节租约，正式 ArtworkAsset 准备/租约未修改）。新增/删除/修订变化拒绝原确认，跨库拒绝，业务草稿不保存/丢弃，已有事务直接准备拒绝。
- 原库存故障用例的外层图片登记改为先准备再保存。准备基础回归 38/38（artwork-inventory-prepared-baseline.log，17 秒）通过；首轮新增专项 41 通过、3 失败，两个用例随机文件时间超出数据库既有时间编码精度，另一个用例比较已解绑对象的旧 ContentRevision；改用固定文件时间及更新返回值后专项 44/44（artwork-inventory-prepared-focused-fixed.log，18 秒）通过，原失败日志保留。完整 Core 全量 841/841（artwork-inventory-prepared-core-full.log）、WinUI 构建及确定性全量 457/457（artwork-inventory-prepared-bus-full.log，2 分 28 秒）通过，无失败或跳过，既有警告保留；Metadata 未修改，最近全量仍为 101/101。
- 不新增 schema 或 UI，不操作实际用户数据库、归档或原始媒体。仅独立图片库存入口现完成准备/提交；缩略图、探测图片和导入整批的派生图片事实仍需复用，文件探测原始修订/目标版本确认及其他后台入口最终审计继续未完成。

### 扫描发现与正式库收录分离（2026-10-01）

- MediaFileService.EnsureProvisionalMediaAsync 不再从 FileDiscoveryState.LibraryId 添加 LibraryMembership；发现库类型仅作为创建临时媒体的既有类型提示，不代表正式收录。CompleteProbeAsync 新建作品亦不再从发现来源添加收录，删除新作品必须匹配发现库类型的限制；已有作品身份/类型及共享文件明确目标校验保持不变。文件扫描来源、根和探测事实仍保留，正式收录必须通过明确的收录或导入契约。
- 新增四例直接探测/先创建临时媒体 × 自有/外层事务，设置拒绝任何 LibraryMembership INSERT 的 SQL 触发器后两条路径仍成功：库版本不变、无正式收录，库筛选不显示而未收录查询可读；文件来源与 ID 保留，临时媒体探测复用同一作品 ID。随后显式读取收录确认及保存，库/作品 Revision 各递增一次；外层最终回滚作品/收录/此前工作及版本，保留此前已登记文件。
- 调整旧回归中的自动收录预期为未收录，保留技术事实、分段、图片和临时身份断言。扫描根删除用例先明确收录，再验证根删除不影响该收录。来源库类型不同的新作品探测现验证成功且不增加收录；已有明确收录作品和共享文件其他作品不变。真实 Bus 故障/重试组合测试补充无隐式收录、库 Revision 不变及发现来源保留断言。
- 文件发现/探测/库存相关专项 57/57（discovery-inclusion-focused.log，24 秒）通过；完整 Core 全量 835/835（discovery-inclusion-core-full.log）、WinUI 构建及确定性全量 457/457（discovery-inclusion-bus-full.log，2 分 27 秒）通过，无失败或跳过，既有警告保留；Metadata 未修改，最近全量仍为 101/101。本轮不添加 schema、不批量修改既有收录，不猜测历史收录是扫描还是用户创建；不操作实际用户库或原始媒体，不新增 UI。原始文件/作品修订的探测确认契约及图片事务外事实准备继续未完成。

### 缩略图关联的单一写入边界（2026-10-01）

- MediaLibraryService 的独立 SetThumbnailFileAsync 改为私有 SetThumbnailFileCoreAsync，仅 RegisterThumbnailAsync 可调用。生产 Bus 原本即走 RegisterThumbnailAsync，保持公共 Bus 路由；整理撤销测试的缓存封面初始化改走同一登记流程，不再使用内部便捷写入绕过草稿保护/事务。登记成功和失败均清理本次跟踪；已有业务草稿在清理前拒绝并保留。
- 新增六例创建/替换/清除 LinkedImages × 自有/外层事务故障测试：引用最终 SQL 失败时，新文件登记亦回滚，原引用 ID/文件 ID/库存集合/作品 Revision 保持不变；保留外层此前工作，不提交或处置外层；同请求重试成功，替换保持引用 ID，清除不删除物理库存；外层最终回滚恢复原引用/库存并撤销此前工作。另新增未保存作品草稿保护用例，不提交、不清除草稿，不登记图片库存。
- 缩略图/整理/物理文件角色专项 41/41（thumbnail-boundary-focused.log，20 秒）通过，既有手选缩略图/缺图保护、派生变化不失效整理预览及有界媒体读取回归保留。完整 Core 全量 831/831（thumbnail-boundary-core-full.log，4 分 51 秒）、WinUI 构建及确定性全量 457/457（thumbnail-boundary-bus-full.log，2 分 29 秒）通过，无失败或跳过，既有警告保留；Metadata 未修改，最近全量仍为 101/101。没有新增媒体通知、schema 或 UI 行为。
- 本轮收拢的是缩略图数据库提交入口，未完成所有资产/图片入口的事务外物理事实准备；ArtworkMediaFileInventory.ResolveAsync 仍读取文件事实，包含缩略图在内的独立准备契约需继续审计。探测原始修订/库存确认和扫描归属与正式收录规则亦仍未完成。实际用户数据库、归档和原始媒体未操作。

### 显式文件更新身份与重新发现隔离（2026-10-01）

- UpsertMediaFileRequest.Id 明确表示更新已存在的库存记录；MediaFileService 在当前写事务中读取显式 ID，记录缺失即抛出 DbUpdateConcurrencyException，不按该 ID 创建新文件，也不按相同路径退回另一身份。新登记不传 ID，由 MediaFile 自身分配独立 GUID。生产文件登记调用已核对：显式 ID 来自已存在的文件，创建路径不依赖调用方指定 ID。
- 新增四例覆盖从未存在/已删除 ID × 自有/外层事务：失败不创建文件，保留外层此前工作和草稿边界；重新发现同路径产生新 ID，旧请求不能接管新记录，文件大小及内容修订不变；外层最终回滚重新登记及此前工作，源文件字节不变。此修改只解决缺失身份，未完成文件探测的原始 ContentRevision/库存确认契约。
- 首轮专项 50 通过、2 失败，新增测试删除场景的 EF ExecuteDelete 查询翻译出现 ArgumentOutOfRangeException；改用参数化 DELETE 构造已删除状态后，文件库存/探测/发现/位置相关专项 52/52（file-update-identity-focused-fixed.log，22 秒）通过，原失败日志保留。最终 Core 全量 824/824（file-update-identity-core-full.log，4 分 47 秒）、WinUI 构建及确定性全量 457/457（file-update-identity-bus-full.log，2 分 28 秒）通过，无失败或跳过，既有警告保留；Metadata 未修改，最近全量仍为 101/101。
- 未新增 schema 或 UI，不操作用户数据库、归档或原始媒体。另核对到 MediaLibraryService.SetThumbnailFileAsync 独立底层入口仍可直接 SaveChanges，生产 Bus 使用已有受保护的 RegisterThumbnailAsync，但底层独立入口仍需收拢；文件探测版本、扫描归属与正式收录、其他后台/资产最终审计继续未完成。

### 批量生命周期导入的图片准备与整批提交（2026-10-01）

- MediaFileBus.ImportFilesAsync 在异步操作前复制整批输入，先排除已有作品路径及批内重复路径，再在事务外准备候选图片并持有租约；进入组合写事务后重新检查已有路径，逐项登记文件及完成探测。所有项在同一自有事务或外层保存点中提交，后续项失败回滚此前项。未使用的重复项图片不读取，避免无效图片阻止重复路径跳过。
- MediaLifecycleBus 不再提前打开包围图片准备的事务，直接调用共用批量管线；仅自有事务成功且实际新增作品时发布一次通知。ProbeArtworkPreparation 在调用图片存储前拒绝已有事务中的正式图片准备；无正式图片仍可使用既有外层保存点。这不是公开的两阶段探测契约，外层事务正式图片导入仍待独立准备请求接通。
- 新增真实生命周期批量图片测试：第二项 MediaItems INSERT 故障整批回滚作品、文件、版本分段、图片资产和引用，无通知；同一原请求重试成功，共享字节只保存一个资产而作品独立，发布一次通知。补充已有路径及批内重复路径带缺失图片仍跳过、后续项无效图片不写入任何本批文件或作品且释放租约、已有外层事务正式图片准备拒绝并保留外层，无提前通知。原始图片保持不变。
- 初版专项及既有单文件/生命周期回归 9/9（batch-probe-focused.log，13 秒）通过；追加准备失败及外层断言后，Core 全量 820/820（batch-probe-core-full.log）、WinUI 构建及确定性全量 457/457（batch-probe-bus-full.log，2 分 28 秒）通过，无失败或跳过，既有警告保留。Metadata 未修改，最近全量仍为 101/101。本次不改变 schema 或 UI，不操作实际用户库、原始媒体或归档。探测原始文件修订/库存确认、公开冻结探测请求、临时媒体正式收录规则及其余后台/资产入口审计仍未完成。

### 文件库存直接写入与单文件组合提交（2026-10-01）

- MediaFileService 的文件 Upsert、图片物理登记、临时媒体创建、单文件可用状态和探测状态五个直接入口共用库存写入边界：先拒绝未保存草稿，读取/校验/写入在同一事务，自有提交或外层保存点；成功/失败清理本次跟踪，故障后原请求可重试，外层此前工作不被提交/回滚。
- MediaFileBus.RegisterDiscoveredFileAsync 的文件登记＋临时媒体创建，以及 ImportFileFirstAsync 的文件登记＋完成探测放入组合事务/保存点。新图片仍先由既有准备服务持有租约，然后才打开单文件组合事务；第二步失败不再留下第一步新登记的文件。调用方已有事务时组合操作亦不提交/处置外层。没有新增媒体通知或 UI 行为。
- FileInventoryWriteBoundaryTests 十五例：五种操作×自有/外层 SQL 故障、库存/媒体状态/文件修订恢复、原请求重试、外层此前工作和最终回滚、原始文件保留；另五种入口拒绝并保留业务草稿。相关 Core 专项 54/54（file-inventory-boundary-focused.log，23 秒）通过。
- 新增四例真实 Bus 调用覆盖登记临时媒体/单文件导入×自有/外层：最终媒体 INSERT 失败不留文件、版本/分段或媒体，移除故障后原输入成功，外层最终回滚全部组合结果且原始物理文件仍在。Bus 专项连同探测图片回归 5/5（file-inventory-pipeline-bus-focused.log，8 秒）通过。
- 初次 Core 相关回归 38 通过、1 失败，旧测试依赖保存前媒体实体继续被跟踪并自动填充新版本。已在附加文件保存后读取实际版本及 Revision，再调用默认版本操作；保留默认文件与分段断言，原日志保留。
- 最终 Core 全量 820/820（file-inventory-boundary-core-full.log，4 分 44 秒），WinUI 构建及确定性全量 456/456（file-inventory-boundary-bus-full.log，2 分 27 秒）通过，无失败或跳过，既有警告保留；Metadata 源码未修改，最近全量仍为 101/101。未新增 schema、UI 布局或实际用户库操作。尚需批量/生命周期导入的图片准备归属：MediaLifecycleBus.ImportFilesAsync 先开事务，再由 MediaFileBus 准备图片，正式图片会遇到既有事务外准备守卫；应统一批量准备后再提交，而不是移除守卫。文件探测原请求版本/库存确认和其他资产/后台写入最终审计继续未完成，整体计划未完成。


### 元数据刷新任务的写入与一致读取边界（2026-10-01）

- Create/Start/UpdateItem/Review/Complete/Cancel/Interrupt 七类任务写入共用 WriteRefreshJobAsync：先拒绝未保存草稿，自有事务正常提交/回滚，外层事务使用独立保存点；任务、条目、计数与媒体刷新状态一起提交。失败或成功只清理任务/条目跟踪，保留外层此前工作及无关干净实体。确认任务条目的旧自建事务改为同一外层借用流程。
- 媒体 MetadataStatus 通过事务内专用数据库更新，不触发媒体资料 Revision 和 DateLastSaved 的 EF 编辑递增；状态涉及的干净媒体跟踪解绑，避免下次资料查询读到旧状态。不更新人物关系、文件、播放状态或正式资料字段。任务失败回滚时亦恢复媒体状态。
- GetRefreshJobAsync 的任务与条目分段 SQL、GetRefreshJobsAsync 的本批计数和卡片查询使用同一读取事务；已有外层时直接参与，不提交/处置调用方事务，不保存或清除草稿。游标携带的前批总数仍沿用既有契约，不在加载更多时重计数。
- RefreshJobWriteBoundaryTests 二十一例：七类操作×自有/外层故障、原操作重试、任务/计数/条目/媒体状态共同恢复、外层此前工作及最终回滚、资料 Revision 不改变；另七例所有入口拒绝并保留业务草稿。RefreshJobReadBoundaryTests 八例：详情/列表×自有/外层×成功/第二条 SQL 故障，检查实际 SQL 使用同一非空 DbTransaction，故障后可继续读取，草稿与外层工作仍保留，缺失任务不泄漏事务。专项及生命周期回归 34/34（refresh-job-boundary-verified.log，14 秒）通过。
- 新增两个 Bus 确认入口用例，自有/外层覆盖 SQL 故障、原结果重试、重复确认无变化、任务计数回读、媒体版本不变和无资料通知、外层最终回滚。测试初版存在 Data/Bus 枚举歧义以及计数字段误用，已按公开 Bus Summary DTO 修正；首轮 WinUI 全量 450 通过、2 失败，新增两例测试容器缺少 MetadataProviderRegistry 等元数据服务注册，已补齐并重新验证；失败日志保留。
- 最终 Core 全量 805/805（refresh-job-boundary-core-full.log，4 分 39 秒），WinUI 构建及确定性全量 452/452（refresh-job-boundary-bus-final-full.log，2 分 22 秒），新增 Bus 专项 2/2（refresh-job-boundary-bus-focused-fixed.log，4 秒）通过，无失败或跳过，既有警告保留。Metadata 源码未修改，最近全量仍为 101/101。未新增 schema、UI 布局或实际用户库操作。文件探测、其他后台写入及资产最终审计继续未完成；整体计划未完成。


### 提供方缓存写入的事务与草稿边界（2026-10-01）

- MetadataStore.PutProviderCacheAsync/RemoveProviderCacheAsync 共用独立写入边界：进入前拒绝未保存草稿，不保存或清除无关编辑；自有事务正常提交/回滚，借用调用方事务则创建/释放保存点，失败只回滚本次缓存操作。插入、更新、删除及原请求重试都沿用同一流程，不产生资料 Revision 或媒体变更通知。
- 只在确认上下文无草稿后清除 MetadataProviderCache 跟踪，成功和失败后亦只清除此类型，不清空其他业务实体；保留此前外层已保存工作和无关干净跟踪，避免失败缓存条目残留为下一次 SaveChanges 草稿。缓存身份、过期与负缓存字段沿用既有模型，无新增 schema。
- ProviderCacheWriteBoundaryTests 八例：插入/更新/删除×自有/外层，最终 SQL 故障验证数据库记录/稳定 ID 恢复、无缓存跟踪遗留、同操作重试成功、外层此前工作保留与最终回滚；另两例验证 Put/Remove 拒绝业务草稿且不提交/丢弃。专项连同缓存基础及生命周期回归 13/13（provider-cache-boundary-focused.log，8 秒）通过。
- 新增生产 IMetadataHttpCache 适配器测试：有未保存业务草稿时，缓存独立 scope 仍可读写，原草稿/库 Revision/正式库名不变且不通知。生产适配器原有每次独立上下文保持不变；增强的是直接 Data 调用的约束。
- 最终 Core 全量 776/776（provider-cache-boundary-core-full.log，4 分 30 秒），WinUI 构建及确定性全量 450/450（provider-cache-boundary-bus-full.log，2 分 22 秒）通过，无失败或跳过，既有警告保留；Metadata 源码未修改，最近全量仍为 101/101。实际用户数据库/图片和 UI 布局未修改。下一处明确审计点为元数据刷新任务写入：刷新任务与媒体状态已同次 SaveChanges，但入口仍未统一未保存草稿保护、失败跟踪清理和外层事务归属；任务确认方法仍直接创建事务，GetRefreshJobAsync 的两段读取亦尚未放入一致事务。文件探测和其余写入最终审计继续未完成，整体计划未完成。


### 媒体提供方 Bus 的冻结提交接口（2026-10-01）

- IMetadataScraperBus 新增 PrepareApplyAsync 与 ApplyPreparedAsync，原 ApplyAsync 直接调用相同两阶段流程。准备在任何提供方或缓存图片操作前拒绝已有写事务，复制所选字段/图片，继续校验原预览文档指纹、原作品版本、锁定保护和人员歧义；下载/缓存和图片读取散列均在事务外完成。
- MetadataPreparedApply 仅公开作品 ID 与原始 Revision，内部持有 Data 准备请求、冻结的变化数量/警告及 NFO 导出配置；公共契约不泄漏 Data 类型。准备完成后改变提供方结果不改变将提交的资料，提交不重新联网、不更新原版本；取消/提交/外层回滚完成后处置请求释放图片租约。
- 实际变化通过既有 Data 自有事务/外层保存点一起提交；自有成功才发布通知，并在提交后处理持久 NFO 请求。借用外层不通知、不导出文件。无变化的冻结请求复核数据库绑定、草稿、原版本和资源有效性，不递增版本、不产生 NFO 请求、不通知。
- 新增两个真实图片应用用例（自有/外层）及无变化用例：准备后修改提供方年份与清空所选集合、提交不调用提供方、事务内准备/应用拒绝且提供方计数不变、最终 MediaArtwork INSERT 故障回滚全部资产/资料、原准备重试、旧版本拒绝、外层回滚与处置拒绝。现有刷新协调器测试替身实现新增接口（不在生产接口添加默认兼容实现）。专项与既有资料/刷新/NFO 回归 39/39（media-provider-prepared-focused.log，25 秒）通过。
- 最终 Core 全量 768/768（media-provider-prepared-core-full.log，4 分 24 秒），WinUI 构建及确定性全量 449/449（media-provider-prepared-bus-full.log，2 分 21 秒）通过，无失败或跳过，既有警告保留；Metadata 源码未修改，最近全量仍为 101/101。未新增 schema 或 UI 布局，未修改实际用户库/图片。文件探测及其他写入最终审计继续未完成；另核对到生产 DataMetadataHttpCache 每次操作创建独立 scope，不共享业务草稿；MetadataStore.PutProviderCacheAsync/RemoveProviderCacheAsync 直接入口仍使用 SaveChanges，尚需补强或验证直接调用时的无关草稿与失败边界。整体计划未完成。


### 媒体资料的独立准备请求（2026-10-01）

- MetadataStore 拆出 PrepareItemMetadataAsync 与 ApplyPreparedItemMetadataAsync，原 ApplyItemMetadataAsync 使用同一准备/保存流程。准备前拒绝无关未保存草稿，验证原始作品 Revision；冻结全部字段集合、图片槽、关联/库预期版本字典及人员 ProviderIds 字典。MetadataItemUpdate 改为 init-only record 以复制原请求，不新增旧字段或双写路径。
- 准备请求绑定原始作品 ID/版本、数据库来源标识、数据库路径和资产根，事务外读取/散列图片并持有租约；提交复核绑定和原始版本，在既有自有事务/外层保存点内只登记资产和引用、字段保护、资料、关联及提交后 NFO 请求。失败可保留原准备请求重试，不刷新 ExpectedRevision。处置释放图片租约，活跃使用期间延后释放，处置后禁止再保存。
- MediaPreparedMetadataTests 三例覆盖自有/外层、准备后原集合修改、最终 MediaNfoExports INSERT 故障全部回滚、同请求重试、图片/标签/锁定/NFO 队列共同提交、过期/处置请求、外层此前工作及最终回滚；两个数据库具有相同作品 GUID 和共享资产根仍拒绝跨库请求，无关未保存草稿保持原样。专项连同资料写入/NFO 队列回归 11/11（media-prepared-focused.log，7 秒）通过。首次复制使用租约类时遗漏私有字段类型替换导致编译失败，已修正并保留原日志。
- 最终 Core 全量 768/768（media-prepared-core-full.log，4 分 27 秒），WinUI 构建及确定性全量 446/446（media-prepared-bus-full.log，2 分 20 秒）通过，无失败或跳过，既有警告保留。Metadata 源码未修改，最近全量仍为 101/101。没有 schema、UI 布局或实际用户库/图片修改。Data 独立准备契约已具备；元数据提供方应用的公开 Bus 两阶段请求尚未接通，调用方事务内联网/缓存边界仍需收拢。文件探测已有 ProbeArtworkPreparation 持有图片租约，其事务边界和请求完整性继续审计；其他写入最终审计及业务客户端接入仍未完成，整体计划未完成。


### 人物／公司资料与图片的两阶段请求（2026-10-01）

- CreditMetadataStore 新增冻结准备请求，保存原始 ExpectedRevision、人物／公司类型、实体 GUID、数据库来源标识、数据库位置与资产根。字段集合、链接和锁定状态复制为不可变数据；图片在事务外完成缓存、读取和散列，并持有读租约。SavePreparedAsync 在事务内只登记资产与图片引用，仍复核原始版本和实体，不自动更新请求版本。
- ICreditMetadataBus 提供 PrepareEditorAsync、PrepareApplyAsync 与共用 SavePreparedAsync；现有手动保存及联网应用沿用同一准备/保存流程。联网准备先校验预览指纹、身份和保护字段，再冻结实际资料；已打开写事务时拒绝联网准备，在任何提供方调用或图片缓存前返回。准备完毕后可参与调用方事务，保存不重新联网、不读取原始选择文件。
- 准备资源 Dispose 支持取消并释放图片租约；活跃保存持有使用租约，避免并发 Dispose 提前关闭图片句柄。请求失败可重试；错库、过期版本、已处置资源和未保存草稿不提交。保存失败使用原有保存点回滚，外层工作仍归调用方；只有自有成功提交发布通知。
- Core 新增五例，覆盖人物／公司×自有／外层、新建资产及最终字段状态 INSERT 故障、同准备请求重试、原请求集合修改不影响结果、同字节两用途复用、外层最终回滚、图片租约释放、错库（共享资产根但不同数据库来源）与过期版本拒绝。专项 34/34（credit-prepared-image-core-focused.log）通过。
- Bus 新增四例覆盖公开准备接口的字段冻结、准备后原始文件删除、取消保存、故障重试、处置、旧版本与通知/外层回滚；另新增联网准备后提供方变化不改冻结内容、事务内准备不调用提供方、外层回滚后原请求重试。首次新增测试类型 CreditExternalLink 名称歧义导致编译失败，已明确使用 Bus DTO，原日志保留。
- 最终 Bus 专项 14/14（credit-prepared-write-bus-final-focused.log，16 秒），WinUI 构建及确定性全量 446/446（credit-prepared-write-bus-final-full.log，2 分 16 秒）；Core 全量 765/765（credit-prepared-write-core-full.log，4 分 24 秒）。无失败或跳过，既有警告保留。Metadata 代码未修改，最近全量仍为 101/101。没有 schema、UI 布局或实际用户数据库/资料图片操作。媒体资料图片与文件探测图片尚未统一为两阶段请求；其他写入入口最终审计及后续业务客户端接入仍未完成，整体计划未完成。


### 人物资料、参与编辑器与候选的一致读取（2026-10-01）

- CreditMetadataStore.ReadAsync 的身份名称、资料 Revision/简介、链接、来源身份、字段保护和图片分段查询放入同一读取事务。MediaCreditAssociationStore.ReadAsync 的作品版本、参与记录、人物及图片分段查询亦使用同一事务；SearchAsync 的本批数据库计数、人物/图片/作品数、代表作品及来源身份查询一起读取。游标携带的先前总数仍沿用原契约，不在每次加载更多时重新计数。
- 没有外层事务时创建并释放自有读取事务；有外层时直接参与，不提交/回滚/处置调用方事务。所有读取不 SaveChanges、不清除跟踪、不处理调用方草稿；缺失实体、空候选和读取故障均释放自有事务，外层故障后仍可继续读取。
- 新增 CreditReadTransactionTests 十六例：人物/公司/参与编辑器/候选×自有/外层×成功/第二条 SQL 故障。记录每条实际 SQL 的 DbTransaction，断言整批使用同一非空实例，并核对简介/版本/锁定/链接/身份、作品署名、零作品候选及代表作品；成功/失败均保留无关未保存草稿和外层此前已保存工作，最终调用方回滚仍撤销此前工作；缺失人物/作品及空搜索不泄漏事务。首次测试缺 DTO using 已修正，编译日志保留。
- Core 相关专项 36/36（credit-read-core-verified.log，14 秒）通过，WinUI 构建及确定性全量 441/441（credit-read-bus-full.log，2 分 13 秒）通过；Core 全量 760/760（credit-read-core-full.log，4 分 29 秒）通过，无失败或跳过，既有警告保留。无 schema/UI 交互改动，实际用户库及文件未操作。
- 尚待图片准备契约：当前人物/公司 SaveEditorAsync 会先缓存图片再交给 Data；如果调用方已经打开外层事务，ArtworkAssetStore.PrepareAsync 拒绝在事务内读取/散列新图片。需要可独立准备且持有图片读租约的请求，再在保存事务内只登记资产引用，不能简单移除已有守卫或在保存时更新原 ExpectedRevision。图片与其他写入最终审计、后续业务客户端接入继续未完成，整体计划未完成。

### 人物关联与人物/公司资料的保存归属（2026-10-01）

- MediaCreditAssociationStore 与 CreditMetadataStore 保存前拒绝上下文未保存草稿，不保存或清除无关编辑；仅在确认上下文干净后清理旧跟踪。两者借用调用方事务时创建独立保存点，成功只释放、失败只回滚本次操作，不提交/处置外层事务；自有事务仍正常提交/回滚。成功和失败后清除本次跟踪，原请求可重试。
- 保留原始聚合 Revision 校验、稳定 CreditId、参与顺序/署名/字段保护，以及身份唯一绑定。新人物、参与记录、保护状态、作品版本或人物/公司资料、外部身份/链接/字段状态在同一事务提交。资料图片继续要求事务外准备，当前借用外层事务支持文本、链接、身份/锁定和明确清空图片；携带新图片仍会被既有 ArtworkAssetStore 的事务外准备约束拒绝，不据本阶段宣称外层新图片已接通。
- MediaCreditAssociationBus 成功自有提交后发布通知，UI 对话框移除重复发布；CreditMetadataBus 手动/提供方保存也仅在自有提交后发布，借用外层事务、失败或冲突不提前通知。未新增 UI 控件或交互，已有主题与导航不变。
- Core 专项 20/20（credit-transaction-core-verified.log，10 秒），新增九例覆盖人物/公司/参与关联×自有/外层、最终字段状态/锁定 INSERT 故障、身份和新人物无遗留、原请求重试、此前外层工作保留、最终外层回滚、稳定旧参与 ID/角色恢复，以及无关草稿不提交/不丢弃。首次测试身份 CanonicalUrl 错设 NULL，已改为合法 URL，并断言实际故障触发器信息防止提前失败掩盖回滚测试。
- Bus 新增三例实际调用覆盖三种保存的成功一次、旧版本/最终 UPDATE 故障不通知、原请求重试、外层回滚不通知及草稿保留。首次改通知位置误放读取方法造成编译错误，随后测试使用精确异常类型未接受既有派生 Conflict 异常，均已修正并保留日志。最终 WinUI 构建及确定性全量 441/441（credit-transaction-bus-full.log，2 分 15 秒）通过；Core 全量 744/744（credit-transaction-core-full.log，4 分 18 秒）通过，无失败或跳过，既有警告保留。
- 仍待人物资料/参与编辑器多查询一致读取；借用外层的新图片准备契约和其他资产保存最终审计；其余写入路径及后续业务客户端接入。实际用户数据库、归档、资料图片及原始媒体未操作，无 schema 改动，整体计划未完成。

### NFO 写入期间的文件竞争（2026-10-01）

- NfoMetadataWriter 按规范化完整目标路径使用有界 64 个进程内锁；同路径的不同 writer 串行进行读取、保留式合并和发布，避免两个局部更新各自覆盖另一个字段，不长期保留每个媒体路径。
- 已有 NFO 通过同一个只读文件句柄完成 SHA-256 指纹和安全 XML 读取，期间不允许原位写入。临时文件生成后，在原子发布前重新检查原始内容指纹；已观察到的替换、删除或目录删除抛出 NfoWriteConflictException，不改写目标或原备份。初始无文件时使用不覆盖的 File.Move，途中新出现的文件也不会被覆盖。已有文件无备份模式亦使用 File.Replace，删除竞争不会被普通覆盖 Move 自动重新创建。
- 幂等判断先完成，不在最后目标指纹复核与 File.Replace 之间再读取其他文件；内容无变化继续保留原文件字节与原备份。失败清理本次临时文件，持久导出服务保留未完成请求。
- 新增六例外部替换/删除/新出现×备份开关，以及两个 writer 并发部分字段更新，验证外部内容/旧备份/未知节点/注释保留和无临时文件遗留。Metadata 全量 101/101（nfo-write-concurrency-metadata-final.log，107 毫秒）通过；WinUI 构建及确定性全量 438/438（nfo-write-concurrency-bus-full.log，2 分 10 秒）通过，无失败或跳过，既有警告保留。首次拆分辅助方法后 nameof 参数作用域编译错误已修正，原始日志保留。本轮无 Data schema 改动，Core 最近全量 735/735 的 Data 代码未改变。
- 限制：常规文件 API 不提供“比较内容后条件替换”的跨程序原子指令。进程内锁只协调 Koukei writer；其他程序不遵循锁且恰在最后复核与原子替换之间替换目标，仍有很短的竞争窗口。这里证明已观察变化拒绝及应用内串行，不声称对所有外部程序实现绝对互斥。未操作实际用户库或原始 NFO。
- 下一处已确认的保存契约缺口：CreditMetadataStore 和 MediaCreditAssociationStore 仍直接创建自己的事务，没有借用外层保存点；CreditMetadataStore 尚无未保存草稿保护，CreditMetadataBus 无条件发布通知。人物参与通知现由 UI 对话框发布，尚未收拢到 Bus 提交归属。图片生命周期、多查询一致性和其余写入最终审计继续未完成，整体计划未完成。

### NFO 导出的提交后持久请求（2026-10-01）

- 新增 MediaNfoExports 与增量 DurableNfoExport 迁移：稳定请求 GUID、真实作品外键（删除级联）、UTC 毫秒请求/尝试时间、非负尝试次数、按尝试/请求时间与 ID 的重试索引。模型快照与 schema 自检覆盖列、外键、CHECK、索引；旧记录没有自动生成导出请求。
- MetadataItemUpdate.RequestNfoExport 在资料保存事务中创建请求，资料或请求 INSERT 失败整批回滚，支持原请求重试及外层保存点。元数据提供方应用的原 WriteLocalNfo 分支改为事务内记录，只有自有提交后才尝试导出；借用外层事务不写 NFO。导出服务拒绝活动事务或未保存草稿，不内部提交调用方事务。
- ILocalMetadataExportBus.FlushAsync 每批最多 60 条，无网络；从已提交作品快照生成 NFO，沿用安全 XML、未知节点/注释保留、临时文件原子替换与备份。损坏文件、写入或完成标记失败保留请求；只删除本批稳定请求 ID，不删除同作品后来产生的新请求。最后尝试时间让失败请求退出本轮优先位置。初始化完成后恢复一批已提交请求，也可在调用方提交/释放事务后显式调用 FlushAsync。每数据库进程内串行导出，同作品一批请求合并为一次文件写入；业务请求不按派生缓存或已结束扫描的保留期清理。
- schema 专项 8/8；Bus 专项 17/17。新增测试覆盖资料+请求最终 INSERT 故障、原请求重试、外层回滚及之前工作保留、活动事务禁止导出、提交后 NFO 和备份、未知 XML/注释保留、损坏 NFO 不覆盖和重启后重试、稳定请求完成不误删后来请求、作品删除级联以及真实 FK/CHECK。首次 Core 专项一例断言读到原 EF 跟踪值；改成 AsNoTracking 后全量又暴露基类 ExecuteDelete 的查询翻译限制，测试改为参数化 SQL 实际验证外键，失败日志保留。WinUI 构建及确定性全量 437/437（nfo-export-bus-full.log，2 分 11 秒），Core 修正后全量 735/735（nfo-export-core-verified.log，4 分 14 秒），无失败或跳过。
- 当前提供方 EffectiveOptions 默认 WriteLocalNfo=false，未新增导出开关或 UI；新持久请求及显式重试 Bus 可独立使用，不能据此宣称用户交互已接通。读取的是执行时已提交的最新作品资料，而非替换用户确认时的数据库版本；资料写入仍要求原 ExpectedRevision。
- 新增完成标记 DELETE 故障用例发现重复导出会累积 XML 排版空白并覆盖最初备份；NfoMetadataWriter 现比较保留式更新前后的 XML 内容（保留有意义的文本、属性、注释及 xml:space）及准备文件字节，一致时不替换文件、不覆盖备份。故障重试专项 4/4（nfo-export-retry-verified.log，7 秒）通过，追加比较时忽略序列化的命名空间前缀声明，但保留展开后的命名空间身份。Metadata 全量 94/94（nfo-export-metadata-final.log，111 毫秒）通过；最终 WinUI 构建及确定性全量 438/438（nfo-export-bus-final.log，2 分 9 秒）通过，无失败或跳过，既有警告保留。尚未证明全部外部文件路径完成协调：外部软件同时修改 NFO 的竞争仍需审计；图片暂存与宽限期清理另行核对，其他写入、多查询一致性及业务客户端接入继续待完成。实际用户数据库/归档/原始文件未操作，本轮测试仅隔离目录，整体计划未完成。

### 直接导入的正式收录库确认（2026-10-01）

- DirectMediaImportTargetSnapshot 与 Bus 快照增加 Libraries（库 ID/Revision）。同一一致读取事务中查询所有受影响作品及祖先的正式 LibraryMembership 所属库，并包含显式目标库，按 GUID 稳定排序；与扫描归属库存独立，不从文件扫描根推断正式收录。
- 保存原样传递并在写事务/外层保存点内比较完整库集合及版本。间接库修改、解除原收录或新增收录均拒绝旧确认，不自动补取新版本。包含关系不自动传播正式收录；现有显式库单值版本契约继续保留。
- Core 专项 25/25（direct-import-library-snapshot.log，11 秒），其中新增六例覆盖库修订/收录删除/收录新增×自有/外层事务，旧确认拒绝且无文件/作品遗留；最终包含关系 INSERT 故障整批回滚，原请求重试及外层最终回滚。Bus 新增无显式库时集合映射、旧版本拒绝不通知、重新确认成功通知一次的实际调用测试。最终 Core 全量 732/732（direct-import-formal-library-core-full.log，3 分 56 秒），WinUI 构建及确定性全量 434/434（direct-import-formal-library-bus-full.log，2 分 4 秒），无失败或跳过，既有警告保留。
- 本轮无 schema/UI 改动，实际用户库及原始文件未操作。仍待其他写入最终审计、多查询一致读取、NFO/图片外部文件事务边界和后续业务客户端接入。额外核对 MetadataScraperBus.ApplyAsync：借用外层事务时资料保存不通知，但后续仍执行 NFO 写入；调用方随后回滚会令外部文件先于数据库生效，该具体边界尚未修正。

### 导入的共用物理文件库存快照（2026-10-01）

- 抽取 ImportInventorySnapshotReader，直接导入与整理导入共用。按 400 个规范化路径分批投影，并以稳定路径/GUID 排序计算 SHA-256；覆盖请求路径集合、已有文件 ID/ContentRevision/存储根与相对坐标、根 Revision/位置、可用/缺失状态、尺寸/时间/哈希/文件系统身份/格式、探测状态与原始探测快照、版本分段占用、双向附件关系及相关文件/根修订、资料文档和图片引用、扫描归属及扫描根配置/所属库版本。只查数据库，无网络或物理文件探测，借用调用方一致事务；不从扫描位置推断正式库收录。
- DirectMediaImportTargetSnapshot 与 Bus 快照新增 opaque InventoryFingerprint，准备时在同一读取事务内计算，ExpectedTargets 在提交写事务/保存点中原样复核。主文件、请求的字幕/歌词/NFO 等附件均纳入；没有登记文件也包含规范化路径集合，改变未登记路径不能沿用旧确认。整理导入共用读取器，token 更新为 v4，不兼容接受旧库存格式的确认 token，不自动更新确认。
- 既有直接/整理导入专项 71/71（direct-import-inventory-focused.log，27 秒）。新增 DirectImportInventorySnapshotTests 二十五例：十二类库存变化×自有/外层（内容修订、可用状态、根修订、扫描归属/根配置/库修订、原始探测快照、双向附件、新文件出现/已有文件删除、请求附件修订），即使无媒体关联也拒绝旧确认；失败无作品/分段遗留、保留外层此前工作；新快照下最后作品 INSERT 故障回滚文件事实、原请求重试及外层最终回滚；反向附件造成的循环由明确 File attachment cycle 约束拒绝并回滚。另验证修改未登记路径亦拒绝。专项 25/25（direct-import-inventory-snapshot.log，12 秒），循环断言随后加强进入全量。
- Bus 增加两例，验证未关联媒体主文件修订与请求附件的可用状态变化导致库存指纹变化，原确认拒绝不通知、最后 SQL 故障不通知、原新快照请求重试一次并保留原主文件/附件 ID。WinUI 构建及确定性全量 433/433（direct-import-inventory-bus-full.log，2 分 4 秒），无失败或跳过。Core 全量 726/726（direct-import-inventory-core-full.log，3 分 58 秒），无失败或跳过。
- 文件事实保护已接通，不表示文件系统实际探测、NFO/图片文件提交或界面会话已接通。隐含正式库收录的相关库版本仍需审计；其他资料/图片/缓存保存入口及外部文件事务边界仍待收拢。没有 schema/UI 交互变更，实际用户库/归档/媒体文件未操作，整体计划未完成。

### 直接导入强制原始目标快照（2026-10-01）

- Data DirectMediaImportRequest 与 Bus MediaImportCommitRequest 改为不可变初始化的 record 请求，新增 ExpectedTargets。除无写入的 Skip 外，CommitDirectAsync 在自有写事务/外层保存点内保留既有作品、库、列表、花絮所属标量版本检查，并强制原始目标快照；没有快照返回 import.targets-required。读取当前目标后逐项核对完整媒体 ID 集合、Revision、类型、直接父级、缺失显式 ID 集合及库/列表版本；新增/删除目标、已有草稿出现、匹配季变化或祖先修订均返回 import.targets-conflict。保存不自动准备或替换 ExpectedTargets，路径唯一竞争的原有重试亦继续复核原快照。
- Bus 原样映射快照。TargetRevision 增加 opaque TypeCode，往返保留每种媒体的精确类型，分类与合集类型仅作公开展示信息；已有文件可能由非导入分类的实体持有，不能从 Unknown 分类逆推 Data 类型。公共接口只含 Bus DTO/基础值，无 Data 类型泄漏。UI 未接入新增快照，不能用最新版本自动填入提交以兼容旧会话。
- 既有行为测试显式通过 tests Infrastructure 的 CommitPreparedAsync/CreatePreparedMediaAsync 读取并携带快照，生产没有兼容重载或保存内准备。Core 既有导入/专辑/库专项 68/68（direct-import-confirmed-focused.log，26 秒）。新增 DirectImportConfirmedSnapshotTests 十五例：目标专辑、电影合集、剧集祖先、显式季、来源旧专辑和已有草稿身份变化×自有/外层；原快照拒绝不写入、保留外层此前工作；新快照下关系 INSERT/UPDATE 故障整批回滚与同请求重试；缺失/不完整/伪造修订快照拒绝，Skip 无写入，确认后新增匹配季或删除目标拒绝。专项 15/15（direct-import-confirmed-snapshot.log，9 秒）。最终 Core 全量 701/701（direct-import-confirmed-core-full.log，3 分 50 秒），无失败或跳过。
- Bus 新增原快照缺失/过期不通知、关系故障回滚后同请求重试成功一次，以及非导入分类文件所属实体的精确类型往返。初次 WinUI 全量六处旧测试准备步骤仍未携带快照而失败（direct-import-confirmed-bus-full.log，425 通过/6 失败），已将人员导入、专辑队列、扫描、库收录、资料详情等测试及 smoke 准备调用改为明确准备；原行为断言保留，不放宽生产契约。最终 WinUI 构建及确定性全量 431/431（direct-import-confirmed-bus-verified.log，2 分钟），无失败或跳过，既有警告保留。
- 本阶段完成媒体目标及祖先快照的提交校验，不表示所有物理文件状态已受保护：直接导入已登记文件内容修订、坐标/可用状态/附件与存储根的完整快照仍需补齐；来源隐含库收录的相关库版本及其他保存审计仍需核对。UI 会话快照准备/传递与 NFO/图片外部文件事务边界仍未完成。实际用户库/归档/媒体未操作，没有 schema 或 UI 交互变更，整体计划未完成。

### 直接导入的显式季身份（2026-10-01）

- Data/Bus 导入请求新增 ExistingSeasonId，导入及目标快照映射完整传递。ReadTargetSnapshotAsync 将显式季 ID 纳入目标/缺失实体集合；选定季时不再按季号额外读取另一个季替代。新增共用 ReadSelectedSeasonAsync，校验选中实体为现存 TvSeason、直接父级为所选剧集且季号一致；缺失或不符拒绝，在原导入事务内回滚文件/作品/结构。
- 复用已有路径、显式 UseExisting 及 AttachAsVersion 的剧集均检查所选季；若已有包含关系属于另一季，返回冲突而不移动、不忽略选择。显式复用沿用 RepairMissingStructureAsync，只有缺失包含时修复，已整理关系不搬动。未选季时保留既有“系列 ID + 季号唯一候选复用/不存在新建”规则，查询最多两条并防御性拒绝歧义，不按名称复用。
- 重新核对发现数据库早已有禁止同系列重复季号的触发器；该业务约束保留，不为测试或同名区分放宽。最初测试设想重复季号被触发器拒绝（direct-import-season-focused.log），随后调整为同名不同系列/不同季号、显式 GUID 与删除后同名同号新实体的真实情形；另测试准备复用已保存父级导航造成重复 PK，改为 MediaMembership.Create(已有父级 ID)，重复季号测试检查明确触发器错误，避免错误原因通过断言。
- 新增 DirectImportSeasonIdentityTests 十例，覆盖显式 ID/系列/季号校验、自有/外层、失败保留此前工作、最后作品 INSERT 故障回滚与同请求重试、唯一季复用和缺失季新建、数据库重复季号拒绝、选定季删除后不复用替代 GUID、已有路径/显式复用剧集不忽略选择或移动；Core 季/快照/既有导入专项 23/23（direct-import-season-verified.log，12 秒）。Bus 增加真实请求验证同名不同系列不误关联、快照选中季身份、冲突不通知、新导入只通知一次及不增加季。首次全量 Core 685/685（direct-import-season-core-full.log，3 分 40 秒）、WinUI 429/429（direct-import-season-bus-full.log，2 分钟）通过；随后继续审计补齐 AttachAsVersion 所选季校验，并增加第三条复用路径专项。最终 Core 全量 686/686（direct-import-season-core-verified.log，3 分 43 秒），WinUI 构建及确定性全量 429/429（direct-import-season-bus-verified.log，1 分 59 秒），无失败或跳过，既有警告保留。
- 此项完成身份选择，不替代完整快照的提交校验。ReadTargetSnapshotAsync 的媒体/祖先版本仍待绑定保存请求并强制复核，UI 尚未准备/传递全部目标版本及新增季选择；NFO/图片文件事务边界等仍待完成。无 schema/UI 交互变更，实际用户库/归档/媒体原文件未操作，整体计划未完成。

### 直接导入目标与祖先的一致读取契约（2026-10-01）

- 新增 Data MediaImportService.ReadTargetSnapshotAsync 与 DirectMediaImportTargetSnapshot/TargetRevision。以请求显式作品/专辑/合集/花絮所属 GUID、已存在草稿 GUID、已有物理路径的版本所属作品为种子；剧集导入还读取目标系列下与季号匹配的现有季，递归读取全部种子的原父级/祖先。返回按 GUID 稳定排序的 ID/Revision/类型/直接父级、缺失的显式媒体 ID、媒体库及播放列表 Revision。新草稿 ID 不存在不视为错误，也不按名称匹配任何实体；已有草稿 ID 则返回当前版本供后续保护。
- 路径归属、季、递归目标、库与播放列表的分段 SQL 使用单一读取事务；已存在外层事务时只借用，不提交或处置。读取不保存、清除或替换上下文草稿，失败释放自有事务并保留外层事务可用性。快照值不会因后续重新读取而原地变化；不将读取到的新值自动塞入保存请求。
- IMediaImportBus 增加同名只读方法，Bus DTO 使用公开媒体分类/合集类型/ID/long/父级，不暴露 Data 类型；共用 CreateProbe 映射避免两种请求入口的类型映射分歧。此方法不读取 NFO、联网、发布通知或调用保存。UI 尚未接入，不新增交互。
- 新增 DirectImportTargetSnapshotTests 四例，覆盖原文件所属剧集及旧祖先、新系列与匹配季、同名实体 ID 分离、显式缺失目标、自有/外层、重新读取仅新快照版本变化、已存在/未存在同名草稿、全部查询同一 DbTransaction、故障释放与草稿/外层此前工作保留。专项 4/4（direct-import-snapshot-focused.log，5 秒）。Bus 增加真实调用验证分类/祖先/库与列表版本、缺失 GUID、不写文件/不通知及借用事务保留未保存草稿。初次 WinUI 编译因测试误用 TvSeries/TvSeason 分类枚举失败（direct-import-snapshot-bus-full.log）；修正并增加独立 CollectionKind，保持系列/季/专辑的类型区别。最终 Core 全量 676/676（direct-import-snapshot-core-full.log，3 分 39 秒），WinUI 构建及确定性全量 428/428（direct-import-snapshot-bus-verified.log，1 分 58 秒），无失败或跳过，既有警告保留。
- 此阶段完成快照准备与接口基础，不代表专辑/合集/季/祖先在 CommitDirectAsync 已被强制保护。下一步需将已确认快照携带到保存并事务内复核完整集合及版本，处理已有草稿继续使用、来源原包含链和季身份/歧义；现有标量作品/列表/花絮所属版本校验保持。UI 会话版本快照、NFO/图片外部文件事务边界等仍未完成，实际用户库/归档/媒体未操作，整体计划未完成。

### 直接导入花絮归属的双方版本保护（2026-10-01）

- Data/Bus 直接导入契约新增 ExpectedRelatedOwnerRevision，MediaImportBus 原样传递；ValidateImportTargetsAsync 在写入前校验所属作品 GUID/Revision，未提供或过期拒绝，不存在返回 owner-missing。已有路径的视频在关联修改前还必须携带与实际视频相符的 ExistingMediaItemId/ExpectedItemRevision，不能通过自动路径复用绕过视频版本；显式 UseExisting 仍使用强制目标作品版本校验。
- 审计发现显式 UseExisting 分支未应用 RelatedOwnerItemId，现接入共用 ApplyRelatedVideoAsync。新建视频、已有路径复用、显式复用均在导入事务/外层保存点中提交花絮关系，沿用禁止隐式换所属作品、媒体类型校验及 DbContext 对关系双方 Revision 的原子联动；不新增名字复用/父子传播。既有花絮导入测试请求补齐所属作品的读取版本。
- 新增 DirectImportRelatedRevisionTests 七例，覆盖三条路径×自有/外层事务、所属作品缺失/过期、已有视频缺失/过期版本拒绝、已登记文件不新增、相关视频 INSERT 故障双方版本及新媒体/文件/关系一起回滚、外层此前工作保留、原请求重试和外层最终回滚；不存在所属 GUID 时同名影片不替代。Core 直接导入专项 33/33（direct-import-related-focused.log，13 秒）。Bus 新增两例验证新建/显式复用来源版本传递、过期/故障不通知、外层保存不提前通知、回滚后原请求重试成功一次，且显式复用真实写入归属。最终 Core 全量 672/672（direct-import-related-core-full.log，3 分 40 秒），WinUI 构建及确定性全量 427/427（direct-import-related-bus-full.log，1 分 58 秒），无失败或跳过，既有警告保留。
- 本阶段仍仅覆盖 Data/Bus，现有 UI 会话未保存/传递新增版本，统一预览/会话版本快照接入待后续完成；不能提交前取当前版本充当预期值。目标专辑/合集/季及相关祖先的完整版本、其他保存审计与 NFO/图片外部文件事务边界仍未完成。实际用户库/归档/媒体原文件未操作，没有 UI 交互或 schema 变更，整体计划保持未完成。

### 直接导入的播放列表版本与原子收录（2026-10-01）

- DirectMediaImportRequest 与 Bus MediaImportCommitRequest 增加 ExpectedPlaylistRevision，MediaImportBus 原样传递。ValidateImportTargetsAsync 在写入前检查显式列表 GUID 和预期版本，缺失/过期返回 playlist.conflict、列表不存在返回 playlist.missing；Skip 保持不写入。直接导入的新建、既有路径复用、显式复用/追加版本共用 AddToPlaylistAsync，实际新增收录以条件 UPDATE 递增列表 Revision/UTC 保存时间，再在同一事务内保存条目；已有关联不改版本。
- 新增 DirectImportPlaylistRevisionTests 三例：缺失/过期拒绝不遗留媒体/文件；自有/外层事务，PlaylistItems INSERT 故障回滚媒体/文件/版本/列表修订，外层此前工作保留，移除故障同请求重试；重复路径/重复收录无变化且版本不前进，外层最终回滚；不存在的列表不会按同名复用。既有 MediaImportServiceTests 的播放列表导入请求改为传读取到的预期版本。Core 直接导入专项 26/26（direct-import-playlist-focused.log，12 秒）。Bus 新增两例覆盖 DTO 传递、缺失/过期及 SQL 故障不通知、成功自有事务一次、外层事务不提前通知、重复收录不通知及外层回滚。最终 Core 全量 665/665（direct-import-playlist-core-full.log，3 分 35 秒），WinUI 构建及确定性全量 425/425（direct-import-playlist-bus-full.log，1 分 56 秒），无失败或跳过，既有警告保留。
- 此阶段限定 Data/Bus 保存契约；现有 UI 导入会话尚未保存或传递新播放列表预期版本，亦尚未完整准备作品/其他目标版本。按照用户暂不考虑交互的要求未改 UI；不能将通过构建宣称为这些交互已接通，后续需统一导入预览/会话版本快照，不能提交时自动取最新值绕过确认。专辑/合集/季/花絮所属等目标版本及 NFO/图片外部文件事务边界仍待完成。实际用户库、归档与媒体文件未操作，整体计划未完成。

### 直接导入无媒体库目标的并发保护（2026-10-01）

- MediaImportService 将 ValidateLibraryImportAsync 改为 ValidateImportTargetsAsync：仅 Skip 跳过检查，媒体库校验仍按显式 LibraryId 执行，但 UseExisting/AttachAsVersion 的目标作品存在性与 ExpectedItemRevision 校验独立于媒体库。未指定库时同样拒绝缺失/过期版本和已删除目标，不能因 LibraryId 为 NULL 绕过保护；同名新建作品不能替代选中的 GUID。不在保存时自动补读新版本，也不新增旧接口兼容分支。
- 新增 DirectImportTargetRevisionTests 十例，覆盖复用/追加版本、自有/外层事务、缺失/过期版本、重新读取后的有效请求、原实体删除且同名实体存在、失败不遗留文件/分段/版本/收录、外层此前工作保留和最终回滚；追加版本 INSERT 故障回滚作品修订及全部文件关系，原请求重试成功。Core 直接导入/库收录专项 17/17（direct-import-target-focused.log，9 秒）。Bus 增加两个运行时测试：无库的复用/追加版本缺失或过期拒绝不通知，新的有效请求只有实际变化才通知，亦不自动创建库收录。WinUI 构建及确定性全量 423/423（direct-import-target-bus-full.log，1 分 53 秒）。Core 初次全量 660 通过、2 失败（direct-import-target-core-full.log）：专辑删除测试准备步骤追加版本缺失预期版本且未检查返回状态，现补齐当前作品 Revision 和 Imported 断言，保留完整物理文件不删除的原断言；最终 Core 全量 662/662（direct-import-target-core-verified.log，3 分 33 秒），无失败或跳过，既有警告保留。
- 本阶段仅修复已有作品 ExpectedItemRevision 的明确绕过点。目标专辑/合集/季、播放列表、花絮所属作品及其祖先的完整预期版本、隐式已登记文件路径的变更边界仍需审计；NFO/图片外部文件与数据库事务边界亦未完成。没有 schema/UI 交互变更，实际用户库/归档/媒体文件未操作，计划继续保持未完成。

### 整理导入的已登记文件快照（2026-10-01）

- 整理导入预览 token 升级为 v3，保留请求、导入草稿及引用媒体版本，增加已有物理文件的 ID、内容修订、存储坐标、存储根修订/位置、可用状态/缺失时间、扫描归属、版本分段占用和附件关系。附件包括关联 ID、用途/顺序、目标文件修订/坐标/状态及目标存储根；扫描根配置和其媒体库的 Revision/类型亦纳入快照。路径按 400 项分批数据库查询，ID 排序后计算稳定指纹；公开预览仍使用一致读取事务，提交在业务写事务内复算，不在确认后直接采用新文件状态。
- 新增 OrganizationImportInventoryTests 十八例，覆盖九类变化及自有/外层事务：内容修订、可用状态、存储根修订、扫描归属、媒体库修订、扫描根启用状态、文件删除、新增附件和预览后文件出现。旧 token 拒绝后不提交文件/作品/分段/历史；保留外层此前工作；重新预览后历史 INSERT 故障整批回滚、同请求重试成功，外层最终回滚仍还原。Core 专项 19/19（organization-inventory-focused.log）。初次新增测试存在 DbSet 属性误用、删除查询自动 Include 及重复添加已保存导航实体的问题，已修正。
- Bus 增加文件修订变化拒绝旧预览且不通知、最终历史 INSERT 故障不通知、相同新预览请求重试只通知一次并保留原文件 ID 的运行时测试。WinUI 构建及确定性全量 421/421（organization-inventory-bus-full.log，1 分 51 秒），无失败或跳过。Core 初次全量 651 通过、1 失败（organization-inventory-core-full.log）：旧测试期待预览后文件被其他作品占用可以直接排除，现按强制原始预览规则改为先拒绝旧 token，再由新预览确认排除；最终 Core 全量 652/652（organization-inventory-core-verified.log，3 分 29 秒），无失败或跳过；初次失败日志保留。
- 此项不根据扫描目录推断正式 LibraryMembership，不将任务状态更新混入资料并发。仍需完成直接导入全部相关目标版本（现有作品检查当前仅在指定 LibraryId 时执行，未指定库的追加版本及目标专辑/合集/播放列表需补齐）、其他库收录/资料/图片/缓存保存入口审计及 NFO/图片外部文件事务边界；完整提供方/NFO 来源类型属于后续业务接入。没有 schema 或 UI 布局变更，实际用户库/归档/原始媒体未操作，整体计划仍未完成。

### 整理草稿来源身份完整落库（2026-10-01）

- MediaOrganizationService.NormalizeDraftExternalIds 规范化 ResourceType（提供时非空、长度上限 128、trim/lower invariant）；同提供方多个不同外部 ID 或多个不同已知资源类型拒绝，不因外部 ID 文本相同而丢弃资源冲突。外部 ID 是不透明字符串，重复判断改为 Ordinal，大小写不同不被静默折叠。一个作品仍按已有 schema 每提供方一个绑定槽，不新增同提供方多绑定兼容层。
- 同一提供方/同一外部 ID 的未知与明确类型重复可以按已有主记录优先规则合并表示，并保留重复输入明确提供的唯一已知类型；全未知仍为 NULL，不从合集类型/自由文本猜测。AddExternalIds 将 ResourceType 写入正式 MediaMetadataExternalId，覆盖顶层合集和季草稿的共用保存路径，所有来源字段在业务事务内提交。
- 新增 OrganizationSourceIdentityTests 十二例，覆盖手动整理/整理导入、已知/未知类型、自有/外层事务、主记录未知而重复记录明确类型、预览/正式存储/资料快照/候选回读、最终历史 INSERT 故障的资料/新合集整批回滚与同请求重试、外层此前工作保留及最终回滚；类型冲突、大小写不同的外部 ID、空类型及过长类型在写入前拒绝。Core 来源/既有整理专项 36/36（organization-source-identity-focused.log）。Bus 新增候选来源通过预览、提交、资料及合集候选回读保持资源类型，以及冲突不写入/不通知的运行时用例。最终 Core 全量 634/634（organization-source-identity-core-full.log，3 分 32 秒），WinUI 构建及确定性全量 420/420（organization-source-identity-bus-full.log，1 分 51 秒），无失败或跳过，既有警告保留。
- 整理草稿显式来源 DTO 的丢失点已修正。旧提供方/建议行的无类型来源仍按未知保存，不自动补写；完整提供方和 NFO 的资源类型传递仍属于后续业务改造。直接导入完整目标版本、整理导入库/已有文件版本、其他保存与图片/缓存写入及 NFO 外部文件边界仍需完成。实际用户库/归档/原始文件未操作，无 schema 或 UI 交互变更，整体计划未完成。

### 撤销父级合法性与整理整数版本（2026-10-01）

- 撤销预览批量读取非音乐恢复父级的当前类型，原父级不存在或不满足 MediaHierarchyStore.Allows 时直接返回 InvalidTarget，保留音乐必须有专辑的既有检查。同名新建合集不替代历史父级 ID；已确认 token 后父级变化仍先拒绝原请求，重新预览才确认已知冲突，冲突项目不恢复类型或关系。预览查询仍使用一致读取事务。
- 审计发现整理 SQL 修改类型/编号及解除/保留决定时，若包含关系没有变化，整数 Revision 可能不变。UpsertResolutionAsync 现同时递增作品 Revision 并写 UTC 保存时间，覆盖手动/自动整理及整理导入；RestoreSnapshotFieldsAsync 在恢复字段时递增 Revision，覆盖不改变父级/横向关联的撤销。已有关系端点联动可能额外递增，版本要求是严格前进，不将事务内部多步变化强行降为一次。历史快照继续记录最终版本；资料编辑等 long 预期版本请求不能再跨越整理/撤销覆盖。
- 新增 OrganizationParentAndRevisionTests 24 例：有声书/广播/电影/剧集原父级删除及类型变化、自有/外层事务、同名新实体不复用、旧 token 拒绝与新预览冲突；无父级变化的类型/编号/决定/自动整理及撤销版本前进，旧资料版本拒绝，最终历史 INSERT 故障版本/关系整批回滚、原请求重试及外层之前工作保留。Core 整理/关系专项 102/102（organization-parent-revision-focused.log）。Bus 新增整理/撤销后旧资料编辑器保存冲突及不额外通知的实际调用测试；初次测试请求误用 EditedFields 且枚举名称歧义，修正为现有 ChangedFields/限定 Bus 类型，失败日志保留。最终 Core 全量 622/622（organization-parent-revision-core-full.log，3 分 25 秒），WinUI 构建及确定性全量 419/419（organization-parent-revision-bus-verified.log，1 分 49 秒），无失败或跳过，既有警告保留。
- 仍待直接导入完整关联目标版本、整理导入库收录/已有文件版本、其他保存及图片/缓存写入、NFO 外部文件事务边界。另核对到整理草稿 AddExternalIds 落库遗漏 ResourceType，NormalizeDraftExternalIds 也未检查同提供方/同外部 ID 但不同资源类型的冲突；DTO 传递并不能证明落库完整，该来源契约须后续修正。实际用户库/归档/原始文件未操作，无 schema 或 UI 交互变更，整体计划未完成。

### 撤销的原始预览契约（2026-10-01）

- Data/Bus 的撤销预览增加 PreviewToken 与 SelectedItemIds，撤销请求必须携带非空 token。token 绑定历史操作记录、原始完整选择范围、当前作品快照、恢复目标/当前父级及祖先、原有与当前横向/花絮关联端点、已创建结构版本及可撤销/冲突/可删除范围。UndoAsync 在写事务或外层保存点内重新读取并比较原 token，变化则拒绝，不内部更新 token 来通过请求。
- 撤销公开预览接入一致读取事务，泛化既有 ReadPreviewAsync 供三种预览共用；读取失败释放自有事务但保留外层事务和未保存草稿。现有页面传已展示的 token 与 SelectedItemIds，而非仅传可撤销子集，保留冲突项目的原确认范围。Bus 校验并映射 token，既有通知仍仅在自有事务实际提交后发布，没有 UI 布局或交互变更。
- 既有行为测试通过测试 Infrastructure 的 UndoPreparedAsync 显式准备预览后调用强制接口；不新增生产兼容重载或内部自动补预览的保存路径。批量快照/专辑查询计数测试直接使用已有预览 token，保持故障注入发生在原写入位置与查询计数口径。
- 新增 OrganizationUndoPreviewTests 覆盖恢复/当前专辑、作品、关联端点竞争及原实体删除，自有/外层拒绝旧预览且此前工作保留；缺失/伪造 token 与更换选择范围拒绝；重新预览后的已知冲突不覆盖其他工作；最终历史 INSERT 故障整批回滚，原 token 原请求重试。读取事务专项增加撤销路径。Core 既有整理/关系回归 66/66（organization-undo-token-focused.log），新增撤销/读取专项 27/27（organization-undo-token-verified.log），之后加强故障重试覆盖进入全量。Bus 新增缺失/过期/变更选择范围不通知，完整原范围恢复有效项且保留用户修改的运行时测试，页面契约防止遗漏 token/原范围。最终 Core 全量 598/598（organization-undo-token-core-full.log，3 分 20 秒），WinUI 构建及确定性全量 418/418（organization-undo-token-bus-full.log，1 分 49 秒），无失败或跳过，既有警告保留。
- 仍需审计非音乐恢复父级的删除/类型合法性（当前预览专门检查原专辑存在性，其他类型可能直到恢复写入才拒绝），整理导入库/已有物理文件版本、直接导入完整目标版本、其他保存入口及图片/缓存写入，NFO 与外层事务边界。原 token 校验不等于这些所有写入已完成。实际用户库/归档/原始文件未操作，整体计划未完成。

### 整理预览的关联版本与一致读取（2026-10-01）

- 整理及整理导入预览 token 升级为 v2，绑定递归读取的目标合集/季、草稿季已有父级、来源当前父级及祖先、横向作品和花絮关联端点及其祖先的 ID/Revision/类型/直接父级。提交在写事务内重算并比较 token，任一引用变化时拒绝旧预览，不在保存时补读新版本绕过保护。目标仍以实体 ID 导航/选择，预期版本由用户确认的原始 token 携带，不新增兼容 v1 token 或 UI 控件。
- 选中作品本身沿用原逐项快照冲突处理：独立来源条目字段过期仍可排除该项、提交其他有效项，引用聚合变化则拒绝整份旧预览。自动整理在已有写事务内生成与消费 token。手动/导入公开预览的多段 SQL 放入同一读取事务；已有外层事务时参与但不提交、不处置，读取失败释放自有事务且保留上下文草稿。
- 新增 OrganizationPreviewRevisionTests：目标季/剧集、来源旧季/剧集仅版本变化时作品快照仍相同但旧 token 拒绝，自有/外层回滚保留原关系及此前工作；整理导入已有目标/新季草稿父级版本变化不遗留导入文件/作品/季，重新预览后成功且外层可整体回滚；横向音乐关联端点竞争；所有预览 SQL 同一事务、读取故障不泄漏事务/不清除草稿及外层失败后仍可继续使用。初次编译测试 Video 命名空间歧义已修正，日志保留。Core 整理/关系专项 64/64（organization-preview-revisions-verified.log），新增版本与快照专项 15/15（organization-preview-snapshot-verified.log）。Bus 新增只改变目标版本时旧 token 拒绝且不通知、重新预览提交一次的运行时测试。最终 Core 全量 586/586（organization-preview-core-full.log，3 分 14 秒），WinUI 构建及确定性全量 417/417（organization-preview-bus-full.log，1 分 50 秒），无失败或跳过，既有警告保留。
- 仍需收拢撤销确认的原始预览契约、直接导入的全部目标版本、整理导入库收录/已有物理文件版本及其他图片/缓存写入，NFO 外部文件与外层事务边界。此处仅证明预览引用的媒体聚合版本，不推广为整个导入请求、撤销或外部文件已满足统一版本契约。实际用户库/归档/原始媒体未操作，整体计划未完成。

### 整理提交后通知归属（2026-10-01）

- MediaOrganizationService 暴露内部 HasTransaction。MediaOrganizationBus 手动整理、自动整理、整理导入、撤销及建议替换记录保存前事务归属，只有自有事务成功提交后发布 MediaContentChangeNotifier；借用外层事务时保存点释放不提前通知，异常不发布。整理/导入/自动整理没有有效操作时不发布；撤销即使无可恢复作品，若创建历史操作记录仍属于实际写入并发布历史视图失效通知。
- 联网建议流程的本地阶段与最终阶段各自保存成功后通知，后续网络/最终保存失败不掩盖已经持久化的本地阶段。整理页、生命周期整理导入及后台协调器移除重复发布；后台协调器通过既有 DeferNotifications 合并建议及自动整理已提交事件，保留此前阶段在后续失败时的事件。没有新增 UI 交互或布局。
- 新增 MediaOrganizationBusTests 两项运行时用例，验证手动整理/撤销/自动整理/建议各一次，无有效操作及过期请求不通知，整理/撤销/建议 SQL 故障不通知，整理/自动整理/建议/撤销外层事务不通知，直接和生命周期整理导入各一次、导入故障/外层回滚不通知及原请求重试。更新页面契约测试，防止重新引入页面发布；初次相关专项 28/28（TestResults/organization-notification-focused.log），加强边界后最终 Core 全量 571/571（organization-notification-core-full.log，3 分 7 秒），WinUI 构建及确定性全量 416/416（organization-notification-bus-full.log，1 分 47 秒），无失败或跳过，既有警告保留。
- 剩余为整理/导入/撤销涉及的全部关联目标版本、其他库收录及图片/缓存写入审计、NFO 外部文件与外层事务边界。当前 CreatePreviewToken 只绑定请求，MediaOrganizationTargetRef 只带 ExistingId/DraftKey，没有目标预期版本；不能以重新验证类型/存在性代替预览后目标版本保护，下一阶段需收拢。队列自身状态写入不在本次内容提交审计范围内；不以通知测试证明这些项目完成。实际用户库、归档和原始媒体未操作，整体方案保持未完成。

### 整理写入的外层事务保存点（2026-10-01）

- MediaOrganizationService 的手动整理、自动整理、整理导入、撤销及建议替换五条写入路径统一使用事务归属包装。无外层事务时自行提交/回滚/释放；借用外层事务时创建唯一保存点，成功只释放保存点，失败只回滚本次写入并释放保存点，不提交或处置调用方事务。原有未保存草稿保护与失败/结束跟踪清理保留，没有 schema 或 UI 交互变更。
- 新增 OrganizationTransactionBoundaryTests 十例，分别覆盖五条路径的自有/外层事务。注入最终操作记录或任务记录 INSERT 故障，验证作品版本、人员整理状态、历史记录、导入文件/作品及建议证据不遗留，外层此前已保存的库记录保留；解除故障后原请求可重试，外层最终回滚同时撤销成功重试与此前工作。专项 10/10（TestResults/organization-transaction-focused.log）。最终 Core 全量 571/571（organization-transaction-core-full.log，3 分 12 秒），WinUI 构建及确定性全量 414/414（organization-transaction-bus-full.log，1 分 44 秒），无失败或跳过，既有警告保留。
- 本次仅收拢 Data 事务边界。整理通知仍由部分 UI/生命周期包装发布，尚需统一到 Bus 并验证无变化/失败/外层事务不提前发布；整理/导入/撤销涉及其他聚合的完整预期版本、NFO/图片与数据库外层事务边界仍未完成。实际用户库、归档与原始文件未操作，整体方案保持未完成。

### 直接导入保存点、草稿保护与通知（2026-09-30）

- MediaImportService.CommitDirectAsync 拒绝尚未保存的上下文草稿，重新加载干净聚合，保留 Tag/Genre/Rating 共享字典跟踪。自有事务及借用外层事务使用独立保存点；类型/库冲突、路径唯一竞争重试和 SQL 故障只回滚本次操作，不提交外层工作，失败清除跟踪。成功/失败均移除本次 SavedChanges 监听并释放聚合跟踪，避免遗留请求状态。
- Data/Bus 导入结果增加 HasChanges，依据本次成功保存的 EF 实体写入判断，包括核心中的分步保存。已核对该服务直接 SQL 仅为新增库收录伴随的库版本条件更新，其收录实体亦在本次 EF 保存中；不能把该检测推广到任意纯 SQL 服务。Imported/Existing 状态保留原意，重复路径且没有结构修复/关联/资料变化时 HasChanges=false。
- MediaImportBus 根据保存前事务归属及 HasChanges 发布提交后通知；生命周期直接创建媒体移除重复发布。导入会话保留 DeferNotifications 批次合并，但取消 finally 无条件再次发布；已提交的部分导入仍由实际 Bus 发布，取消/失败不会虚构新变化。无新增 UI 交互或布局。
- 初次已有 Data 导入/库/专辑/分类专项 32/32（direct-import-contract-focused.log）、Bus/会话/生命周期 35/35（direct-import-contract-bus-focused.log）。新增 DirectImportWriteContractTests 覆盖未保存草稿不被提交/清除、重复路径无变化、最终收录 SQL 故障自有/外层事务回滚文件/作品/库版本、保留此前工作及同请求重试；DirectImportNotificationTests 覆盖直接/包装一次、重复零次、外层回滚和故障零次。新增相关专项 Core 17/17、Bus 10/10（direct-import-contract-verified.log、direct-import-contract-bus-verified.log）。最终 Core 全量 561/561（direct-import-contract-core-full.log，3 分 2 秒），WinUI 构建及确定性全量 414/414（direct-import-contract-bus-full.log，1 分 45 秒），无失败或跳过，既有警告保留；无 schema 变更，实际用户库/原始文件未操作。
- 直接导入的事务及通知入口已收拢，不代表全部关联目标版本已统一：目标专辑/剧集/季/播放列表/版本等聚合的完整预期版本仍需最终核对；整理导入/提交/撤销通知及事务、NFO 外部文件和正式图片/缓存边界仍待审计。整体方案未完成。


### 元数据提交后通知归属（2026-09-30）

- MetadataStore 暴露内部 HasTransaction；MetadataScraperBus 的手动编辑及提供方应用在保存前记录提交归属，仅自有事务成功提交后发布 MediaContentChangeNotifier。无数据库变更的请求、旧版本及 SQL 故障不发布，外层保存点释放不提前通知。通知在提交后、后续回读/NFO 处理前发生，视图读取或 NFO 警告不会掩盖已提交内容的变化。
- 现有媒体详情、媒体库、海报列表、整理资料编辑及后台刷新协调器移除元数据专属重复发布，保留本页回读、错误/警告、整理证据与建议更新。其他收藏、分类和整理提交的现有发布不删除。MetadataRefreshCoordinator 移除已无职责的通知构造参数与字段，DI 和测试调用同步切换，不保留兼容重载，没有新增 UI 布局、文案或交互。
- 新增 MetadataScraperBusTests 提交通知用例：手动成功一次、无变化和旧请求不通知、提供方 SQL 故障不通知/原预览重试成功一次、空选择不通知、外层保存回滚不通知且资料/版本恢复。协调器测试由模拟 Bus 发布提交事件，验证协调器不再重复发布；界面契约测试仍验证整理 commit/undo 的共享通知，元数据发布职责移至 Bus。初次专项 47/48 的失败来自 ReadUi 合并分部文件，修正该既有测试的来源断言后专项 49/49（metadata-commit-notification-verified.log）。最终 Core 全量 558/558（metadata-commit-notification-core-full.log，3 分 1 秒），WinUI 构建及确定性全量 413/413（metadata-commit-notification-bus-full.log，1 分 48 秒），无失败或跳过，既有警告保留；实际用户库未操作。
- 剩余通知职责为导入、整理/撤销及人员/公司等其他保存入口的最终核对；NFO 外部文件写入与借用事务的边界仍需审计，本次通知归属不证明 NFO 文件可随数据库外层回滚。导入/整理/撤销与图片/缓存的写入契约继续待办，整体方案未完成。


### 播放列表提交后通知归属（2026-09-30）

- PlaylistService 暴露内部 HasTransaction；PlaylistBus 创建、资料修改、删除、添加、解除、重排、清空统一在调用前记录提交归属，只有自有事务成功且结果实际变化才发布 MediaContentChangeNotifier。重复添加、空清空、缺失条目/列表、同位置重排、无变化资料保存和冲突/失败不发布。生命周期创建包装移除重复通知，直接和包装创建均只一次。
- 同位置/边界夹取后顺序不变的重排仍校验原版本，但不暂存改写顺序或递增版本，返回 false 表示没有变化。外层事务仅由最终提交者通知，Bus 不因保存点释放提前发布；无需增加页面控件或 UI 发布。
- 新增 PlaylistCommitNotificationTests 验证完整直接创建/编辑/添加/重排/解除/清空/删除和生命周期创建、无变化/重复/冲突不通知、外层创建和添加回滚不提前通知、SQL 插入故障不通知。Core 增加无变化重排的版本及顺序测试。首次 Core 专项 17/18，新测试误用会被跟踪更新的实体版本；修正为显式保留原版本后进入全量复验。Bus/生命周期/删除专项 5/5（playlist-commit-notification-bus.log）。最终 Core 全量 558/558（playlist-commit-notification-core-full.log，3 分 4 秒），WinUI 构建及确定性全量 412/412（playlist-commit-notification-bus-full.log，1 分 46 秒），无失败或跳过，既有警告保留。无 schema 变更，实际用户库未操作。
- 本轮也核对 MediaCollectionService.CreateAsync/ApplyAssignmentAsync：普通顶层新合集没有库收录写入；创建季使用已有父级预期版本及外层保存点。因此不能将元数据新建专辑的隐式收录缺口套用到这些入口；没有新增从子作品推断库归属的规则。导入/整理/撤销及其他库写入仍待最终审计，MetadataScraperBus、MediaImportBus、MediaOrganizationBus 等通知归属尚未收拢，整体方案未完成。


### 元数据新专辑收录的媒体库版本（2026-09-30）

- 元数据 Data 快照/更新和 Bus 编辑器增加 LibraryRevisions；歌曲资料快照在同一一致读取事务内返回收录库版本。手动保存与联网预览更新均传递原请求版本，不由保存服务补读并替换。现有编辑器 with 草稿保留此字段，没有新增 UI 交互或布局。
- 新专辑草稿保存前校验当前库集合与原快照集合完全一致、每库版本为正且匹配；库/收录被删除时不会悄悄创建未归库专辑。共享歌曲的多库新专辑仍按现有规则要求明确目标，不自动任选一个库。没有归库的歌曲可继续创建未归库专辑；普通资料编辑或移动到已有专辑不制造库版本变化。
- 专辑、歌曲、包含关系及库收录先一起保存，再在同一事务内按预期库版本条件更新并递增一次 Revision、设置 UTC DateLastSaved；匹配失败或 SQLite 写入失败回滚整个操作。外层保存点保留此前工作，失败清理跟踪，原草稿可重试，调用方仍控制最终提交。
- 新增 MetadataAlbumLibraryRevisionTests：缺失/非正/旧库版本、库单独竞争修改但歌曲版本未变、成功只递增一次、普通资料保存不更新库、最终库版本 SQL 故障的自有/外层完整回滚、库/收录删除；Bus 验证 LibraryRevisions 贯穿编辑器、旧请求拒绝及显式重新读取版本后成功创建并收录。初次相关 Core 32/32（metadata-album-library-focused.log）、WinUI 构建及 Bus 41/41（metadata-album-library-bus-focused.log）；最终 Core 全量 557/557（metadata-album-library-core-full.log，3 分 12 秒），WinUI 构建及确定性全量 411/411（metadata-album-library-bus-full.log，1 分 49 秒），包含新增删除边界用例，无失败或跳过，既有警告保留。实际用户库/归档/原始文件未操作，无 schema 变更。
- 元数据新建专辑的库版本缺口已收拢。仍需审计导入、整理、撤销及其他合集创建/库收录的全部写入路径，正式图片与缓存写入、最终提交通知归属；不能由本次契约测试推断所有业务写入都已完成。整体计划未完成。


### 元数据专辑关联与歌曲版本保护（2026-09-30）

- MetadataItemSnapshot/MetadataItemUpdate 以及 Bus MetadataItemEditor 增加 RelatedRevisions。一致读取快照返回歌曲所属专辑版本，专辑快照返回其直接歌曲版本；手动编辑和联网预览应用传递原快照版本，歌曲新目标来自已有候选的 Revision。现有目标选择控件只增加数据传递，不新增布局、资源或交互；重复选择同一实体保留更早的快照版本，不在保存时自动补读版本。
- 保存事务在任何资料或关系变更前校验所属/目标专辑版本；专辑名称变化校验全部直接歌曲版本。标题同步仅发生在专辑名称明确改变时，更新标题变化的歌曲整数 Revision 与 UTC 审计时间；其他资料保存不再重复写入所有歌曲。缺失/非正/旧版本整组拒绝，仍使用已有事务/外层保存点。新建专辑草稿 ID 已存在时拒绝，必须明确选择已有实体；结构化草稿移动也纳入 Album 字段保护，不能因缺少自由文本字段而绕过锁定。
- 新增 MetadataAlbumRevisionTests，覆盖同名独立专辑的移动、两个专辑分别缺失/旧版本、任一歌曲竞争修改、改名后的歌曲版本、改名/草稿移动的 SQL 故障自有/外层整批回滚、草稿不遗留、同请求重试、字段锁定及已存在草稿 ID 拒绝。Bus 用例验证原专辑/候选/歌曲版本贯穿编辑器、旧目标拒绝、正确版本移动及歌曲竞争阻止改名。
- Core 首次相关专项 28/28（metadata-album-revisions-focused.log），添加新用例后 28/28（metadata-album-revisions-verified.log），增加移动故障覆盖后 30/30（metadata-album-revisions-final-focused.log）；WinUI 构建及资料/刷新/整理 Bus 专项 51/51，新增 Bus 回归后 52/52（metadata-album-revisions-bus-verified.log）。最终 Core 全量 552/552（metadata-album-revisions-core-full.log，3 分 16 秒），WinUI 构建及确定性全量 410/410（metadata-album-revisions-bus-full.log，1 分 52 秒），无失败或跳过，最后两个字段/身份边界用例亦通过。没有 schema 变更，实际用户库/归档/原始文件未操作。
- 专辑相关编辑版本缺口已收拢；导入/整理/撤销及资料创建库收录等路径的完整聚合版本审计、图片/缓存写入和最终通知归属继续待办。已确认 MetadataStore → MusicAlbumRules 新建专辑时创建 LibraryMembership，尚未携带库版本，也没有像 LibraryMembershipStore/MediaImportService 那样联动库版本；该项下一阶段补齐。此处不将新旧专辑版本保护推广为所有库收录写入已验证，也不将整体方案标记完成。


### 元数据快照一致读取（2026-09-30）

- GetItemSnapshotAsync 将分段查询的公共资料、人物/公司、分类、评分、来源/锁定、正式图片、版本文件、人员外部身份及数据库来源标识放在同一个读取事务内。没有外层事务时自行创建并提交/释放；已有事务时仅参与，不提交或处置调用方事务。缺失实体及读取异常也释放自有事务，不清除调用方草稿。
- 新增 MetadataSnapshotTransactionTests 四例，检查每条快照 SQL 都使用同一非空事务、缺失实体不遗留事务、第二条 SQL 注入失败后可再次读取、外层先前保存的工作仍可整体回滚。没有使用少量断言声称所有只读接口都已完成一致性审计；GetRefreshContextsAsync 等其他组合查询仍待按实际用途核对。
- Core 快照/保存/分类/资料专项 17/17（TestResults/metadata-snapshot-transaction-core.log）；最终 Core 全量 544/544（metadata-snapshot-transaction-core-full.log，3 分 20 秒），WinUI 构建及确定性全量 409/409（metadata-snapshot-transaction-bus-full.log，1 分 59 秒），无失败或跳过，既有警告保留。无 schema 或 UI 布局变更，实际用户库未操作。
- 审计确认下一项：MetadataItemUpdate 现只有当前作品 ExpectedRevision，专辑目标选择只带 ID，需将新旧专辑及专辑标题同步影响的记录版本贯穿快照/候选/请求，在写事务开始修改前统一校验。现有 MusicAlbumRules 与资料 SQL 更新不能单独证明完整相关聚合并发保护。此项未实现。


### 元数据写入强制版本与事务保存点（2026-09-30）

- 移除 MediaLibraryService 无预期版本的 SetTagsAsync/SetRatingAsync；已有业务入口不调用这两种便捷写入。SetExternalIdsAsync/SetFieldLocksAsync 必须传 ExpectedRevision，拒绝缺失、过期及未保存上下文草稿。媒体资料保存亦移除 MetadataItemUpdate.EnforceConcurrency，不保留绕过版本的重载；生产 Bus 原本启用校验，现直接使用强制契约。
- 三种保存入口支持自有事务及外层保存点；失败回滚本次资料、字典、来源及版本，保留外层先前保存的工作。清理陈旧聚合跟踪时保留干净的 Tag/Genre/Rating 字典，防止分类批次查询回归；失败清空全部跟踪，避免复用回滚对象。测试显式读取准备版本，不在生产保存内部补读新版本掩盖旧请求。
- 新增 MetadataWriteContractTests 覆盖旧版本、非正版本、未保存草稿、来源替换 SQL 故障、自有/外层回滚与重试、资料/标签/评分整批回滚，以及旧公开便捷接口和校验开关移除。初次分类批次查询回归已修复；公司身份测试改为每次新编辑前读取快照，旧请求仍被拒绝。
- 移除校验开关前最终 Core 全量 539/539（TestResults/metadata-write-contract-core-final.log，3 分 2 秒），WinUI 全量 409/409（metadata-write-contract-bus-full.log）。移除后 Core 相关专项 41/41（metadata-required-revision-core.log）、WinUI 构建及 Bus 专项 33/33（metadata-required-revision-bus.log）；最终 Core 全量 540/540（metadata-required-revision-core-full.log，3 分 5 秒）、WinUI 确定性全量 409/409（metadata-required-revision-bus-full.log，1 分 48 秒），无失败或跳过。既有警告保留，无 schema 变更，实际用户库及原始文件未操作。
- 剩余：媒体资料中专辑移动/专辑标题同步等涉及其他聚合的预期版本仍需审计，不能用当前作品版本代替所有相关聚合校验；导入、整理、撤销、图片写入以及最终提交后的通知归属仍需审计。整体方案未完成。


### 删除与解除成员统一显式预览契约（2026-09-30）

- 删除 IMediaLibraryBus.DeleteAsync 及 IMediaCollectionBus.DeleteAsync/DeleteAlbumWithTracksAsync/RemoveItemsAsync，不保留无版本兼容重载。所有业务删除与解除合集成员使用 IMediaLifecycleBus.PreviewDeleteAsync → DeleteAsync(request, preview.Token)。移除 Data 媒体/专辑内部自动生成预览的便捷路径；合集删除/解除逻辑改名为 DeleteStructureCoreAsync/RemoveMembershipsCoreAsync，仅由通过 token 校验的 MediaDeletionService 调用，并拒绝无事务调用。测试辅助函数位于测试 Infrastructure，仅用于显式准备预览测试请求，不进入生产服务。
- 预览在一致读取事务内构建；指纹新增包含祖先、横向作品关联/花絮双方及引用被删除作品的播放列表版本。确认期间即使被删作品版本不变，其他受影响聚合版本改变也拒绝旧 token。保存时重新构建计划并核对 token；当前成员关系不再满足原范围时返回 MediaDeletionChangedException，Bus 使用已有范围变化错误，不重新预览掩盖冲突。
- 删除支持外层保存点，整批失败回滚本次解除/删除与版本，保留外层此前保存的工作、清除失败跟踪；原预览可在未改变范围时重试。生命周期 Bus 仅在自有事务提交成功后通知，外层事务仍由调用方负责最终提交和通知。原 UI 删除协调器已使用新契约，无新增界面或交互。
- 初次 Core 删除/合集/专辑/文件/关联专项 92/92（TestResults/deletion-contract-focused.log）、WinUI/Bus 相关 10/10（deletion-contract-build.log）；新增 Core 契约专项 22/22（deletion-contract-verified.log）。新测试覆盖父级/关联视频/引用播放列表竞争、内部无事务调用拒绝、外层整批故障回滚/重试及旧公开接口移除；新增 Bus 用例覆盖解除后的旧 token 拒绝、外层回滚不通知、自有解除和记录删除各通知一次。
- 最终 Core 全量 535/535（deletion-contract-core-full.log，2 分 54 秒），WinUI 构建及确定性 UI/Bus 全量 409/409（deletion-contract-bus-full.log，1 分 45 秒），无失败或跳过，既有警告保留。无 schema 变更，实际用户库/归档/图片及原始文件未操作；未运行桌面交互/压力基准。
- 删除/解除入口缺口已收拢。剩余为全写入最终审计：发现 MediaLibraryService.SetTagsAsync/SetRatingAsync 是无预期版本的 Data 便捷写入（当前无 Bus 调用，标签仅一处测试调用）；需移除或统一到正式资料保存契约。资料更新、导入、整理、撤销及缓存/图片写入仍需逐项确认保护与事务归属，不能仅凭全量测试将完整计划标记完成。

接口切换：记录/专辑及合集结构删除分别使用 MediaDeletionOperation.LibraryRecords/CollectionStructure；解除合集成员使用 CollectionMembership + OwnerId；客户端保留用户确认的预览 token，不在保存时生成新 token。

### 子合集创建的父级预期版本（2026-09-30）

- MediaCollectionService/IMediaCollectionBus/IMediaLifecycleBus 的创建契约增加 expectedParentRevision；创建季必须提供正整数且等于事务内读取的剧集版本，缺失/过期拒绝；顶层新实体无父级并拒绝多余父级版本，不自动补读版本来通过请求。沿用原季编号规则、单一包含关系和保存点事务。MediaCollectionDetail 在 Data/Bus 新增 Revision 并同步映射，原创建季入口传打开详情时的 series.Revision，没有新增 UI 控件、布局或流程。
- 创建通知移到 MediaCollectionBus：仅自有事务成功返回后发布；生命周期包装不重复发布，外层事务由调用方负责最终提交与通知。并发错误映射为 MediaRelationConflictException；失败不发布。此前直接调用创建 Bus 没有通知的缺口也收拢至同一保存逻辑。
- 新增 Core 用例覆盖缺失版本、同一父级竞争创建拒绝旧请求、详情版本投影、自有/外层事务在插入包含关系时 SQLite 故障的完整回滚、保留外层工作和同草稿重试。Bus 验证直接调用与生命周期调用各只通知一次、旧版本不通知、外层创建回滚不提前通知及父级版本恢复。既有测试创建请求显式准备版本；首轮旧断言 lambda 的 await 编译错误已修复，日志保留。
- 专项 Core 27/27（TestResults/collection-parent-revision-verified.log）、WinUI 合集/生命周期专项 18/18（collection-parent-revision-build.log）。加强数据库故障用例并新增 Bus 回归后，最终 Core 全量 530/530（collection-parent-revision-core-full.log，4 分 3 秒），WinUI 构建及确定性 UI/Bus 全量 408/408（collection-parent-revision-bus-full.log，2 分 14 秒），无失败或跳过。既有警告保留，没有 schema 变更；未操作实际用户库/图片/原始媒体，未运行桌面交互或压力基准。
- 仍待收拢合集删除/解除成员及直接删除便捷入口：现有业务删除协调器已经使用显式预览 token，但部分 Data/Bus 便捷路径仍允许无请求版本或内部自动生成预览。后续应统一到显式删除预览校验并审计其余写入，不保留绕过契约的编辑入口。整体计划未完成。

### 媒体类型转换的预期版本与关系清理（2026-09-30）

- ReclassifyAsync 的 Data/Bus 接口强制携带预期版本集合，取消无版本保存入口。只读快照使用一个递归 SQL 读取选择作品、包含祖先、横向作品关联及花絮双方的版本；保存在同一事务修改前检查完整集合，缺失或旧版本整批拒绝。相同类型的无变更请求也校验版本，合法无变更不写入或通知。类型变更条件更新 ItemKind/Revision、递增整数版本并写 UTC 审计时间，不再出现无父级/无横向关联作品转换后版本不变的问题。
- 转换保持现有作品 GUID、人员、文件、版本、播放状态及列表关联。现有包含解除和横向无效关系修剪继续在同一事务；补齐转换后失效的花絮归属清理，并更新双方版本。外层事务建立保存点，异常回滚本次类型/关系/版本，保留外层先前写入并清除失败跟踪。Bus 将并发异常映射为 MediaRelationConflictException，自有事务实际改变时才通知；外层事务仍由调用方提交并通知。
- 原分类对话框在开启前读取版本快照，确认时传递该快照，不在保存时自动补读。没有新增界面交互、资源或布局。旧测试请求改为显式准备快照；新增 Core 用例覆盖每个端点/祖先旧版本与缺失版本、无变更、实际竞争编辑、横向关联修剪、注入第二项失败后的自有/外层回滚及重试；Bus 用例验证冲突映射、无变更不通知和外层回滚不提前通知。
- 专项 Core 16/16（TestResults/reclassification-revision-verified.log）、WinUI 分类专项 7/7（reclassification-revision-build.log）；进一步添加条件版本更新和 Bus 回归后，最终 Core 全量 527/527（reclassification-revision-core-full.log，3 分），WinUI 构建及确定性 UI/Bus 全量 407/407（reclassification-revision-bus-full.log，1 分 48 秒），无失败或跳过，既有警告保留。未改 schema、未操作实际用户库、未做桌面交互或压力基准。
- 待办仍为合集删除/解除成员/创建子合集的预期版本，以及其余写入和通知归属审计；发现 MediaLibraryService 的直接删除便捷路径在内部自动生成删除预览，后续需收拢到显式预览契约。整体计划未完成。

### 合集批量关联预期版本与保存点（2026-09-30）

- MediaCollectionAssignment 的 Data/Bus 契约新增 ExpectedRevisions，保存前在同一事务读取作品、新旧父级及祖先版本；移动季还包含其直接单集。缺失或过期版本整批拒绝，不保留自动补读最新版本的保存兼容路径。只读快照接口与合集卡片 Revision 用于既有选择流程；候选目标与来源快照合并时保留较早版本，不覆盖旧请求。
- 合集事务支持外层保存点，失败回滚本次新合集/季、成员关系及版本，保留外层先前已保存的工作并清除失败跟踪。Bus 将并发异常转换为 MediaRelationConflictException；批量关联自有事务完成后发布通知，生命周期包装不重复发布；外层事务由调用方负责最终提交及通知。其他合集写入口及其他 Bus 通知仍待审计，不能推广为全部写入已经一致。
- 修正原 Revision 映射误落到 Detail 导致的编译错误，Revision 正确进入两种卡片查询及 Bus Summary。既有页面只传版本，没有新增布局、控件或交互。新增 Core 测试验证每个来源/新旧父级缺失与过期版本、单个作品实际修改后的整批拒绝、季内单集竞争、同名合集独立、草稿创建后失败的自有/外层事务回滚及重试；Bus 测试验证版本投影、生命周期仅通知一次、冲突不通知及外层回滚不提前通知。
- Core 专项 30/30（TestResults/collection-revision-contract-verified.log）。WinUI 首次构建发现测试快照辅助函数缺少取消参数，修正后专项 19/20，唯一失败为旧测试请求遗漏目标合集版本；补齐测试请求后全量通过。最终 Core 524/524（collection-revision-contract-core-full.log，3 分 5 秒），WinUI 构建及确定性 UI/Bus 406/406（collection-revision-contract-bus-full.log，1 分 45 秒），无失败或跳过；之前失败日志保留。未变更 schema、实际用户库或原始媒体，未运行桌面交互/压力基准。
- 当前确认待办：合集 DeleteAsync/RemoveItemsAsync 与创建子合集的预期版本契约；直接媒体类型转换 ReclassifyAsync 的请求 DTO 也没有预期版本，需补齐；导入/整理/撤销的事务与保护路径继续最终审计。整体目标仍未完成。

### 播放列表关联增删统一预期版本（2026-09-30）

- 继续当前 Data/Bus 范围：PlaylistService 与 IPlaylistBus 的新增、批量新增、解除、批量解除、清空及直接删除接口改为强制携带 expectedRevision，不保留无版本兼容重载。已有标题编辑和重排继续使用同一并发规则；有主聚合的空输入和重复输入也先校验实际持久版本，再返回无变更。清空已空列表不递增版本；关联不存在的幂等解除/删除不删除其他记录。
- 保存前拒绝未保存上下文编辑，版本校验后刷新干净的已跟踪播放列表实体，避免以陈旧跟踪版本拒绝新的合法请求或误写旧资料。所有调用用同一事务，已有外层事务时建立独立保存点；失败回滚本次条目、顺序及版本，保留外层此前已写入的其他工作并清除失败跟踪。原删除预览在事务内先复核版本指纹，再把该预期版本传给清空/解除接口。
- 批量添加结果返回提交后的 Revision，既有分批导入下一批沿用这个版本，不另读最新版本来掩盖中途的外部修改。现有播放器/媒体库/主窗口的调用只传已有选择项版本，页面批次调用接收返回版本；没有新增控件、布局、资源或交互入口。Bus 将新增路径并发异常转换为已有 PlaylistConflictException。
- 初次 Data/删除/约束专项 26/26（TestResults/playlist-revision-contract-focused.log）。首次 WinUI 构建发现音频播放器调用遗漏新参数，已补齐选择项版本，日志 playlist-revision-contract-build.log 保留。新增 Core 用例覆盖全部写入口的旧请求拒绝、空输入和重复输入版本行为、外层/独立事务失败回滚与重试；最终 Core 全量 520/520（TestResults/playlist-revision-contract-core-full.log，2 分 57 秒），WinUI 构建及确定性 UI/Bus 全量 405/405（playlist-revision-contract-bus-full.log，1 分 41 秒），无失败或跳过；现有警告保留。没有 schema 字段变更，未操作实际用户库。
- 关键待办仍为 MediaCollectionAssignment 批量包含修改的完整预期版本契约，以及其他编辑写入口的最终逐项核对。界面与联网提供方接入按用户最新范围暂缓，严格性能验收为可选优化，不能把它们混入数据库架构完成声明。

### 人物参与角色键的数据库一致性约束（2026-09-30）

- 继续数据库审计发现：ItemPeople 唯一索引依赖可写 RoleNameKey；虽正常 EF 保存会生成规范化键，直接 SQL 可伪造该键。新增 CreditRoleNormalization 增量迁移，数据库 INSERT/UPDATE 校验角色键必须与 RoleName 的 trim/NFC/大小写规范化结果一致，并校验角色/署名长度。规范化沿用现有 C# 规则，不改变职务枚举、实体 ID 或人员关系；空角色仍规范化为空键。koukei_role_key 确定性函数沿用应用连接注册基础设施，迁移、备份验证与 schema 自检同样注册；外部工具直接修改关联需提供相同函数，缺失时写入失败而非绕过校验。
- 人物编辑器职务交换原用伪造键暂存。现事务内将暂存角色原文与规范化键一起更新，再恢复最终值，保持参与记录 ID；EF 原值同步到暂存值以避免交换时生成循环依赖。首轮专项 30/31，唯一失败为这个 EF 原值循环，日志 credit-role-constraint-focused.log 保留；修正后专项 34/34（credit-role-constraint-verified.log，11 秒），包含原交换回归以及新增直接 SQL/Unicode 等价重复、署名不绕过重复、注入失败回滚和重试。
- 迁移先检查历史角色键，非法值中止且保持原值/历史，不自行重写或合并。schema 自检检查触发器完整定义及已有不一致角色键，缺表/缺列继续返回 schema 错误，缺失或同名错误触发器无法冒充正确约束。测试验证人工修正隔离测试库后升级成功、模型无待迁移差异。
- 最终 Core 全量 517/517（TestResults/credit-role-constraint-core-full.log，3 分 3 秒）；WinUI 构建及确定性 UI/Bus 全量 405/405（credit-role-constraint-bus-full.log，1 分 44 秒），无失败或跳过。已有分析器警告保留；未运行桌面交互或压力基准。实际用户库、归档和原文件未操作，已有修改保留。
- 继续契约审计发现 MediaCollectionAssignment 批量包含修改缺少预期版本，播放列表部分关联增删接口也需继续统一。已在架构验收矩阵列为尚未完成的 Data/Bus 契约，不能以暂缓 UI 或已有 Revision 字段免除；本轮没有将整体计划标记完成。

### 来源身份键数据库防护与资料保存规范化（2026-09-30）

- 继续数据库范围审计：人物/公司的来源唯一键此前依赖调用方规范化，直接资料保存可写入大小写/空格变体。CreditMetadataStore 现在在准备图片和数据库事务前校验并规范化 ProviderKey、ResourceType 和 ExternalId；键与类型转小写，外部 ID 保留大小写。非法空值/长度拒绝，不留下部分资料。已有限定媒体 ID 与相同 ID 的无类型重复输入一起出现时，MetadataStore 保留该 ID 的明确类型；不同 ID 不继承另一项的类型。
- 新增 SourceIdentityInvariants 增量迁移，为媒体及人物/公司来源身份安装 INSERT/UPDATE 防护，数据库拒绝空、超长、首尾空格来源键/ID以及 ASCII 大写提供方键；人物/公司资源类型同样校验。媒体未知资源类型继续允许 NULL，并沿用上一迁移的类型防护。迁移先检查已有值，异常中止并回滚，不修剪、猜测、重新绑定或自动合并历史身份。自检比对完整触发器定义，缺失与同名错误定义均拒绝。没有新增实体字段，模型与快照仍一致。
- Core 全量 514/514（TestResults/source-identity-invariants-core-full.log，2 分 44 秒）；WinUI 构建及确定性 UI/Bus 全量 405/405（source-identity-invariants-bus-full.log，1 分 38 秒），无失败或跳过。先前身份/迁移/资料专项 16/16（source-identity-invariants-focused.log），随后新增四项边界由上述全量覆盖：重复资料更新保留唯一身份、非法直写拒绝、两种来源表迁移遇到异常保留原值和历史、人工修正测试数据后可迁移、触发器损坏自检及无模型差异。既有警告保留。
- 本轮不新增交互，不发网络请求，也不操作实际用户数据库、归档或媒体；所有失败注入与迁移修复只针对隔离测试库。计划目标保持，不能把数据库范围的绿灯当作历史所有界面和提供方业务都完成。

### 花絮关联写入版本与事务边界（2026-09-30）

- 架构继续审计发现 IMediaLibraryBus 的花絮写入仍无预期版本。现直接修改 Data/Bus 契约：修改、重新归属及解除要求涉及视频、当前所属和原所属作品的 ExpectedRevisions，不提供省略版本的兼容重载。过期或缺失版本拒绝；不存在实体、非法类型、自引用、负顺序和未知关系类型拒绝，不以截成零的方式修正非法输入。当前没有 UI 调用这些便捷写入接口，本轮未改页面交互。
- 保存前拒绝上下文未保存编辑并保留草稿；干净上下文清除旧跟踪，事务内读取关系及真实作品版本。EF 条件更新和现有关系聚合版本联动一起提交；已有外层事务时使用独立保存点，失败撤回本次关系和版本，不撤回此前已提交到外层事务的其他编辑，并清除失败跟踪以便重试。相同关系无变更时不保存、不递增版本。
- Bus 将数据库并发冲突映射为现有 MediaRelationConflictException。仅本接口拥有事务且实际变更成功提交后通知；取消、冲突、失败、重复保存、无关联解除及外层未提交事务不发布成功通知，外层最终提交和通知仍由调用方负责。
- 新增确定性测试覆盖旧请求保留赢家、遗漏旧所属作品版本、已删除实体、无变更、负顺序、未保存草稿保护、注入写入失败后的关系/版本回滚、外层保存点保留其他作品、故障解除重试及 Bus 通知边界。最终 Core 全量 510/510（TestResults/related-video-contract-core-full.log，2 分 31 秒），WinUI 构建及确定性 UI/Bus 全量 405/405（related-video-contract-bus-full.log，1 分 36 秒），无失败或跳过；初次受影响专项 6/6（related-video-contract-focused.log）。现有编译警告保留，未运行桌面交互或规模性能基准。无 schema 或模型字段变化，没有操作实际用户库或归档。

### 限定数据库范围：来源身份补齐与架构验收（2026-09-30）

- 按用户“暂时不用考虑交互，只要把数据库架构完成就行了”的要求，当前范围为 schema、Data 事务服务及数据契约，不增加界面。已完成数据库架构验收矩阵 design/database-architecture-acceptance.md，并更新当前关系图；以矩阵区分架构能力、业务接入与尚未实测项，不将此前桌面未验收记录当作数据库字段缺口。
- MediaMetadataExternalIds 新增可空 ResourceType，建立 ProviderKey/ResourceType/ExternalId 非唯一反查索引；同一限定来源允许多个独立本地作品，电影和剧集的同号来源不会混淆。保留每作品每提供方一个绑定槽、历史 GUID、关系及 Revision，未知旧资源类型为 NULL，不从本地类型猜测或自动合并。增量迁移与模型快照一致；数据库触发器拒绝空、过长、未修剪及 ASCII 大写资源类型，自检比较完整触发器定义。
- Data 资料快照、组织快照、Bus 编辑/详情/组织 DTO 传递资源类型。省略类型且外部 ID 未变时保留已有类型；更换 ID 不沿用旧类型。同一提供方的不同明确类型拒绝而不任意选择；保存冲突不改变原资料。旧联网提供方字符串 ID 字典仍可能无类型，完整提供方及 NFO 接入留待业务阶段，不声称所有来源已自动生成限定身份。
- 最新 Core 全量 506/506（TestResults/qualified-media-core-full.log，2 分 27 秒）；WinUI 构建及确定性 UI/Bus 全量 404/404（qualified-media-bus-full.log，1 分 35 秒），无失败或跳过。迁移及新身份/约束专项 14/14（qualified-media-schema-final.log，7 秒）。新增证据覆盖同来源多个本地作品、同号不同资源、快照与详情传递、类型保留/变更、歧义拒绝、非法直接 SQL、旧库增量升级保留身份和版本、schema 自检及模型无待迁移差异。现有编译分析器警告保留；未运行桌面交互或规模基准。
- 本轮没有操作实际用户数据库、资产或归档，不再次删除旧库。用户库启动时按现有重建基线后的增量迁移规则升级；历史旧结构仍必须走明确归档/重建流程。原始媒体及工作区已有修改保留。

### 数据库架构优先及底层不变量补齐（2026-09-30）

- 用户最新要求：暂不考虑交互，只完成数据库架构。本轮尚未交付的文件检查按钮、结果区域、资源文本、UI 模型方法及 Bus 文件探测入口已撤回；前轮已完成的手动目录扫描保留。后续不以系统主题、键盘、桌面操作或严格性能基准作为数据库架构完成的门槛；其历史未验收项不等同于 schema 缺口。
- 新增 Data 层 FileAvailabilityStore：先读取事务一致的所选根及其嵌套根、全部登记文件的坐标/内容修订/原状态；外部观察不持有数据库事务，提交时复核完整根集合和文件集合，拒绝改址、移动、新文件、新根或人工排除等过期快照。每个文件必须有唯一观察；无法确认以空观察表示并保持状态，Excluded 始终不恢复。单一事务仅更新 Availability/MissingSince，重复缺失保持首次时间；不改变作品 Revision、内容修订、版本、分段及附件。已实现的是数据库提交契约，不是文件系统探测或 UI 交互。
- 补齐 MediaRelatedVideo 关系所属聚合版本：新增、修改、重新归属和解除时，同步更新视频、当前所属作品及旧所属作品的 Revision。现有包含树和其他横向关系已有版本联动；此修正补上花絮特例。
- 新增 AggregateStorageInvariants 增量迁移及数据库触发器，拒绝非正媒体/媒体库/播放列表版本、负资料版本和负播放列表顺序。空人物/公司资料壳仍允许版本 0，保持既有身份绑定及首次资料编辑语义。迁移先校验已有值，遇到不合法记录中止并回滚，不静默重排或重置版本。播放列表排序改用不重叠正数暂存区间，仍保留唯一顺序约束和整批事务，不借助负值。schema 自检比对触发器完整定义及实际非法值，缺表/缺列继续返回结构错误而非中断自检。
- Core 全量 502/502（TestResults/architecture-core-full.log，3 分 10 秒）；WinUI 构建及原有确定性 Bus/模型回归 403/403（architecture-bus-full.log，1 分 51 秒），没有运行新的桌面交互用例。之后仅增加迁移回滚/触发器损坏测试，schema/状态/完整性专项 31/31（architecture-schema-final.log，11 秒）；不把补验说成全量 504 已运行。初次两项新增失败分别是空资料壳允许版本 0 的既有语义、自检读取缺 Revision 列的残缺表，已按实际契约修正，日志 architecture-invariants-core.log 保留。既有编译警告未扩大成环境阻塞。
- 更新 design/database-entity-relationships.md，替换旧父级外键、关联复合主键及旧文件/图片图为当前权威模型。当时架构审计尚缺媒体来源显式 ResourceType 及整体验收矩阵，现已由顶部后续记录补齐；此段保留该阶段的范围。本轮没有操作实际用户数据库或归档，模型仍无字段变更，迁移为新增数据库级约束。


### 已保存目录手动重扫 → 现有导入预览（2026-09-30）

- 用户明确选择恢复目录发现，并将新文件交给现有导入流程。设置 → 媒体文件位置新增“扫描新文件”，只对已保存且未改址的所选目录启用；关闭位置对话框后将目录加入现有无模式导入工作区。点击下一步后扫描，递归开关、预览、保存/取消、分类与身份选择沿用原流程，不直接创建或合并作品。没有恢复启动自动扫描或实时监控。
- 目录枚举及 Jellyfin .ignore 匹配从 UI 移入 Bus；新增只读 IFolderScanBus，正常目录导入与重扫共用枚举。新文件模式每 60 条通过 Data 精确路径查询剔除全部已登记物理文件，包括排除、附件及未归作品的记录；不改文件可用性、技术事实、人员或作品版本。IO/权限问题进入原有来源错误/重试；请求取消通过异步流及现有管道传递。文件更换/缺失恢复属于后续独立检测，不把只读发现当作已实现。
- 扫描模式写入两套现有来源草稿表示并参与恢复/继续；同一目录再次扫描复用来源草稿、重置扫描状态，不丢现有导入队列。新文字提供中英文，扫描按钮具备可访问名称和 Tooltip；复用原生按钮、对话框与现有主题/间距，不新增视觉 token。已改路径的草稿需先保存，以免扫描未保存的位置。
- WinUI 构建及专项 34/34（TestResults/folder-scan-focused.log）；完整 Core 494/494（folder-scan-core-full.log，2 分 57 秒），确定性 UI/Bus 403/403（folder-scan-ui-full.log，1 分 57 秒）。新回归覆盖跨 60 条批次、递归、忽略、不存在目录、取消、无写入/通知、已登记及排除文件跳过、同名新文件分别进入原导入事务、再次扫描与草稿恢复。迁移/schema 和实际用户数据未变。
- Light/Dark 真桌面 2/2（folder-scan-desktop.log，25 秒）：从已保存目录进入导入工作区，扫描两条实际 AVI，在确认前作品数不变，确认后创建两个独立作品；已有作品 ID、名称、简介和 Revision 不变。480 宽度及原生 Enter 键触发补验 2/2（TestResults/folder-scan-desktop-narrow.log，24 秒），扫描按钮可见且位于主窗口范围内，键盘启动后同样完成真实预览及确认导入；补验前最后一次构建/专项 26/26（folder-scan-final-build.log）。这不是完整焦点遍历或主题视觉截图验收。尚未完成系统高对比度、文字放大、重定位后的完整重扫、其他文件状态/版本编辑及更多媒体类型入口。当前仅发现现有导入器支持的音频/视频文件，不宣称恢复了所有托管源功能。


更新：2026-09-30。关键重整已接入并完成用户确认的实际旧库归档与重建；完整方案的剩余优化见下方“剩余项目”。本文保留历史阶段记录，以本节最新结果为准。

## 已实现

### 多分段文件信息刷新事务化（2026-09-30）

- MediaFileBus.RefreshFileFactsAsync 原来逐个调用 CompleteProbeAsync，各文件分别提交，后一个失败时前一个已保存；并按作品 ID 拒绝重复，不能一次刷新同一作品的多个物理分段。现改为在同一事务中先校验所有文件及作品归属，再应用整批探测结果；重复物理文件拒绝，同一作品的不同文件允许。空批次不通知，未提交编辑拒绝；成功自有事务提交后发布既有媒体内容通知，失败不通知。
- 外层事务通过独立保存点隔离这次刷新，保留外层已有写入，不提前发布“已提交”通知。完成外层提交及其通知仍由外层调用者负责。网络/探测仍在既有 UI 探测阶段完成，事务只接受已经生成的 DTO；未改 schema、公用接口签名或 UI 布局，也未增加性能压力门槛。
- 新增四个 Bus 集成用例，覆盖无外层/有外层事务下的归属验证失败和第二个文件 SQLite 更新失败；再次查询验证文件大小、作品 Revision 及流记录没有部分更新，外层原有公司写入保持。故障移除后同一作品两分段统一更新，手动标题/简介、人员 CreditId/作品署名及锁定、分段顺序/ID、字幕关联 ID 和版本续播位置保持；外层再回滚时全部文件更新和外层写入一并撤销。另验证重复物理文件请求拒绝且不通知。
- 事务化阶段 WinUI 构建及文件/版本专项 13/13（TestResults/file-facts-build-final.log），确定性 UI/Bus 全量 399/399（file-facts-ui-full.log，1 分 43 秒），无失败或跳过。随后检查发现 CompleteProbeAsync 会在纯文件事实刷新时重置作品识别/整理状态；现仅在新作品或提供语义资料时设置识别状态，并保留已有 UserResolved 整理选择。Core 探测/文件查询/原始署名快照专项 43/43（file-facts-status-core.log），WinUI 文件/版本专项 13/13（file-facts-status-ui.log）通过，新增断言同时保留已识别及待识别作品状态、手动整理状态。
- 实际桌面从有声书媒体库选择条目并执行“重新读取文件信息”：真实 WAV 的旧 FileSize=1 更新为真实字节数，LastProbeAt 设置；新的作用域验证手动作者 CreditId/署名/职务、简介、锁定、版本分段及附件保持，再执行原完整分段/附件/续播/片尾及明确文件打开回归。事务化阶段该流程 1/1（file-facts-desktop.log，40 秒）；整理状态保护后的最终结果另行记录。所有文件和数据库为测试临时数据。这里只验证手动重新读取文件事实的业务链，不将它当成尚无服务/入口的目录重新扫描已实现。
- 整理状态保护后的最终结果：Core 全量 494/494（file-facts-core-full.log，3 分 1 秒），确定性 UI/Bus 全量 399/399（file-facts-status-ui-full.log，1 分 50 秒），真实桌面 1/1（file-facts-status-desktop.log，40 秒），无失败或跳过。新增桌面断言确认既有待识别状态及 UserResolved 整理状态均保留，同时实际完成文件事实读取、手动作者/简介保护、分段附件、播放/续播/EOF 和明确文件打开回归。最后仅添加外层事务通知归属的代码注释，没有新的行为变更；既有分析器警告保留，未操作实际用户目录，也未验证目录自动扫描或其他未覆盖主题/缩放。

### 有声书双分段真实播放、附件与列表续播修复（2026-09-30）

- 新增 AudioVersionPlaybackSmokeTests，隔离生成三个真实 30 秒静音 PCM WAV、默认双分段版本和独立备用录音。由有声书媒体库原生卡片播放命令启动真实音频引擎，验证进度推进至六秒、下一分段、关闭后的进度、再次播放时第二分段的新播放记录及续播进度；再由上一分段命令回到第一分段，原生进度条跳至第 29 秒并等待实际 EOF 自动进入第二分段。备用版本始终没有播放状态，不误写其他版本。
- 用例发现列表未重新加载时仍携带第一分段路径，再次播放按旧路径启动，忽略刚保存的第二分段续播。PlaybackCoordinator.HydrateQueueEntryAsync 现在在未明确传入 VersionPartId 的入口读取已解析版本的最新分段进度；明确点击分段仍按指定 ID 播放，不切换版本。续播导致文件变化时，重新选择该文件自己的附件，不沿用旧列表文件的附件覆盖。
- 三个物理音频文件分别关联不同名称（不与 WAV 同名）的 LRC 文本，通过完整音频播放页验证第一分段内容及续播第二分段内容，之后返回媒体库继续操作。避免附件自动同名探测掩盖关系错误；仍以实际播放次数、分段 ID 和进度为激活证据，不只看残留 UI 时钟。
- 同时修正主页“打开文件”的已登记文件映射，携带现有文件、分段及版本 ID；未绑定作品身份的原始路径请求不跟随其他分段续播。这样明确文件选择与作品级续播区分，保留现有名称和附件映射，不引入双写或 Data 类型。该边界在最终真实桌面用例中经系统文件选择器验证。
- 修复后基础有声书真实桌面 1/1（TestResults/audio-version-desktop-fixed.log，26 秒），最终含附件用例 1/1（audio-transcript-desktop-verified.log，27 秒）；电影真实版本/明确分段/EOF 回归通过，见 audio-video-parts-desktop.log 中另一用例（该合并轮有声书当时因页面定位失败，整体为 1 通过/1 失败）。WinUI 构建及版本展开/投影相关 6/6（audio-transcript-build-ready.log）。未改 Data/schema、布局、主题、资源文字或实际用户资料，静音测试不产生可听测试声音。
- 初始键盘触发未启动音频，改用原生卡片播放命令；后续排除 UI 残留进度，新的播放记录暴露实际列表续播缺陷（audio-version-desktop-activation.log）。扩展附件测试曾等待不出现在 UI Automation 树中的 Page 根节点，诊断树已显示真实文本；改为定位原生 LyricsList 和返回按钮后通过。相关失败日志保留，不将键盘或页面根定位失败混同于音频解码失败。此证据限于当前桌面环境、有声书默认双分段和未播放的备用版本，未证明所有音频类型、备用音频版本选择、所有主题/缩放或完整文件编辑操作都已完成。
- 最终含主页系统文件选择器的完整有声书用例 1/1（audio-file-open-desktop-verified.log，35 秒）：已有第二分段续播时明确打开第一 WAV，新播放记录指向第一分段且实际进度推进，备用版本仍无状态。首轮主页导航误用 Invoke 而导航项支持 SelectionItem，改用现有 SelectNavigationItem 辅助方法后通过（失败日志 audio-file-open-desktop.log 保留）。最终 WinUI 构建/版本专项 6/6（audio-file-open-build-final.log）；生产修复后的确定性 UI/Bus 全量 395/395（audio-file-open-ui-full.log，1 分 38 秒），无失败或跳过。Data 未变，本轮未重复 Core 全量，既有警告保留；最后仅测试导航调用修正，不引入新生产修改。

### 人物/公司图片失败原子性与提交后通知（2026-09-30）

- 新增真实 MetadataImageStore→CreditMetadataBus→SQLite 集成回归，覆盖第一张图片已发布后第二张图片格式无效、第二张图片内容寻址目标被测试目录占用，以及数据库更新触发器拒绝提交。每种情况均以新的服务作用域检查既有公司简介、外链、身份、图片路径及关联 ID、字段来源/锁定、资料 Revision 全部不变；原图与原资产字节保持，临时文件清除，已发布但未引用的新文件保留供重试/宽限期回收。移除故障后同一草稿保存成功，Revision 恰加一，Logo/背景共享新资产，旧资产文件不立即删除。
- CreditMetadataBus 在手动保存及提供方预览应用事务成功返回后发布既有 MediaContentChangeNotifier；MediaCreditsView 移除原来仅 UI 保存成功后发布的重复通知。失败不通知，重试成功恰通知一次，提供方预览篡改/过期失败不增加通知版本。这样直接 Bus 调用也能通知相关页面，无需依赖详情控件。未改主题、布局、文字、Data/schema 或实际用户资料。
- WinUI 构建及资料/详情契约相关 14/14（TestResults/credit-assets-notifications.log）。此前真实资产失败六例通过（credit-assets-failure-verified.log）；首次占用目录用例按 IOException 断言，但 Windows 在读取占用目标时实际返回 UnauthorizedAccessException，修正精确异常断言后通过，失败日志 credit-assets-failure-final.log 保留。此证据不代表所有网络下载、进程中断、宽限期回收及系统主题场景全部验收。
- 通知移到提交后会在编辑对话框关闭完成前刷新页面。首次桌面测试过早重开尚禁用的编辑按钮，两个明暗用例在该处失败（credit-notifications-desktop.log）；测试现在等待关闭后编辑按钮恢复启用，不修改生产关闭行为或跳过保存断言。最终 WinUI 构建/相关确定性 14/14（credit-notifications-build-final.log），Light/Dark 真实桌面 2/2（credit-notifications-desktop-verified.log，45 秒），公司图片/简介/外链保存、人物编辑、搜索、简介展开、分页滚动及作品返回焦点回归通过。无 Data/schema 变更，本轮未重复 Core 或 UI 全量，历史全量仍限于各自当时证据。

### 公司外链/本地图片编辑与图片操作可访问名称（2026-09-30）

- CreditMetadataDialogs 为外链、肖像/Logo、背景字段及各自选择/清除命令添加稳定 AutomationId；图片命令的可访问名称及 Tooltip 由既有本地化字段名称和操作名称组成，区分“公司标识”“背景图”（人物继续使用肖像名称）。没有新增主题 token、颜色、几何或资源文字，原生控件、绑定、文件选择器与对话框布局保持。
- 扩展实际公司编辑用例，保存有名称的 HTTPS 外链，通过系统文件选择器两次选择临时 PNG，分别用于 Logo 和背景。新的 Bus 作用域验证外链值及手动来源、持久 Assets 路径、原图字节、Logo/背景复用同一资产；随后从共享编辑器清空 Logo 并保存，资料 Revision=2，背景、外链及背景资产文件仍在，唯一剩余公司图片关联有有效资产外键。
- Light/Dark 真实桌面 2/2（TestResults/company-images-desktop.log，45 秒），仍覆盖公司简介取消/保存/展开、作品搜索返回焦点及原人物 75 作品分页/水平位置回归。WinUI 构建与资料专项 5/5（company-images-build-verified.log）。图片为应用原始 PNG 的临时副本，品牌原文件未修改，用户资料目录未操作；外链没有被打开或发起网络请求。
- 最初测试构建缺少 EF 扩展命名空间，补齐后通过；未改 Data/schema。此证据限于本地选择、保存、共享资产解除一处引用及上述明暗流程，不代表联网图片下载、七天回收、所有主题/文字缩放或外部浏览器启动已验收。
- 最终确定性 UI/Bus 全量 392/392（TestResults/company-images-ui-full.log，1 分 39 秒），无失败或跳过；现有分析器警告保留。Data 未变，本轮未重复 Core 全量。

### 公司简介编辑桌面验收与扫描入口审计（2026-09-30）

- 扩展原人物/公司详情桌面用例，明确绑定本地 Studio ID：编辑公司简介后取消，新的 Bus 作用域读取仍为空简介、资料 Revision=0；再次编辑保存八行简介后，页面刷新、资料 Revision=1、身份名称保持，Overview 字段标记为手动来源。
- 展开公司简介后从搜索出的作品进入媒体再返回，验证展开状态、搜索、作品焦点及来源电影分类恢复；随后继续原人物简介编辑、75 作品分页、横向滚动和返回焦点回归。Light/Dark 真实桌面 2/2（TestResults/company-metadata-desktop-verified.log，34 秒）；WinUI 构建和资料相关确定性测试 5/5（company-metadata-build-verified.log）。本轮只改测试，实际用户资料未动。
- 首轮断言只转换 CRLF，未覆盖原生 WinUI 多行 TextBox 返回的独立 CR；改为 ReplaceLineEndings 后仍完整比较八行内容，版本、名称和手动来源断言不变。失败日志 company-metadata-desktop.log 保留。范围为公司简介编辑，不将公司 Logo/背景/外链桌面操作、联网识别、系统高对比度或文字缩放计为通过。
- 扫描入口审计：当前工作区保留 MediaLibraryRoot/FileDiscoveryState 等扫描来源记录；StorageLocationStore 改址在同一事务更新嵌套存储根、扫描目录及所属媒体库版本。专项 StorageLocationStoreTests/FileDiscoveryStateTests 11/11（scan-location-data-verified.log），覆盖来源关系、目录更新、删除来源不删除作品和文件。
- 当前没有重新扫描的生产服务、Bus 或 UI 入口，MediaLibrary.ConfigurationStatus 注释明确记录 managed-source 已被移除。没有据此推断用户取消重扫要求，也没有把模型测试当成重新扫描业务验收；该项仍缺业务实现/入口，完成审计时必须保留为未完成。

### 设置存储根改址真实桌面验收（2026-09-30）

- 新增 StorageRelocationSmokeTests，两个隔离用例覆盖 Light/Dark：生成真实 AVI/SRT，建立作品/版本/分段和附件并登记存储根，关闭种子作用域后将测试拥有的原目录移动到新目录。实际从设置“管理位置”选择存储根并编辑路径，先取消再重新打开保存。
- 取消后数据库根路径与 Revision 不变；保存后根路径更新、Revision 恰加一。通过新的作用域验证旧路径不再返回作品，新路径仍对应原作品，文件、版本分段及字幕关联 ID 保留、字幕路径同步更新；随后从实际媒体卡片打开详情并播放，生产播放器的原生进度推进至两秒，证明实际移动后的文件可被解码和播放。
- WinUI 构建及相关存储 Bus/编辑器 4/4（TestResults/storage-desktop-build-ready.log）；最终真实桌面 2/2（storage-relocation-desktop-final.log，22 秒）。本轮只修改测试，生产 Data/Bus/UI 未改，未重复全量；实际用户数据库、媒体与设置未操作。
- 首轮断言忽略存储根既有末尾分隔符规范化，修正为按注册后的规范路径比较；随后测试过早重开对话框碰到关闭动画期间入口仍禁用，改为等待入口重新启用。失败日志保留 storage-relocation-desktop.log 与 storage-relocation-desktop-verified.log，不是生产存储写入失败。
- 480 窗口下断言保存按钮可见且位于窗口范围内，字段可聚焦与编辑。PrintWindow 截图没有有效捕获对话框内容，已检查但不作为视觉验收证据；系统高对比度、文字缩放、完整键盘流程、扫描根改址与重新扫描、其他文件操作和实际用户媒体库仍需后续验证。

### 版本选择与文件结束后连续播放（2026-09-30）

- 扩展真实 AVI 桌面用例：通过版本选择器切换备用版本并播放/保存进度，确认主版本仍指向第二分段；返回主版本明确点击第一分段，确认明确选择优先于续播分段。使用原生可访问进度条跳到第 29 秒，等待真实文件结束事件自动进入第二分段，再验证进度推进至六秒以及备用版本的分段、播放次数和进度不变。
- 用例发现文件结束后新分段身份已经保存，但实际进度停在零秒。MpvVideoPlaybackService.LoadPlaylistCore 现在在装入并选择请求的播放列表首项后显式设置引擎 pause=no；原来只重置应用侧 IsPaused。修复后真实自动续播进度通过，没有以人工下一分段命令代替 EOF 验证。
- 最终真实桌面 1/1（TestResults/version-eof-desktop-verified.log，44 秒）；WinUI 构建及播放/版本/详情相关确定性测试 29/29（version-eof-ui-verified.log）。未改变 Data、schema、主题、布局和用户资料；未重复 Core 全量，上一轮 494/494 及前阶段 WinUI 全量 392/392 为各自当时证据。
- 最初扩展用例失败日志 version-selection-desktop.log、version-selection-desktop-observed.log 保留；修复引擎后首次最后断言读到关闭保存中的旧进度快照（5.2 秒随后写为 6.1 秒），将比较基线移到主版本显式开始后，排除关闭异步落盘的测试误判。最终比较同时覆盖备用版本进度、播放次数及分段身份。
- 验证限于当前桌面环境、电影双分段与单分段备用版本、原生片尾跳转后触发的实际文件结束事件。不证明所有媒体类型、整段不跳转播放、所有主题/文字缩放或桌面重定位均已完成；完整剩余范围继续保留。

### 电影多分段真实播放与详情续播修复（2026-09-30）

- 新增隔离桌面用例，使用实际生成的 30 秒 AVI、默认双分段版本和备用版本，经电影详情总播放入口打开生产播放器。检查原生可访问进度条推进至六秒、下一分段身份、关闭后保存第二分段进度、再次播放后的分段及进度；备用版本状态不被写入。
- 用例暴露业务问题：媒体详情总播放入口始终从成员队列首项开始，详情尚未重新加载时忽略刚保存的第二分段续播。MediaDetailPage 的电影多分段入口现在通过 IMediaFileBus 查询所选版本最新状态，以续播分段为队列起始项；具体分段点击行为和其他入口保持。没有 Data/schema、布局、主题、资源文字或用户资料变更。
- 修复后真实桌面 1/1，通过日志 TestResults/version-resume-desktop-fixed.log（26 秒）。已查看真实第二分段画面及 0:06/0:30 进度；续播截图捕获不完整，不作为布局验收证据。范围限于当前桌面环境、默认版本双分段、主动下一分段和关闭/重新播放，不代表所有版本选择、自然播完、扫描重定位、主题/文字缩放均完成。
- 前期测试定位依赖自动隐藏的时间文字、误把包含所属播放器自动化树的主窗口当播放器、诊断访问不支持属性等问题均修正；现在同时查所属窗口、明确标题与播放器根控件，使用原生 RangeValue 进度。失败日志保留。修复前实际续播分段断言失败见 version-playback-desktop-owned-window.log，不与测试定位失败混淆。
- 最终 WinUI 构建及确定性 UI/Bus 392/392 通过（TestResults/version-resume-ui-final.log）。首次全量 391/392，唯一失败是旧源码契约限定 PlayPlaylistAsync 不带起始索引；更新该契约后全量通过。Data 未变，沿用上一轮 Core 494/494，不重复运行。

### 真实文件存储重定位与版本/附件业务验证（2026-09-30）

- 新增 StorageLocationBusTests 隔离集成用例：生成三个真实 AVI 和各自 SRT，建立默认双分段版本及独立备用版本，通过公共 Bus 保存第二分段续播位置；关闭作用域后实际移动测试目录，调用存储根改址，再用新的作用域读取版本播放和媒体详情。
- 验证作品/版本/分段/文件/附件 ID 保持、默认版本分段顺序、所有播放和字幕路径指向新目录、旧路径不再查询到作品、字幕仍属于各自物理文件、续播只应用于记录的分段而不串到首段或备用版本。六个文件仍属于同一存储根，内容修订不变；改址成功仅通知一次，过期版本拒绝且不通知。
- WinUI 构建和相关存储/版本/续播专项 13/13（TestResults/storage-real-files-verified.log）。首次测试误将详情文件数限定为三个，实际包含三份字幕；改为比较全部六个文件身份后通过，首次日志保留 storage-real-files.log。生产业务代码无需修改，未触及用户文件或数据库。
- 此证据覆盖真实文件移动及 Bus 播放请求、附件和位置投影，不证明播放器实际解码、桌面改址交互或扫描恢复。性能压力指标继续按用户要求暂缓。
- Core 全量 494/494 通过（TestResults/storage-final-core.log，2 分 53 秒），包含此前封面查询调整的完整回归；既有分析器警告保留，无失败或跳过。

### 用户调整性能要求（2026-09-30）

- 用户明确“不需要那么高的性能”。十万媒体/百万关联下的 300/500 ms、冷缓存及极限压力目标不再作为硬性完成门槛；历史基准保留为参考，不继续为这些指标做微调。后续优先数据正确性、备份恢复、文件/版本管理和业务入口可用性，保留必要索引、分页、虚拟化及正常规模回归。
- 跨作品批次预取及进一步专用投影作为后续性能优化暂缓，不将“未完成高性能优化”混同于核心功能不可用；这不取消身份歧义、版本冲突、事务原子性和字段保护要求。
- 本轮已开始的封面查询调整收尾：图片路径阶段物化，资产先按参与图片优先级选 AssetId 再按主键读取路径，避免窗口排序重复展开同一图片查询。封面去重/优先级、分类可见性、恢复路径及合集相关回归 31/31（TestResults/cover-materialization-core.log）。未运行新的规模基准，没有声称新的 P95 或内存性能结果；未改 schema 或实际用户资料。

### 人物/公司详情返回焦点与人员编辑真实桌面验收（2026-09-30）

- 当前隔离桌面基线四例中三例通过，一例在人员编辑后返回媒体页再次点击人物时遇到已退役的 UI Automation 元素；截图与新 UI 树显示卡片可见，旧测试闭包一直复用原人员容器。InvokeVisibleCredit 改为每次重新获取当前媒体人员区域和卡片，再滚入视口与调用；没有修改生产页面、导航或人员逻辑。
- 详情桌面用例新增公司“搜索作品→Enter 进入媒体→返回”的搜索值、来源分类与焦点断言；人物第二页/75 作品、水平末端滚动及刷新/作品返回后新增真实键盘焦点断言。现有测试继续验证简介编辑/展开恢复、明暗主题、缺图、480/800/1280、无人物/公司侧栏入口。
- 更新后四个真实桌面用例全部通过（TestResults/credits-desktop-return.log，47 秒），覆盖 Light/Dark 的人员草稿取消无遗留、同名人物独立保存、零作品候选第二页关联、人物作品菜单复用编辑器、专辑署名/角色键盘输入及 People/Artist 双锁、详情返回状态。最终 WinUI 构建/确定性 UI、Bus 391/391（credits-return-ui-full.log）。仅修改测试；Data/Bus 未变，本轮未重复 Core。
- 已查看最新 480 DIP 深色人物作品区与浅色人员编辑截图：搜索/筛选换行且可操作，署名/角色/排序控件纵向可滚动，保存取消位于对话框底部。截图为 TestResults/person-details/theme-2/person-480.png 与 credit-associations/theme-1/editor-480.png；同目录保留其他宽度与主题。首次失败日志 credits-desktop-current.log 保留。
- 该证据限定为 75 作品和 75 零作品人物的分页场景及上述明暗测试。公司自身资料编辑、系统高对比度、文本缩放、更大规模滚动、联网识别、真实文件/版本播放及其他剩余项目仍未完成；没有操作实际用户资料目录，测试启动的应用已退出。

### 数据位置设置提交独立进程中断验收（2026-09-30）

- DataLocationSettings 与 DataLocationRequest 从 DataLocationHelper.cs 提取到独立文件，应用行为、序列化和键不变。验证工具及既有 UI 测试直接链接这份生产源代码，不重写预约/消费/提交逻辑；生产 App 的启动及 LocalSettings 访问保持原有实现。
- 新增 --validate-location-interruption：每次建立全新隔离目录、已持久化旧活动指针和预约，调用生产归档/恢复/初始化，再在 CandidateReady、RequestConsumed、PointerWritten 三边界暂停并终止该工具持有的子进程。前两阶段活动指针仍为旧目录，第三阶段为已验证的新目录；已消费的预约不恢复，准备副本和归档保留。
- 每阶段复核旧库、新候选和归档恢复副本的数据库来源、作品 ID、schema、SQLite integrity_check 与 foreign_key_check，并校验正式图片引用对应字节和外部原始媒体哨兵。三个阶段通过，报告 .benchmark/location-processes/20260930T082342-411d612e785c486c9e43118b19e8e8b2/results.json，日志 TestResults/location-process-interruption-verified.log。最初工具把资产相对路径误当数据库目录相对路径，修正为 Assets 后通过；不是生产资产丢失。
- 设置持久化使用原子文件适配器；该证据不证明 Windows LocalSettings 的进程中断持久性、WinUI 真正重启/服务切换、操作系统原子写入内部中断、断电或媒体解码。实际用户数据库、LocalSettings、资产和原文件未改动，完整剩余项目保持。
- 首次 WinUI 测试构建发现链接生产源文件的测试项目尚未包含新 settings 文件，已补齐链接；最终 WinUI 构建与确定性 UI/Bus 391/391 通过（TestResults/location-process-ui-final.log）。Data/Bus/schema 未变，本轮未重复 Core 全量；最近 Core 494/494 仍为上一阶段结果。

### 人物身份候选规范化索引与有界查询（2026-09-30）

- MetadataPersonResolver 名称候选由 SQLite upper(Name) 改为应用统一 koukei_search_key(Name)，名称和明确本地 ID 分别按 400 项批量读取，合并结果按 ID 去重。同名人物仍独立，明确 ID 优先，当前作品已有身份保留，未选择的同名候选不自动复用。
- 增量迁移 PersonIdentitySearchIndex 增加非唯一表达式索引 IX_People_NormalizedName_Id；完整 schema 自检同步加入索引定义。已有库保留 ID/关系/名称，名称索引不构成唯一约束；未迁移实际用户数据库。
- 专项 19/19（TestResults/person-identity-search-core.log），覆盖非 ASCII 大小写、现有关系身份、其他作品未选候选、明确 ID、501 人及同名独立记录；EXPLAIN QUERY PLAN 验证名称等值查找使用新索引且不扫描 People。包含已有来源身份批量及 schema 回归；本项不代表跨作品整批分类词/身份预取完成。
- 明确本地 ID 或提供方身份的记录跳过名称候选查询；只有未解析本地署名需要名称候选，避免身份明确的资料执行不必要的名称扫描。最终调整后重新构建通过：Core 494/494（TestResults/person-identity-search-core-final.log），WinUI 构建及确定性 UI/Bus 391/391（TestResults/person-identity-search-ui-final.log）。既有编译分析警告保留；本轮没有新增规模计时或桌面验证。

### 刷新启动批量上下文与提供方类型投影（2026-09-30）

- 公共 IMetadataRefreshWorkflowBus 增加 GetItemContextsAsync，沿用 Data 的 400 ID 有界投影。协调器启动时推断配置归属改为批量查询，不再逐作品读取上下文；显式库选择仍优先，共享作品仍不推断单库配置，缺失/无库的非结构作品保持原有行为。
- 逐作品执行移除只做存在性检查的上下文读取，继续以最新 GetItemEditorAsync 的结果检查作品存在性。提供方列表改用 GetItemKindAsync 的单列查询，不再加载完整元数据；缺失实体和不支持类型仍分别报原有错误，凭据与启用列表逻辑保留。
- 数据验证扩展为单列查询、零实体实例化、缺失/删除实体；Bus 测试覆盖提供方缺失和不支持类型，协调器新增 401 作品启动只读取两批上下文的回归。此前提供方及协调器专项 29/29 通过（metadata-kind-ui.log）；本轮新增批量接口后的全量验证见后续结果。
- 本项是已接入业务的上下文批次准备，尚未完成跨作品提供方身份与分类词预取；未省略资料应用时的版本、指纹、锁定及歧义检查，也未更改实际用户数据库。
- 最新全量 Core 492/492（TestResults/metadata-kind-core-full.log），WinUI 构建及确定性 UI/Bus 391/391（TestResults/refresh-batch-ui-full.log）通过。新增批量用例检查 401 作品、两批读取及任务完成；既有编译分析警告保留，本轮未新增桌面和规模性能证据。

### 后台刷新上下文专用投影（2026-09-30）

- MetadataRefreshWorkflowBus.GetItemContextAsync 已改用 MetadataStore.GetRefreshContextsAsync；只读取作品 ID、类型和直接媒体库收录，不再为刷新上下文加载完整资料、文件、人员和图片。公共 Bus 契约保持不变，UI 不访问 Data。
- Data 查询按去重后的 ID 每 400 项分批，每批最多两个标量查询；保留请求首次出现的顺序，缺失实体略过。零库或多库 LibraryId 为 null，LibraryIds 按 ID 排序，不推断父级的库归属。
- 新测试覆盖 402 个同名作品、重复/缺失 ID、单库/多库/无库、不同作品类型、实体删除及取消；断言四次 SQL、零实体实例化，空输入不查询。首次测试删除步骤遇到 EF ExecuteDelete 翻译异常，已改用正常实体删除；专项最终通过。
- 本项已接入后台刷新单作品读取；整批提供方身份与分类词预取、跨作用域暂存/应用尚未完成，不将本项计为整批预取验收。未修改实际用户数据库或 schema，也未新增性能及桌面验收。
- 全量 Core 及 WinUI 构建/确定性 UI、Bus 回归均通过，日志为 TestResults/refresh-context-core-full.log 和 TestResults/refresh-context-ui-full.log；既有编译分析警告仍保留。

### 主标题栏窄窗口字标裁切修正（2026-09-30）

- 复看旧 compact-music-480.png 确认 480 DIP 时只有部分 Koukei 字标。当前 WinUI SDK 模板的 Content 列为 *，LeftHeader 列为 Auto；MainWindow 将原图标和字标组合放入原生 TitleBar.LeftHeader，不替换 TitleBar 或导航逻辑，不修改 SVG 原文件和已确认的 96×24 字标尺寸。
- 使用既有 TitleBarIconMaxWidth/Height、KoukeiPageBlockSpacing 和 Light/Dark SVG/HighContrast 系统色轮廓资源；只新增静态 KoukeiTitleBarBrandMargin=16,0,0,0。窄屏、标准和宽屏均保持品牌组完整，原生返回、导航按钮、系统按钮及拖动区保留。高对比度关闭 SVG 图标，字标继续使用已有轮廓；本轮未进行系统高对比度或文本放大桌面验证。
- 字标新增稳定自动化 ID；装饰图标排除重复读屏信息，原有 Koukei 名称、IsHitTestVisible=False 和焦点逻辑保留。媒体工具栏桌面用例在 1280/800/700/680/480 宽度断言 96×24 字标边界，同时验证电影/音乐搜索及排序布局。
- WinUI 构建及确定性 UI/Bus 390/390（TestResults/titlebar-brand-ui-full.log）；更新后的隔离桌面工具栏用例 1/1（titlebar-brand-desktop.log），完整导航回归 1/1（titlebar-brand-navigation.log），覆盖导入/草稿、各分类、返回及队列键盘/焦点。已人工查看新 480 DIP 截图，完整字标及系统按钮可见（TestResults/media-search-width/compact-music-480.png），不再仅凭 XAML/边界断言宣称视觉修复。
- 桌面启动使用测试临时库和 KOUKEI_UI_EXE 指向本轮构建；没有改变用户设置/资料。Data/Bus/schema 未变，因此没有重复 Core 全量。三主题、文本缩放、人物公司编辑/返回、大数据滚动、真实播放及其余计划继续未完成。

### 归档/原路径重建独立进程中断验收与发布重试（2026-09-30）

- DatabaseArchiveService 使用默认无订阅的 Koukei.DatabaseArchive DiagnosticListener 暴露 SnapshotCompleted、ArchivePublished、BeforeAtomicReplacement、AfterAtomicReplacement 和 PublicationRetry。没有新 Bus/UI 参数；正常发布/替换顺序不变，仍先验证完整归档与候选新库，再执行 File.Replace。
- 新 Release 工具 --validate-rebuild-interruption 在四个阶段各创建隔离库、资料图片夹具、媒体哨兵及子进程，确认生产检查点仍在执行后只终止本次 worker。前三个阶段重开原库保持旧来源 ID/媒体；最后一个阶段重开的是全新来源 ID 的空库。每阶段都能从完整归档恢复旧媒体 ID、资料图片字节，恢复库完整性/外键合法。快照完成阶段的半成品目录不发布，原库不变且可以重建完整归档。
- 修正首轮工具误把 RestoreAsync 返回的目录当成数据库路径；随后一次暂存目录 Directory.Move 报 Windows access denied，重跑四阶段通过。没有证明该临时拒绝的具体占用来源。针对这种发布边界，归档/恢复/新库发布共用 PublishDirectoryAsync：只重试 Windows 5/32/33 错误，最多四次等待（50/100/200/400 ms），每次检查取消，要求原暂存目录仍存在、目标不存在及二者为匹配命名的同级目录。其他错误或已有目标不重试、不删除覆盖。
- 受控文件占用测试验证释放后发布成功、等待时取消保留暂存内容，以及已有目录内容保留。归档/重建专项 39/39（TestResults/rebuild-process-core.log）；新代码最终进程报告 .benchmark/rebuild-processes/20260930T072527-8a10b09b0fb1415da214cf50574ae6f9/results.json，四阶段 Passed=true（rebuild-process-interruption-verified.log）。前一轮四阶段成功日志为 rebuild-process-interruption-retry.log；最终 Core 全量 491/491（rebuild-process-core-full.log），WinUI 构建及确定性 UI/Bus 390/390（rebuild-process-ui-full.log），均无失败或跳过，既有分析器警告仍在。
- 这是进程终止及调用前后边界验收，不测试 File.Replace 系统调用内部的断电、设置路径切换、真实下载/图片解码、规模压力或其他资产发布入口。图片夹具只验证文件字节和引用，没有渲染。实际用户库、图片和媒体均未操作，完整计划不据此完成。

### 图片保存独立进程中断与孤立文件恢复验收（2026-09-30）

- Release 验收工具新增 --validate-artwork-interruption / 内部 --artwork-writer，始终创建独立数据库和 Assets 目录，worker 校验随机 owner 标识。只终止本次创建的子进程，不访问用户库、资产或原始媒体，不删除旧测试结果。
- 子进程发布 PNG 夹具后调用生产 MetadataStore，SavedChanges 拦截器在全部保存 SQL 完成、显式事务提交前停住；父进程确认检查点和图片存在后终止 worker。重开数据库的媒体 ID/名称/Revision/审计值/资料状态、资产记录及图片关联快照与原保存状态完全一致，原图片字节和外部媒体哨兵保留。
- 生产 ArtworkMaintenanceService 先保留近期未登记图片；只在将该孤立夹具的创建/修改时间调整为八天前后回收一个孤立文件，原引用图片保留，数据库快照不变。重新发布后原 ExpectedRevision 请求成功，版本只递增一次且引用新内容哈希；再次回收不删除新引用或刚解除引用的原图片。这个时间调整验证宽限判断，不代表真实等待七天。
- 最终报告 .benchmark/artwork-processes/20260930T071520-aa7446519a4c43929173dc4f2e1537cc/results.json，Passed=true；schema 合法、integrity_check=ok、foreign_key_check 无记录。日志 TestResults/artwork-process-interruption-final.log；前一轮中断验收也通过（artwork-process-interruption.log），最后新增重试后回收校验由最终报告覆盖。图片/元数据相关 Core 47/47（artwork-process-core.log），Release 工具构建通过。最初编译的局部 revision 命名冲突已修正。
- 本轮只改验收工具和文档，没有生产服务/schema/UI 变更，未重复 WinUI 构建或全部确定性测试。夹具发布采用原子重命名；未执行真实下载服务、图片解码、备份切换中断、断电、规模或并发压力，不据此宣布资产生命周期全部验收完成。
- 后台逐项刷新的整批预取仍待实现：当前在候选确定后立即逐项预览/应用，需要分阶段批次准备并保留父子顺序、锁定/歧义/预览重验证及逐项失败状态，不能只把 EF 实体或身份缓存跨 scope 传递。

### 同一 Data 会话跨作品分类词复用与有界查询（2026-09-30）

- ClassificationResolver 先复用当前 ChangeTracker 中未删除的流派/标签，只对尚未解析的规范化名称按每批最多 400 个查询。沿用原有规范化名称共享词典、输入顺序、256 字符校验和新分类词创建；已取消的请求即使全部命中本地实体也会拒绝执行。
- MetadataStore 和 MediaLibraryService 的既有分类写入直接使用新路径。三个同名不同 ID 的媒体，各应用 501 个既有标签与 501 个既有流派时，总计两类词典各两批查询，后续作品不重复读取词典；各关联仍使用原分类 ID，没有把业务实体按名称合并。
- 新回归验证第四批读取失败后媒体名称、标签/流派关系全部保留，ChangeTracker 清空后原请求可重试；明确清空一个作品标签不影响其他作品或流派；本地命中时取消不增加查询。分类词/元数据专项 15/15（TestResults/classification-batch-core.log）；最终 Core 全量 489/489（classification-batch-core-full.log），WinUI 构建及确定性 UI/Bus 390/390（classification-batch-ui-full.log），均无失败或跳过。既有分析器警告仍在。
- 这是同一 Data 会话内的复用，没有引入跨会话缓存；使用独立 scope 的逐项任务仍需要真正的批次预取接口，来源身份跨作品预取也未完成。没有 schema、UI 或实际用户资料操作，未宣称规模性能验收通过。

### 自动整理撤销证据分批读取（2026-09-30）

- UndoAsync 仅在撤销 AutoOrganize 时，按最多 400 个有效作品 ID 分批读取当前 ItemId/Fingerprint 标量，写入恢复资料前完成预取，不再逐作品 SingleOrDefault。没有读取 PayloadJson 或关联实体；普通整理撤销不执行这项读取。
- 保留原规则：自动整理撤销记录用户 KeepCurrent，使用撤销时的当前证据，证据缺失按空指纹处理，不重建证据。新增 401 部电影的实际 AutoResolve→Undo 用例验证两批查询、证据更新/缺失、第二批故障回滚及重试；成功后所有决议关联到撤销操作，再次自动整理尊重用户决议、不创建新操作。
- 专项 1/1（TestResults/undo-evidence-batch-core.log）；最终 Core 全量 488/488（undo-evidence-batch-core-full.log），WinUI 构建及确定性 UI/Bus 390/390（undo-evidence-batch-ui-full.log），均无失败或跳过。既有分析器警告仍在，没有 schema、公共契约、UI 布局或实际用户资料变更。
- 决议、归属及关系仍按作品保存，跨作品分类词/来源身份预取、规模/冷缓存/竞争和完整桌面验收仍未完成。

### 实际撤销原专辑批量校验（2026-09-30）

- UndoAsync 在已有事务内、任何资料恢复写入之前，按原快照去重原专辑 ID，每批最多 400 个 ID 读取存在性标量，一次校验全部待恢复歌曲。RestoreSnapshotFieldsAsync 不再逐歌曲查询原专辑；预览及实际恢复使用同一精简读取方法，仍明确拒绝无专辑或原专辑不存在的恢复目标。
- 401 部作品用例扩展到实际 Undo：预览校验和恢复前再次校验总共两条原专辑 SQL，与歌曲数量无关（本用例两个原专辑）。恢复全部作品后、读取第二批最终快照时注入故障，类型、归属及操作历史全部回滚，原请求可以重试；随后缺失/外部修改条目被排除，其余 399 首仍按原专辑 ID 恢复。
- 新增原专辑删除用例：两个同名专辑中的一个在歌曲改为录音后被删除，对应歌曲成为 InvalidTarget，另一个仍可撤销；不会改挂同名专辑或重建已删除专辑。所有操作在临时库完成，不创建实际媒体文件。
- 恢复故障专项 56/56（TestResults/undo-restore-batch-core.log）；追加原专辑删除用例后最终 Core 全量 487/487（undo-restore-batch-core-full.log），WinUI 构建及确定性 UI/Bus 390/390（undo-restore-batch-ui-full.log），均无失败或跳过。既有构建分析器警告仍在。
- 资料恢复、归属/关系保存、决议和审计时间仍有逐作品写入，结构检查也有进一步优化空间；不宣称整个撤销的 SQL 数量固定或已完成规模/桌面验收。没有 schema/公共契约变化或用户资料操作。

### 撤销预览快照与原专辑分批读取（2026-09-30）

- PreviewUndoAsync 按每批最多 400 个 ID 读取当前快照，原专辑 ID 去重后分批读取存在性标量，不再逐作品加载快照或查找专辑。原始快照只解析一次并复用于关系兼容性判断；没有改变历史格式、schema 或公共契约。
- LoadSnapshotsAsync 默认仍要求全部条目存在；只有撤销预览允许缺失并形成 MissingItem 冲突。数据库读取的 InvalidOperationException 不再被当成作品删除，真实读取失败直接向上传递。原专辑无效、缺失作品、资料变更的冲突判定优先级保留。
- 新用例使用 401 首歌曲及两个同名不同 ID 的专辑：预览快照为 6 条媒体/关系 SQL＋2 条决议 SQL，专辑存在性 1 条；这个 9 条统计仅涵盖上述读取，不代表全部预览 SQL。第二批读取故障不会修改资料或创建撤销历史；删除一首并外部修改另一首后，准确排除二者，余下 399 首恢复到各自原专辑，不复活已删除作品或覆盖外部编辑。
- 整理/关系/专辑专项 56/56（TestResults/undo-preview-batch-core.log）；最终 Core 全量 486/486（undo-preview-batch-core-full.log），WinUI 构建及确定性 UI/Bus 390/390（undo-preview-batch-ui-full.log），均无失败或跳过。构建仍有既有 nullable、EF SQL 和 xUnit 分析器警告。
- 实际资料恢复的逐作品写入、原专辑再次校验及结构检查仍待优化；本项不等于跨作品分类词/身份预取或规模 P95 验收。没有操作实际用户数据库、资产及原始文件，也未运行本项桌面验收。

### 关联作品联合撤销顺序修正（2026-09-30）

- 新回归真实复现原故障：同批保留 MV、把关联歌曲改为录音后，撤销按 MV→歌曲顺序在 MediaRelationStore 拒绝类型不兼容，歌曲→MV 顺序成功（TestResults/organization-joint-undo-before.log，1/2）。修正不是跳过类型校验或删掉关联：UndoAsync 先批量保存当前快照，再恢复全部有效作品的类型/归属/决议，之后恢复关系，最后批量捕获最终快照及指纹。所有阶段仍在同一事务内。
- 普通撤销的原审计时间在全部关系恢复后复原，避免后续恢复另一端再次改写已恢复端时间；自动整理撤销保持原有用户 KeepCurrent 决议规则。稳定关系 ID、两端方向、专辑身份及 Revision 处理仍使用现有关系/归属保存服务，没有绕过约束。
- PreviewUndoAsync 按最多 400 个关联端点读取当前类型标量，以全部有效撤销目标类型评估原关系；不能独立恢复兼容类型的条目提前成为 InvalidTarget 冲突。剔除冲突后重新评估依赖，避免仍按已排除条目的假定目标类型接受其他关系。只选 MV、关联歌曲仍为录音时提示需一并撤销，不在实际提交时才抛类型异常。
- 复核页新增中英文 MediaOrganization_UndoRelatedTypes 文本，包含经草稿错误回流后的格式化；沿用现有主题、行内文字、换行、焦点和控件。没有新布局或主题 token，未进行该提示的桌面三主题/文本放大检查。
- 正反两种选择顺序均验证完整撤销及再次撤销、原关系 ID 双向恢复/再移除、歌曲/录音类型、专辑父 ID、审计时间，以及仅选 MV 的预览冲突。最终整理/关系/专辑专项 55/55（organization-joint-undo-core-final.log）；Core 全量 485/485、WinUI 构建及确定性 UI/Bus 390/390（organization-joint-undo-core-full.log、organization-joint-undo-ui-full.log）。初始新增测试误传 long 到整理预览的字符串 Revision，改为现有 suggestion input Revision 后才得到上述真实故障证据。
- 尚有逐条撤销预览/资料恢复 SQL 等性能优化；本轮未改变 schema 或操作用户库/资产/原始媒体，未完成跨作品预取、规模 P95、故障压力或全部桌面验收。

### 整理提交后快照分批读取（2026-09-30）

- MediaOrganizationService.CommitCoreAsync 在写入前保存原始快照，全部有效分配/决议执行后按每批 400 个 ID 读取最终快照，撤除逐作品 LoadSnapshotAsync。操作历史仍按请求顺序保存原始/最终 JSON 和最终指纹；整个流程仍处于已有整理或导入事务中。
- LoadSnapshotsAsync 只加载快照需要的媒体类型字段、直接父级/计算祖先、双向横向关系和整理决议；IgnoreAutoIncludes，显式 split query，不读取 LibraryMemberships、人员或文件/分段。单作品撤销校验及恢复后的快照使用同一精简路径；没有修改历史 JSON/schema/Bus 契约。
- 专辑预取回归扩展为 24/401 部作品两个规模：401 部作品的最终快照只有 6 条媒体/关系 SQL＋2 条决议 SQL。最后一批决议读取注入失败时，已建立的新专辑、作品转换、归属、决议及操作历史全部回滚，原预览 token 可重试；成功后准确归入两个同名已有专辑和一个新草稿，完整撤销恢复全部原音频、清除新合集并保留两个旧合集。SQL 观察器确认快照查询不读取 MediaFiles/ItemPeople。
- 整理/横向关系/专辑规则专项 53/53（TestResults/organization-snapshot-batch-core.log）；最终 Core 全量 483/483，WinUI 构建及确定性 UI/Bus 390/390（organization-snapshot-batch-core-full.log、organization-snapshot-batch-ui-full.log）。本轮没有桌面或规模 P95 计时，SQL 数量仅统计最终快照阶段，不代表整个提交有固定 SQL 数量。
- 初始预览/提交前实体读取、逐作品决议写入、结构快照和撤销仍有进一步优化空间；跨作品分类词及来源身份预取未完成。没有改 schema 或操作实际用户数据库、资产及原始媒体。

### 人物与公司来源身份精确分批读取（2026-09-30）

- MetadataPersonResolver / MetadataStudioResolver 的来源查询原先采用 provider 集合 × external ID 集合，未在 SQL 中限定 ResourceType；虽然后续按完整键选择实体，数据库仍可能返回大量未请求组合。新增共用 CreditIdentityLookup，按提供方/资源类型分组、每批最多 400 个去重外部 ID 读取绑定标量，并明确限定人物/公司目标，不物化资料主表或身份实体。
- 人物解析保持已有本地 ID、同库/跨库身份、当前作品关系优先、同名歧义、来源冲突及完整人员集合预解析规则；公司将明确本地 ID 与绑定目标合并为一次实体读取，不按名称复用、不自动重绑定。既有 MetadataStore 事务与 Bus 入口直接消费新查询，没有 schema、公共接口或身份策略变化。
- 新人物/公司双用例各建立 501 个同名实体、另一提供方及交叉提供方/ID、未请求资源类型和相反实体目标；含重复输入仍仅三批来源查询，精确返回 502 个请求身份，零实体物化/跟踪。空请求不查询，取消传播。实际资料应用第二批注入失败时名称/标签/关系/Revision 全部保留，原请求可重试；成功复用全部 501 个原 ID，仅两批来源查询，未合并同名实体。
- Core 身份/人员/公司专项 17/17（TestResults/credit-exact-batch-core.log）；WinUI 构建与确定性 UI/Bus 390/390（credit-exact-batch-ui-full.log）；最终 Core 全量 482/482（credit-exact-batch-core-full.log）。本轮未执行联网、桌面或来源查询 P95 计时，没有操作实际用户库/资产/媒体。
- 本项是单次资料应用的精确、有界来源读取；原流程已有集合读取，因此不能声称消除了逐人物查询或完成了跨作品预取。跨作品分类词/提供方身份共享预取、规模和冷缓存/竞争验收继续保留在剩余项目中。

### 资料刷新任务详情专用投影（2026-09-30）

- MetadataStore.GetRefreshJobAsync 直接返回 MetadataRefreshJobDetailSnapshot / MetadataRefreshJobItemSnapshot，撤除任务/明细实体 Include。任务存在时固定两条 SQL：任务标量摘要、按任务 ID 联表读取明细及作品 Name；不存在时只读一条。明细在数据库按 ID 稳定排序，IgnoreAutoIncludes/AsNoTracking，不加载作品的文件、图片、人员、分类或完整元数据。
- MetadataScraperBus.GetJobAsync 撤除逐作品 GetItemSnapshotAsync 的名称读取，直接使用明细 ItemName；MetadataRefreshWorkflowBus 使用同一新 DTO，保留既有 Trigger/状态/来源 ID/分数/结果代码/错误投影。公共 Bus 契约保持无 Data 类型；没有旧实体返回或双写兼容层，也没有 schema 改动。
- 新 Core 用例创建 501 部跨电影/书籍的同名作品及任务明细，确认固定两条 SQL、零实体物化/跟踪、无文件/图片/人员读取，验证完整任务字段、明细身份/顺序/来源/结果/错误、改名实时读取、删除媒体后的真实级联、不存在任务及取消。既有 Bus 历史用例加入两个同名独立作品，核对名称、ID 和提供方/结果/错误映射。
- Core 任务/资料专项 12/12（TestResults/job-detail-projection-core.log）；WinUI 构建与 Bus/接口专项 16/16（job-detail-projection-ui.log）；最终 Core 全量 480/480、排除 UIAutomation 的确定性 UI/Bus 390/390（job-detail-projection-core-full.log、job-detail-projection-ui-full.log）。本轮没有桌面、冷缓存或任务详情规模计时，不以固定 SQL 数量代替 P95 验收。
- 检查同时确认分类词解析在单次请求中已有集合查询；跨作品批量导入/资料应用的分类词及提供方身份预取仍待完成。本项完成另一处专用投影问题，不将其计作跨作品预取完成。实际用户库、持久图片和原始媒体未操作，工作区已有修改保留。

### 导入关闭调度与完整桌面导航回归（2026-09-30）

- 隔离正常桌面导航回归在导入十个视频、关闭工作区后两次出现 0xC000027B（TestResults/desktop-navigation-current.log、desktop-navigation-latest.log），启动诊断未记录托管异常。另两轮越过关闭，停在过时的专辑控件定位。没有取得原生异常栈：本机 Debuggers 目录只有支持 DLL，没有 cdb.exe；因此不能把关闭重入推断作为已证明的原生崩溃根因。
- MediaImportWindow 的 AppWindow.Closing 先取消原生关闭，再通过 DispatcherQueue 请求保存关闭。避免 SaveAndCloseAsync 同步完成时，在原生 Closing 回调未返回之前再次 Close；队列回调复核关闭状态，保留草稿保存、取消等待和返回焦点流程。不修改 schema、主题、导航或实际用户资料。
- NavigationSmokeTests 按当前界面定位空状态文件/文件夹入口、专辑标题及搜索排序控件；宽队列 Escape 按现行 MainRoot/PopupRoot 行为验证关闭并返回切换按钮焦点，再打开并验证显式关闭。保留导入、分页选择、预览、草稿恢复、布局、队列缩放/导航及焦点断言，不以跳过失败步骤完成回归。
- 修正后第一轮越过导入、各分类与播放列表，停在旧 Escape 断言（TestResults/import-close-deferred-desktop.log）。更新该断言后完整回归连续两次 1/1，通过日志为 TestResults/import-close-final-desktop.log（1 分 12 秒）及 import-close-repeat-desktop.log（1 分 13 秒）。覆盖十个实际生成视频的分批导入、队列/编辑切换及草稿恢复、各视频/音频分类、480/680/700/800/1280 工具栏、播放列表详情、队列键盘/缩放/窄屏轻关闭/宽屏导航、设置；没有驱动真实播放引擎或联网识别。
- 生产关闭修改后 WinUI 构建通过（TestResults/import-close-deferred-build.log）；确定性 UI/Bus 390/390（TestResults/import-close-deferred-deterministic.log）。后续仅测试定位/断言修改，构建通过（import-close-final-build.log、media-toolbar-current-build.log）。Core/schema 未修改，未重复上一轮 Core 479/479。
- 独立电影/专辑工具栏真实桌面专项最终 1/1（TestResults/media-toolbar-current-desktop.log），覆盖 1280/800/700/680/700/480 宽度与命令断点往返，保持搜索宽度、命令不重叠及标题位置断言。
- 实际查看 compact-music-480.png：专辑工具栏和空状态可操作，但标题栏字标被裁切，仍需单独修复。两轮关闭无崩溃是有限重复验证，不能证明所有关闭时序；高对比度、文本放大、大数据滚动、人物/公司编辑、重定位及版本播放仍未完成。

### 隔离桌面媒体详情验收与测试清理修正（2026-09-30）

- 正常桌面权限下执行现有 NavigationSmokeTests.Detail_card_pressed_background_reaches_the_artwork_edges，Light 缺图、Light 长标题、Dark 背景图三项最终 3/3（TestResults/desktop-detail-verified.log，约 1 分 14 秒）。验证通过 Enter 从海报列表进入详情、详情卡片按下背景覆盖边缘、媒体/视频详情横幅与命令位置、560/800/1280 宽度下文件信息及播放设置的单列/双列布局，真实截图保存于 TestResults/banner-layout/cinematic-* 和 TestResults/card-boundaries。
- 实际查看 Light 560 窄屏和 Dark 800 标准布局截图，确认主要内容可读、窄屏信息上下排列、标准布局左右排列。测试使用 KOUKEI_USER_DATA_HOME 的临时数据库/缓存/资产，主题与语言已有环境覆盖隔离，KOUKEI_UI_EXE 指向本轮 CreditsTests 构建，未接触实际用户库或原始媒体。
- 首次沙箱运行 0/3：输入注入拒绝访问、捕获截图全黑；清理 Mouse.Up 又抛出异常，覆盖原错误并遗留本轮三个测试进程。修正为清理输入异常仅记录警告、finally 必定 StopProcess，按已核对的 PID/测试 exe 路径关闭这三个隔离进程。正常桌面首轮又暴露坐标打开详情超时和诊断读取不支持的 UIA Name 属性，改用原生 Enter、布局变化后重新查找卡片、读取 Name.ValueOrDefault；保持全部布局/像素断言，不降低通过标准。
- 清理修改后 WinUI 构建和确定性 UI/Bus 390/390（TestResults/desktop-cleanup-ui.log）；最终测试入口修改后 WinUI 测试工程构建通过（TestResults/desktop-test-build.log），上述实际桌面三项通过。生产代码/schema 未修改，因此没有重复上一轮 Core 479/479；最终桌面结束后无遗留 Koukei.UI 测试进程。
- 这是媒体详情的有限桌面验收，不是全计划完成：480 宽度、高对比度系统主题、文本放大、大数据滚动、人物/公司快捷编辑、文件重定位/导入/版本播放/返回导航仍需实际验证。当前已可用正常桌面运行 UI 自动化，不再笼统将全部桌面验收标为“环境不可用”。

### 整理专辑名称按目标 ID 预取（2026-09-30）

- MediaOrganizationService 的批量整理提交在创建明确草稿目标后，按最多 400 个音乐目标 ID 查询专辑名称标量；只对真正执行音乐归组的作品预取，并校验全部目标存在。单作品 SQL 写入接收同一事务内的目标名称，撤除循环中的 SingleAsync，影视/有声书/广播不再读取未使用的合集名称。
- 保留明确现有 ID/草稿 ID 的目标解析和同名独立身份，不引入名称复用或跨事务缓存。新目标保存后预取失败由外层事务整批回滚；版本、归属、操作快照和撤销规则继续沿用既有流程。
- 新回归使用 24 部作品、两张同名现有专辑及一张新草稿专辑，确认名称读取仅 1 次（原每作品一次），每首作品的父 ID/AlbumTitle 正确；注入预取失败后新专辑、媒体归属和操作记录均无残留，原音频身份保留，原预览可重试。成功后整批撤销回到 24 个原音频条目，删除新专辑并保留两张原同名专辑。Core 整理/专辑规则专项 40/40（TestResults/organization-album-prefetch-core.log）。
- 最终 Core 全量 479/479、WinUI 构建及排除 UIAutomation 的 UI/Bus 确定性测试 390/390（TestResults/organization-album-prefetch-core-full.log、TestResults/organization-album-prefetch-ui-full.log）。没有 schema 或实际用户库操作；仍有逐作品整理快照等查询，分类词/提供方身份的跨作品预取及完整规模/冷缓存/桌面验收尚未完成，不将专辑名称查询减少等同于整批事务性能达标。

### 整批导入发现文件及归属预取（2026-09-30）

- MediaOrganizationService.CommitImportAsync 在现有事务内先准备全部有效草稿，再以最多 400 个规范化路径批量读取已发现物理文件与技术资料，并按批检查 VersionParts 归属；完成检查后才接管文件和添加作品。撤除每作品文件查询及每已发现文件 AnyAsync，仍按存储根/相对路径索引查找，不按名称复用身份，不使用跨事务缓存。
- 文件接管保留原 Id、发现时间、缺省哈希/文件系统身份/文件大小和时间；技术流及图片/文档探测资料继续按原有规则替换，分段/附件引用继续重映射。预览后已关联的文件仍拒绝接管，所有保存沿用整批事务、预览 token 和既有 Bus 入口。
- 新行为回归以 401 个已发现文件＋1 个新文件跨越批次边界，确认文件接管阶段只有 8 次分拆技术资料读取、2 次归属检查（不包含预览/后续整理快照/保存 SQL），验证每个文件身份/事实、技术流替换、无重复文件、分段引用、新文件及证据；第二批归属检查故障后无新作品/分段、已有文件资料不变，清空跟踪后可以重试。Core 整理/发现/物理文件专项最终 30/30（TestResults/import-file-batch-core-final.log）；首轮测试漏读 Version 导航，修正为显式标量分段映射和文件资料查询后通过。
- 最终 Core 全量 478/478、WinUI 构建及排除 UIAutomation 的 UI/Bus 确定性测试 390/390（TestResults/import-file-batch-core-full.log、TestResults/import-file-batch-ui-full.log）。没有 schema、实际用户库或原始媒体文件操作；本项只减少文件接管查询，不宣称整批导入所有 SQL 有界，分类词/提供方身份预取、整理逐条快照/合集名称等其他查询及规模/冷缓存/桌面验收仍需继续。

### 整理建议整批证据预取与旧建议替换（2026-09-30）

- MediaOrganizationService.RefreshSuggestionsAsync 在现有单一事务中按 400 个作品 ID 分批读取已有证据并批量删除旧建议，删除每作品 SingleOrDefaultAsync/ExecuteDeleteAsync 循环。任务明细按 ItemId 字典定位，避免逐项线性查找；重复/空 ID、作品存在性、终态任务规则保持不变。
- 全部证据 JSON/指纹先验证，再修改数据库；仅处理明确请求的作品，未请求的任务明细与作品建议不变。来源证据、任务计数/错误和状态继续按原有规则更新，成功后由既有 Bus/协调器消费，无新接口或 UI 类型泄漏。
- 新 450 作品行为测试确认两次证据读取＋两次旧建议删除（原为 450＋450），覆盖首次建立、已有任务重写、未请求作品保留、一条失败的任务统计、第二批删除注入故障/实际取消后的全事务回滚、最后一条非法 JSON 不先删除、清空 ChangeTracker 后可再次保存。Core 整理相关专项最终 25/25（TestResults/suggestion-batch-core-final.log）。首次测试误用了只有复合主键的证据/任务明细 Id 字段及表达式树内 ^ 索引，改为真实主键/审计值和预先计算 ID 后编译通过。
- 最终 Core 全量 477/477、WinUI 构建及排除 UIAutomation 的 UI/Bus 确定性测试 390/390（TestResults/suggestion-batch-core-full.log、TestResults/suggestion-batch-ui-full.log）。没有 schema 或实际用户库操作；此项是整理建议批处理，并未完成跨作品导入/资料应用的分类词及提供方身份预取，也没有以 SQL 数量代替规模计时、冷缓存或桌面验收。

### 人员保存跨进程竞争与未提交中断验证（2026-09-30）

- tests/Koukei.Data.Benchmarks 新增 --validate-credit-concurrency 模式，只在新建隔离目录创建 validation.db；两个独立子进程读同一个 Revision 后竞争同一作品的完整人员草稿，一成功、一 Conflict。分别强制第一/第二进程先提交的顺序测试亦通过，不依赖固定获胜进程。
- 第三个进程在 SavedChangesAsync（SQL 已执行、显式事务尚未 Commit）暂停，父验证进程只终止自己启动的该子进程。重新打开数据库核对作品 Revision/审计值、人物 ID/姓名、稳定 CreditId/角色/署名/顺序、字段来源和锁的完整快照，保持与中断前一致；失败草稿不遗留人物或关联。
- 最终同时竞争验证 TestResults/credit-cross-process-final.log，三轮重复同时竞争 TestResults/credit-cross-process-repeated.log，两种顺序 TestResults/credit-cross-process-orders.log，均 Passed=true。各有效完整报告确认 schema 合法、PRAGMA integrity_check=ok、foreign_key_check 无行。Release 工具构建通过（TestResults/credit-cross-process-build.log），没有生产代码/schema/用户数据库改动，因此未重复上一轮 Core 476/476、WinUI/Bus 390/390。
- 最初工具缺 Dtos 引用及误用了新库已移除的兼容状态字段，已修正。首次完整性检查连接未注册 koukei_search_key 导致失败，显式注册应用 SQLite 函数后重跑通过，不是忽略完整性错误。测试命令及范围记录在 tests/README.md。
- 本项是单作品人员聚合的真实独立进程竞争和未提交终止验证，不是百万关联压力、冷 OS 缓存、断电或资产/备份切换崩溃验收。报告的保存耗时包含工作进程内 JIT/查询/事务，排除进程启动及屏障等待，不作为隔离锁等待或 P95 性能目标证据；跨作品分类词/身份预取仍待完成。

### 评分来源批量读取与关联差异保存（2026-09-30）

- MetadataStore.ReplaceRatingsAsync 将逐来源 FirstOrDefaultAsync 改为一次集合查询；来源仍按已有精确名称身份复用，不改变唯一索引或大小写约定。输入继续裁剪空白、忽略空来源并保留同一批内忽略大小写去重规则。
- 更新已有 ItemRating 的值，保留共享来源 ID，仅增删发生变化的关系；明确空集合删除当前作品的评分关系，不删除共享来源或其他作品评分。全部继续处于既有资料保存事务内。
- 新行为回归使用 100 个来源验证一次字典查找、新旧来源复用、两部作品共享身份、重复来源、空值更新及明确清空；Core 相关专项 10/10（TestResults/rating-batch-core.log）。最终 Core 全量 476/476、WinUI 构建及排除 UIAutomation 的 UI/Bus 确定性测试 390/390（TestResults/rating-batch-core-full.log、TestResults/rating-batch-ui-full.log）。
- 本项完成单次作品资料更新的评分预取，不代表跨作品整批分类词或提供方身份预取完成；未修改 schema 或实际用户数据库，没有新增规模计时或桌面验收。

### 可见性非排除集合使用现有状态索引（2026-09-30）

- 首屏计数的非排除集合将 Availability <> Excluded 改为两个等价范围（小于或大于 Excluded），没有枚举白名单，也没有改变未知/负值状态的可见性。SQLite EXPLAIN 确认 MULTI-INDEX OR，两条分支均 SEARCH IX_MediaFiles_Availability，避免遍历全部 VersionParts 后逐条查文件。
- Core 可见性/卡片/游标专项 29/29（TestResults/visibility-range-core.log），覆盖 0/1/2、负值和未知值、缺失文件、混合版本、空版本及分页。WinUI 构建与媒体/合集相关 21/21（TestResults/visibility-range-ui.log）。
- 隔离 Release 报告 .benchmark/visibility-range/20260930T042535-00b5758f/results.json，Passed=true（TestResults/visibility-range-benchmark.log）。半数排除 P95 292.4 ms / 12 SQL，全部排除 208.7 ms / 1 SQL；合集首屏 274.7 ms、续页 293.0 ms。上轮报告对应 375.5/340.1/311.9/300.8 ms，本轮不能把合集波动归因于可见性改动，因为合集查询没有修改。近阈值场景仍缺稳定余量，不视为完整性能验收。
- 没有 schema/实际用户库操作，没有冷缓存/跨进程/真实文件或桌面结果。最后全量 Core 475/475、WinUI 构建及排除 UIAutomation 的确定性测试 390/390（TestResults/visibility-range-core-full.log、TestResults/visibility-range-ui-full.log）；其余计划继续未完成。


### 资料刷新任务游标与摘要 DTO（2026-09-30）

- MetadataStore.GetRefreshJobsAsync 删除偏移输入并返回 MetadataRefreshJobCard，按创建时间/ID 降序 Take+1；首屏计数，续页不重复计数，库范围及游标用途校验。只查询摘要字段，不读取任务实体、明细和关联媒体。
- IMetadataScraperBus.GetJobsAsync 直接切换为带 NextCursor 的 PagedResult，Data 类型不向 UI 暴露；当前没有页面直接消费这个历史接口，协调器测试替身同步切换。完整 GetJobAsync 仍读取明细，摘要字段与其映射保持一致。
- Core 专项 3/3（TestResults/metadata-jobs-cursor-core-final.log）：零实体物化、首屏 2 SQL/续页 1 SQL、续页 SQL 无 OFFSET、同时间戳降序、库范围隔离、非法游标、删除后终止。WinUI 构建及资料/协调器/接口边界 29/29（TestResults/metadata-jobs-cursor-ui-final.log），完整详情与卡片摘要 JSON 一致。首次 Bus 构建出现 Data/Bus PagedResult 名称歧义，已显式使用 Bus 类型。
- 隔离规模基准新增十万任务及十万真实 FK 明细关联，测量首屏/六万条后续页；报告 .benchmark/metadata-jobs-cursor/20260930T041905-cfc02b34/results.json，日志 TestResults/metadata-jobs-cursor-benchmark.log。任务首屏 P95 54.3 ms / 2 SQL / 90 KiB，六万条后续页 45.4 ms / 1 SQL / 81 KiB，两项达到 300 ms；仅为合成暖缓存。完整报告 Passed=false，既有排除文件与合集场景再次超标，不能宣称整体性能验收通过。本轮未重复全量或真实桌面，没有 schema/实际用户库操作。
- 当前整个 Koukei.Data 的源代码扫描已无数据库 Skip/OFFSET；剩余 Skip 为内存路径分批、业务去重及资产目录枚举。此证据不替代各入口规模、真实文件/冷缓存/跨进程及桌面验收；批量导入/资料应用预取优化仍待完成。


### 建议输入与整理历史游标切换（2026-09-30）

- MediaOrganizationSuggestionInputQuery 删除 Skip，新增独立用途与范围校验的 Cursor，按创建时间降序/ID 升序页键 Take+1，首屏计数，空页不读取明细；后台建议分析按 NextCursor 结束，不再累计偏移。明确作品 ID 与收件箱范围仍互斥。
- 修复建议输入忽略 IncludeAllPlayable 的问题，使用与收件箱相同的来源范围选择：用户请求全部可播放作品时已归组作品也进入分析，默认仍只取待整理候选。Core 新回归覆盖两种入口、多页同时间戳、指纹/父合集资料、范围拒绝及删除后结束；Bus 新回归验证 501 个同时间戳作品跨过内部 500 页边界，已归组作品任务记录完整且无网络调用。
- Data/Bus MediaOrganizationHistoryQuery 删除 Skip，新增用途/操作类型校验的 Cursor；保持创建时间和 ID 降序，仅首屏计数。历史视图使用 NextCursor，追加失败保留内容和游标，刷新撤除旧游标，离开页面取消请求并拒绝过期结果。覆盖同时间戳降序、操作类型隔离、非法/跨接口游标及删除后结束。
- 初轮建议输入 Core 44/44、WinUI 构建及整理/导入 160/160；历史加入后 Core 专项 46/46、WinUI 专项 160/160。最后用途校验、离开取消和 Bus 历史续页后 WinUI 构建及全量确定性 389/389（TestResults/organization-cursors-ui-full.log）；Core 首轮 469 项中 468 通过，物化观察测试触发 EF 超过 20 个内部服务提供方警告而失败。定制观察器测试关闭内部提供方缓存以隔离测试状态，生产配置不变；修复后 Core 全量 469/469（TestResults/organization-cursors-core-final.log）。
- 整理服务的收件箱、目标、建议输入和历史已没有数据库 OFFSET；残留 Distinct(...).Skip(1) 是内存业务去重判断。没有 schema/实际用户库变更，也未实测这些整理入口的十万条规模、冷缓存/跨进程或桌面交互。当前 Data/Services 扫描仍发现 MetadataStore.GetRefreshJobsAsync 的数据库偏移分页；其余 Skip 为内存文件批次/去重或资产目录枚举。资料刷新任务契约、批量查询与完整验收仍待继续。


### 整理目标游标与标量投影（2026-09-30）

- Data/Bus MediaOrganizationTargetQuery 删除 Skip 输入，新增 Cursor；按 ForcedSortName/SortName/Name 及 ID 稳定排序，Take+1 决定是否续页，首屏计数单独查询。游标绑定类型、库范围、未收录、父合集和搜索；空页不读取后续投影。
- 目标页只投影 ID、名称、类型、父季、编号、库收录和提供方身份，不再 Include 完整合集实体及自动加载版本/文件。物化拦截回归确认零数据库实体实例，保留多个收录库与身份资料。
- 整理目标/季搜索窗口、后台建议分析全部目标读取、导入预分析的未收录目标读取均改用 NextCursor；选择窗口对搜索变化取消旧请求，追加失败保留内容和游标，首次加载失败可用加载按钮重试，实体 ID 去重，不合并同名。常用首批下拉继续保留专用搜索入口。
- Core 整理/专辑/游标专项 38/38（TestResults/organization-target-cursor-core-final.log），覆盖强制排序名、同名 ID、零实体物化、503 个空专辑续页、非法/跨范围游标、删除后结束和已有跨库收录；WinUI 构建首次指出遗漏导入偏移调用，补齐后整理/会话/导入 159/159（TestResults/organization-target-cursor-ui-final.log），最终 Bus 目标游标回归及 WinUI 构建/专项仍为 159/159（TestResults/organization-target-cursor-ui-verified.log）。
- 没有 schema/实际用户库变更；未重复全量、规模计时或真实选择窗口滚动/错误/键盘验收。建议输入与历史记录偏移接口仍待撤除，其他既定剩余项不变。


### 整理收件箱与全选游标切换（2026-09-30）

- Data/Bus MediaOrganizationQuery 删除 Skip 输入，增加 Cursor；收件箱先读创建时间降序/ID 升序的标量页键，Take+1 判断续页，首屏独立计数，续页不重新计数。游标校验搜索、库/根/类型/置信度/问题/明确作品集合及展示范围，集合排序规范化。
- 整理页加载更多按 NextCursor 判断，刷新/筛选变化撤除旧游标并取消请求；追加失败保留内容和游标。仅显示已选/草稿时使用首屏作品集合快照，避免取消勾选或编辑草稿后续页换范围。“选择全部匹配项”共享新游标协议，不再累计偏移；取消只保留已完成页，恰好整页时也按游标结束。
- Core 整理专项 20/20（TestResults/organization-inbox-cursor-core-final.log），同时间戳/同名、分页顺序、范围拒绝和删除后终止覆盖。初次删除回归因 EF 自动包含导致 ExecuteDelete 翻译异常，测试显式关闭自动包含后通过。Bus 回归初次缺元数据 DI 注册，改用该套件现有完整注册后通过，WinUI 构建和整理/会话专项 33/33（TestResults/organization-inbox-cursor-ui-verified.log）；集合快照调整后旧静态契约仍匹配旧表达式而失败，已同步到新查询范围，最终 WinUI 构建及专项 33/33 通过（TestResults/organization-inbox-cursor-ui-final-contract.log）。
- 未修改 schema 或实际用户数据库；未重复全量、测量收件箱规模性能或进行真实桌面选择/取消/返回验收。建议输入、整理目标、历史记录仍有偏移接口，继续待完成。


### 可见性计数改为双集合查询（2026-09-30）

- 最终全量 Core 464/464、WinUI 构建与排除 UIAutomation 的确定性测试 387/387 通过（TestResults/visibility-set-count-core-full.log、TestResults/visibility-set-count-ui-full.log），覆盖人物/公司目录游标、最近打开 DTO 及可见性调整。真实桌面、跨进程/冷缓存和剩余业务入口仍待完成。

- 普通媒体列表首屏计数将“排除作品集合＋逐作品检查有效文件”改为“排除作品集合＋非排除作品集合”；相同事务可见性规则不变：无文件/空版本可见，至少一个非排除文件可见，所有文件被排除才隐藏。分页取卡片继续使用有界关联探测，不向所有查询套用全表集合扫描。
- 补充同作品同时关联排除和缺失文件、多页计数/顺序/结束验证，相关 Core 24/24（TestResults/visibility-set-count-core.log）。隔离 Release 基准报告 .benchmark/visibility-set-count/20260930T032715-cea07495/results.json，Passed=true；日志 TestResults/visibility-set-count-benchmark.log。全部排除场景 P95 239.1 ms / 1 SQL（上轮 326.0 ms），半数排除 298.8 ms / 12 SQL（上轮 246.7 ms），仅勉强达到 300 ms，不能宣称所有分布提速。查询计划确认第二分支为一次 LIST SUBQUERY，未保留逐作品关联查询。仅为合成暖缓存规模结果；没有 schema 或实际用户库变更。


### 人物/公司目录及公司选择器游标分页（2026-09-30）

- Data/Bus 的人物/公司目录请求删除 Skip 输入，增加 Cursor；目录按名称或直接关联作品数进行升降序查询，以排序名和 ID 处理并列，数据库 Take+1 判断续页。总数仅首屏查询，续页携带首屏计数快照；结束由 NextCursor 判断，不依赖过期总数。
- 游标绑定人物/公司类型、搜索、零作品可见性及排序；不允许跨查询复用。公司选择器接入 Cursor/NextCursor，搜索改变立即取消旧请求并撤除旧续页入口，追加失败保留候选及游标供重试，按实体 ID 防止重复显示；没有恢复独立人物/公司列表或侧栏入口。
- Core 专项 12/12，覆盖人物及公司四种排序、同名排序键、零作品记录、末页、删除后结束、非法游标与查询范围。最后 UI 搜索切换调整后 WinUI 构建及 Bus/页面契约专项 10/10（TestResults/credit-directory-cursor-ui-verified.log）。未重复全量或规模计时，尚无真实选择器键盘/滚动/错误重试桌面验收。
- 不改变 schema 或实际用户库。作品数/排序字段在分页中发生修改时不提供跨页快照一致性，与现有游标查询约定一致。整理收件箱等其余偏移入口、批量查询及跨进程/冷缓存验收仍待继续。


### 普通媒体卡片专用 DTO 与共享投影切换（2026-09-30）

- 新增 MediaLibraryCard、主文件/技术流/参与/图片字段 DTO 和 MediaLibraryCardQuery；普通搜索、相似作品、合集成员直接返回 DTO，删除旧 IncludeMediaLibraryDetails、LoadCardFileDetailsAsync 及实体图卡片读取。Bus 映射增加专用 DTO 路径，完整详情与导入的实体映射仍承担各自用途，没有将新 DTO 包装成实体图。
- 每批至多 400 个作品 ID：公共字段、版本/分段选取资料、主要署名、收录关系、祖先与图片均为标量投影；选定主文件后只读取其事实、技术流、可用附件及图片尺寸。保留默认版本/续播分段/无默认版本回退、手选图片优先、同名身份、各媒体署名和合集/季导航语义。
- 物化监测初测发现访问虚拟 MediaStreamInfo.Type 使 EF 实例化技术流实体，已改读 StreamType 鉴别字段；最终监测确认卡片查询零数据库实体物化、无跟踪。新旧完整 Bus 映射 JSON 对照覆盖视频/音频/字幕流、附件、署名、收录、续播及用户状态。全量 Core 455/455、WinUI 构建及确定性测试 385/385（TestResults/card-dto-core-final.log、TestResults/card-dto-ui-final.log）；专项 17/17（TestResults/card-dto-projection-fixed.log）。
- 最近打开随后接入同一卡片查询，用户状态读取不再 Include 全作品图；新增历史顺序、署名及排除文件回归。最终 Core 状态/文件查找/投影 20/20、WinUI 构建与版本/合集/播放 15/15（TestResults/card-dto-recent-core.log、TestResults/card-dto-recent-ui.log）。最近打开变更后未重复全量。
- 隔离规模报告 .benchmark/card-dto/20260930T031212-2bc47905/results.json，日志 TestResults/card-dto-benchmark.log。普通首屏 P95 44.4 ms / 12 SQL / 1169 KiB，六万条后续页 6.2 ms / 11 SQL / 1126 KiB；派生图片密集首屏 52.2 ms / 1820 KiB、续页 13.0 ms / 1767 KiB。报告 Passed=false：全部文件排除场景 P95 326.0 ms，超过 300 ms，其余测量场景达标。不能宣称本轮全部性能目标通过。仅为合成暖缓存；未修改 schema、用户数据库或图片。

### 普通媒体查询撤除偏移输入（2026-09-30）

- Data/Bus MediaLibraryQuery 移除 Skip，SearchAsync 不再生成 OFFSET；媒体列表与海报视图移除旧参数，返回的 PagedResult.Skip 仅报告已遍历数量。普通列表的续页判断改为 NextCursor，不再依赖游标缓存的旧总数，防止删除后的末页再次请求首页。
- Core 卡片/游标专项 22/22（TestResults/library-no-offset-core.log），额外删除末页记录回归及全部游标排序 8/8（TestResults/library-no-offset-deletion.log），覆盖旧总数仍为 5、剩余仅一条时正确结束。初次 WinUI 构建及相关专项 49/49；最终界面调整后的日志 TestResults/library-no-offset-ui-final.log。
- 没有 schema 或用户数据库操作。此次没有修改卡片返回实体契约，普通媒体专用 DTO 与其余业务分页入口仍未完成。
- 最终 WinUI 构建与相关专项 49/49 通过（TestResults/library-no-offset-ui-final.log）。本轮未重复全量测试或真实桌面检查。

### 派生缩略图密集分布规模验证（2026-09-30）

- 新增 50 万 LinkedImages 缩略图关联，分布于一万部作品、每部 50 个候选，复用一个已登记文件；在已有 50 万正式图片关联后执行。每页断言卡片只有一个 ImageIndex=0 的派生候选，首屏另验证路径解析。没有真实图片生成/解码。
- 完整隔离 Release 报告 .benchmark/derived-thumbnail-scale/20260930T023936-6f3a7829/results.json 的 Passed=true；日志 TestResults/derived-thumbnail-scale.log。派生密集首屏 P95 47.9 ms / 12 SQL / 10112 KiB，六千条后续页 26.3 ms / 11 SQL / 10038 KiB，所有既有场景亦达标。
- 中断工具调用后确认同一基准进程继续运行并取得完整报告，没有重复启动。此结果为移除普通 Skip 接口之前的代码，证明首图选择在合成暖缓存密集分布下达标；不证明冷缓存、真实文件或跨进程验收完成。

### 卡片派生缩略图按数据库排序取首图（2026-09-30）

- 普通列表、相似作品及合集成员的共享卡片查询仅读取一个具有文件引用的 Thumb，按 ImageIndex、ID 保持原选择顺序；无文件引用的候选不阻塞有效缩略图，正式资产优先级不变。完整媒体详情仍保留全部候选。
- 新增逆序插入十张有效候选及一个无文件候选的回归，验证卡片首图、解析路径、无跟踪与详情完整性。初次 Take(1) 被 SQLite 查询翻译拒绝，改用 NOT EXISTS；随后修正测试将无跟踪断言错误放在可跟踪详情读取后的问题。
- Core 卡片 15/15（TestResults/card-thumb-limit-core-verified.log），WinUI 构建与合集/版本 25/25（TestResults/card-thumb-limit-ui.log）通过。未做候选密集规模计时，不宣称延迟收益；普通媒体专用 DTO、桌面验收仍未完成，无 schema/用户库变更。

### 近期分页与详情调整完整回归（2026-09-30）

- 当前工作树全量 Core 452/452、WinUI 构建及排除 UIAutomation 的确定性测试 384/384 通过，日志 TestResults/collection-followup-core-full.log、TestResults/collection-followup-ui-full.log。覆盖近期导入目标分页、季分页、最大编号聚合和合集详情显式加载后的整体代码状态；不将静态界面契约视为真实交互验收。
- 普通卡片拆分依赖复核：MediaLibraryService.GetCardsAsync 仍返回实体图，MediaBusMapper.ToBusItem 同时用于列表、相似媒体、合集成员、文件导入返回、历史及详情摘要。专用 DTO 必须保留主文件/续播分段选择、附件与技术流、图片优先级、集合/季身份、媒体库收录及主要署名，不能只包装现有实体或裁掉调用方使用的字段。
- 本轮未修改生产代码或用户资料；普通卡片 DTO、冷缓存/跨进程与真实桌面验收仍未完成。

### 合集详情关闭无关自动包含（2026-09-30）

- GetAsync 关闭 AutoInclude，显式读取 Membership、图片文件 StorageRoot、正式资产、流派和标签；合集详情不再因模型自动包含而实例化版本、分段、版本状态或读取祖先导航。详情仍保留完整图片候选，专辑署名、时长和计数沿用既有独立查询。
- 在含版本记录的合集图片投影回归中增加物化监测，确认详情不创建版本对象且卡片/详情图片及摘要保持一致。Core 合集/投影 25/25（TestResults/collection-detail-loading-core.log），WinUI 构建与合集/专辑播放 19/19（TestResults/collection-detail-loading-ui.log）通过。
- 本轮没有规模计时，不宣称 P95 改善幅度；普通媒体卡片专用 DTO 仍未完成。未修改 schema 或用户库，桌面验收仍待进行。

### 新建季编号改为数据库聚合（2026-09-30）

- 合集详情 Data/Bus DTO 增加 MaximumSeasonNumber；仅剧集详情查询直接关联季的 MAX(IndexNumber)，空集合/全空编号返回 null，其他合集不执行该查询。页面使用详情快照生成建议编号，不再为新建季加载全部剩余卡片。
- 编号加一使用 long 中间值并限制在 1..int.MaxValue，避免整数溢出。建议值仍是详情读取时的快照，不是编号预留或唯一性约束。
- 新增 205 季、同名不同剧集、空编号、最高编号删除及空剧集回归。Core 合集专项 24/24（TestResults/season-max-core.log）；WinUI 构建与合集/公共接口专项 20/20（TestResults/season-max-ui.log）通过。无 schema 或用户数据库变更；没有重跑全量或实测桌面。

### 合集详情季列表补齐续页（2026-09-30）

- 剧集详情原来只读取前 200 个季，现按 60 项使用合集游标加载，并增加原生“加载更多”按钮，沿用现有本地化和主题。追加失败保留列表及游标，继续点击可重试；页面离开/刷新取消旧查询，旧请求不会提交结果。
- 新建季原先按已加载条目计算默认编号，现于用户主动新建时补齐剩余页后计算，避免分页后建议已有编号。读取失败不弹出带错误默认值的编辑框；并未增加数据库唯一季编号约束。
- 最终 WinUI 构建及合集/界面/提示条契约 90/90 通过（TestResults/season-section-cursor-final.log）。未执行真实桌面多页滚动、追加失败和新建季操作，也未重复全量 Core；本轮没有 Data/schema 或用户库变更。

### 导入目标选择器补齐分页（2026-09-30）

- 版本目标原来只返回前 100 项，关联视频归属只返回前 60 部电影与 60 个季，界面没有继续加载入口。现使用各自的 Cursor/NextCursor，每个来源每批 60 项，已结束的来源不会重新请求首页；候选按实体 ID 去重，同名不同实体保留。
- 新增加载更多与重试，复用现有中英文资源、原生按钮、InfoBar 和虚拟 ListView。搜索变化清空旧范围并取消请求，关闭对话框使旧代次失效；追加失败保留现有候选与游标，两个来源全部成功后才更新页面及游标。
- 专项 WinUI 构建及导入/合集/容器测试 112/112（TestResults/import-target-cursor-ui.log）。最终全量日志 TestResults/import-target-cursor-ui-full.log；真实对话框追加、双来源失败重试及键盘/窄窗尚未实测，不将既有契约测试视为完整交互证明。没有修改 schema 或用户数据库。
- 全量构建通过，384 项中 383 通过、1 项新增 InfoBar 样式契约失败；已补齐 KoukeiInfoBarStyle 与 Condition 语义，最终重新构建及受影响契约 76/76 通过（TestResults/import-target-cursor-ui-final.log）。修复后未重复整个全量套件。

### 十万广播单集 UTC 排序规模验证（2026-09-30）

- 隔离 Release 基准新增十万无文件广播单集，含两万空日期，以及表示同一 UTC 时刻的 UTC/-05:00 两种偏移。首屏断言空日期优先，六万条后的续页断言 UTC 时刻正确；锚点准备在计时外。
- 完整报告 .benchmark/radio-member-utc/20260929T194913-e47cca22/results.json，日志 TestResults/radio-member-utc-benchmark.log。广播首屏 P95 111.9 ms / 10 SQL，深页 88.3 ms / 9 SQL，均达到 300 ms 目标。对应分配约 26.5/58.1 MiB，仍有优化空间。
- 此结果仅覆盖合成无文件广播成员的暖缓存查询，不证明真实文件、全部剧集分布、冷缓存或桌面验收完成；未修改用户数据库。

### 成员日期排序按 UTC 时刻比较（2026-09-30）

- 新增六类成员的明确预期顺序与逐条续页验证，包含未知编号、同名记录、空日期、非空日期，以及同一时刻不同偏移量。初测发现广播/剧集/季三类失败：DateTimeOffsetToBinaryConverter 的存储编码不能直接作为 UTC 时刻排序键（TestResults/member-semantic-order.log）。
- 新增连接级确定性 koukei_utc_ticks 函数，使用现有 EF 转换器解码后返回 UTC ticks，仅在广播/单集成员查询生成时间键；原始日期及偏移量不改写，电影 DateOnly 顺序不变。成员游标版本升为 2，避免复用旧时间键语义。
- 六类边界测试最终 6/6（TestResults/member-semantic-order-fixed.log）。全量回归日志 TestResults/member-utc-core-full.log、TestResults/member-utc-ui-full.log；本轮没有修改 schema 或用户数据库，也未测量大量广播/单集的 UTC 排序性能。
- 最终全量 Core 451/451、WinUI 构建及确定性测试 384/384 通过。普通媒体完整 DTO、其他规模分布与桌面验收仍待继续。

### 撤除成员偏移接口并补充十万成员分布（2026-09-30）

- Data/Bus 的 MediaCollectionItemsQuery 移除 Skip，生产 GetItemsAsync 不再生成 OFFSET。既有盘号/曲号分页和删除后分页测试全部使用真实游标；返回的 Skip 仅表示已遍历数量。
- Core 合集/专辑规则/卡片专项 59/59（TestResults/member-no-offset-core.log），WinUI 构建及合集/专辑播放/版本/详情专项 32/32（TestResults/member-no-offset-ui.log）通过。
- 隔离 Release 基准在原有场景之后，将十万包含关系集中到同一合集，新增首屏和六万条之后的游标测量，并验证条目身份、总数和遍历数量。用于构造基准锚点的一次偏移查询在计时外，不属于生产接口。日志 TestResults/member-cursor-scale.log；无 schema 或用户数据库操作。
- 最终所有规模目标通过（.benchmark/member-cursor-scale/20260929T194056-b08ab4fa/results.json）：单个十万成员合集首屏 P95 108.8 ms / 13 SQL，六万条后续页 57.7 ms / 12 SQL，捕获续页 SQL 无 OFFSET。成员查询仍有临时排序；仅为电影合集合成暖缓存，不代替其他种类、冷缓存或桌面验收。

### 合集成员游标与播放遍历接入（2026-09-30）

- 新增成员游标及公共排序键，按合集种类保留原盘号/曲号、卷号、季集编号、日期、排序名及 ID 顺序。首次统计总数，后续页复用计数，以 Take+1 判断结束；游标绑定合集 ID、种类、搜索与 DirectMembersOnly，拒绝跨范围使用。
- 移除重复的 CreateOrderedMemberQuery 排序定义，成员筛选和排序键职责分开。首轮发现无用 DateTimeOffset 常量参与 SQLite 排序/比较不能翻译，现只为实际使用日期的媒体种类生成对应条件，继续全部由数据库分页。
- Bus 传递 Cursor/NextCursor，合集详情加载更多、媒体详情全量成员读取与 CollectionPlaybackLoader 改用游标；保留取消、失败重试、成员顺序及缺失文件计数，原生控件/主题未变。
- Core 相关专项 58/58（TestResults/member-cursor-core-final.log），补充六类逐条遍历、锚点删除、错合集及坏游标最终 2/2（TestResults/member-cursor-deletion.log）；WinUI 构建及合集/专辑播放/版本/详情专项 32/32（TestResults/member-cursor-ui.log）通过，包含 103 首跨盘歌曲的跨页播放队列及删除后刷新。
- Data/Bus 的成员 Skip 输入仍待撤除，规模基准与真实桌面仍待验证；普通媒体完整 DTO 仍未完成。没有 schema 或用户数据库修改。

### 普通卡片保留用户手选图片优先级（2026-09-30）

- 回归复现：普通卡片的数据库每用途筛选与 Bus 映射均忽略 IsUserSelected，较大 ImageIndex 的手选图片会被自动图片替代。两处现统一为手选优先，再按 ImageIndex/ID 稳定选择；列表仍只读取每用途一张，详情保留全部候选。
- 原无手选用例继续通过，新增手选高顺序图片回归在修复前失败（TestResults/card-selected-artwork-before.log）；修复后 Data 卡片/合集投影专项 15/15（TestResults/card-selected-artwork-core.log），WinUI 构建及确定性专项 38/38（TestResults/card-selected-artwork-ui-final.log）通过，覆盖封面、缩略图、背景及横幅与实体选择一致。
- 首轮筛选意外包含桌面自动化，启动遇到 Windows App Runtime REGDB_E_CLASSNOTREG，停止后明确排除 UIAutomation 重跑；该轮不能视为桌面通过。规模复核日志 TestResults/card-selected-artwork-benchmark.log。无 schema 或用户数据库修改，完整普通媒体 DTO、成员游标和桌面验收仍未完成。
- 隔离 Release 暖缓存规模目标全部通过（.benchmark/card-selected-artwork/20260929T193012-07a5d3dd/results.json）：50 万图片关联下首屏 P95 39.0 ms、深页 20.0 ms。此基准候选未设置手选标记，证明新增条件在既有密集分布下仍达标；手选正确性由专项回归验证，不外推真实图片解码或手选分布性能。

### 合集成员统一卡片读取（2026-09-30）

- 提取 MediaLibraryService.GetCardsAsync，普通媒体列表、相似作品与合集成员共用当前页身份读取。合集成员先按原语义顺序取得 ID，再读取卡片，不再在各条 split include 中重复成员筛选与排序。
- 合集成员不再加载全部人物职务、所有版本的技术流及全部候选图片；复用主要署名、选中文件技术流/可用附件、每用途首图与页内祖先规则。补齐此前成员卡片遗漏的附件读取，详情完整资料查询保持不变。
- 新回归验证合集/作品身份、作品署名、可用字幕、缺失字幕排除、无跟踪及详情仍保留全部人员/附件。Core 卡片/合集/专辑规则专项 56/56（TestResults/collection-members-card-core.log），WinUI 构建及合集/版本/分类/播放专项 41/41（TestResults/collection-members-card-ui.log）通过。
- 未重测规模性能，不宣称具体提速幅度。共享卡片读取仍返回实体图，普通媒体专用 DTO 和合集成员游标仍待完成；没有 schema 或用户数据库修改。

### 合集有效排序名与游标一致（2026-09-30）

- 合集原先忽略 ForcedSortName，排序表达式也与已有 IX_MediaItems_Kind_EffectiveSort_Id 不匹配。合集排序、卡片锚点和首字母筛选现在统一为 ForcedSortName → SortName → Name；季编号仍优先。合集成员内部排序未在此轮改变。
- 游标版本提升为 2，拒绝旧排序语义的游标；新增强制排序名反转自然顺序的升/降序、跨页和首字母筛选测试。Data 合集专项 27/27，最终游标/筛选专项 5/5（TestResults/collection-effective-sort-core.log、TestResults/collection-effective-sort-final.log），WinUI 构建及合集/分类专项 25/25（TestResults/collection-effective-sort-ui.log）通过。
- 无新增索引/schema 或用户数据库操作。规模复核日志 TestResults/collection-effective-sort-benchmark.log；普通媒体投影、合集成员分页及桌面验收仍待完成。
- 隔离 Release 暖缓存全部目标通过（.benchmark/collection-effective-sort/20260929T192139-b77318eb/results.json）：合集首屏 P95 164.4 ms、续页 146.9 ms，接近上一轮；不宣称整体提速。续页 EXPLAIN 确认按 IX_MediaItems_Kind_EffectiveSort_Id 的 ItemKind/表达式范围查找，主分页查询不再建立排序临时 B-tree；仅验证普通合集升序场景，季编号和其他排序未作同等规模测量。

### 撤除合集搜索偏移接口（2026-09-30）

- Data/Bus 的 MediaCollectionQuery 移除 Skip 输入，SearchAsync 不再生成 OFFSET；海报合集调用及旧分页测试切换到游标。PagedResult.Skip 仅报告已遍历数量，合集成员 MediaCollectionItemsQuery 属于另一接口，尚未切换。
- 更新专辑搜索和季列表回归，使用真实前页游标进入中间页与结束页；Data 合集/专辑规则/投影专项 42/42（TestResults/collection-no-offset-core.log），WinUI 构建及合集/分类专项 25/25（TestResults/collection-no-offset-ui.log）通过。
- 基准追加 200 个合集、100,000 条成员关系中的第 120 条之后续页，断言总数、成员计数及与前页无重复。日志 TestResults/collection-cursor-final-benchmark.log；未操作用户数据库或修改 schema，真实桌面操作和更大合集数量仍需验收。
- 隔离 Release 暖缓存全部目标通过（.benchmark/collection-cursor-final/20260929T191732-e30344fc/results.json）：合集首屏 P95 159.5 ms / 9 SQL，续页 146.6 ms / 8 SQL；续页无 OFFSET，也不重复合集总数统计。成员/播放计数仍正常执行。

### 合集游标分页与主要入口接入（2026-09-30）

- 新增带版本和查询范围校验的合集游标；Take+1 判断续页、后续页复用总数，以排序字段和 ID 锚点继续读取。季编号始终升序且空编号最后，编号相同再按指定字段/方向与 ID 排序；LastModified 使用既有 DateLastSaved 口径。
- Bus 传递 Cursor/NextCursor，海报/专辑列表、共享合集目标选择器、合集选择对话框及媒体详情季遍历改用游标。海报加载更多以 NextCursor 判断结束，避免删除记录后旧总数造成末页重复请求。沿用取消/错误处理、主题与原生控件，无新增视觉资源。
- Data 合集/投影/游标专项 25/25（TestResults/collection-cursor-core.log），覆盖全部排序方向、空值、同名、季编号、锚点删除、变更页大小和坏游标/错查询；新增 Bus 65 个同名合集的 60+5 续页验证。WinUI 全量日志 TestResults/collection-cursor-ui-full.log。
- 此阶段仍保留 Data/Bus 的 Skip 输入供现存偏移调用与测试，尚未撤除该契约；合集成员分页及只读首批入口另行收拢。未做游标规模基准或桌面滚动验收，没有 schema 或用户库修改。
- WinUI 构建及全量确定性测试最终 383/383 通过。

### 合集列表专用摘要投影（2026-09-30）

- 合集 SearchAsync 直接投影 CollectionCard 的展示字段，移除按页 ID 再加载 MediaItem 的阶段；筛选、排序与分页仍由数据库完成。图片查询只返回当前页的用途、选择顺序和路径，不再实例化媒体、文件、人物或图片资产实体。
- 正式图片路径由 ArtworkAssetStore 解析，保留手选优先、用途回退和缓存图片去重/最多四张规则；无自身图片时继续读取成员封面。详情维持完整查询，通过共用摘要映射保证字段一致。季父级、播放统计、专辑署名和时长继续使用原有身份及统计口径。
- 新增列表/详情图片对照和实体物化计数回归；合集专项 22/22，全量 Core 436/436（TestResults/collection-projection-core-full.log）、WinUI 构建与确定性测试 382/382（TestResults/collection-projection-ui-full.log）通过。规模基准日志 TestResults/collection-card-projection-benchmark.log。
- 此处完成的是合集列表投影，普通媒体卡片仍使用实体图；合集游标与真实桌面验收未完成。没有 schema 或用户数据库修改。
- 隔离 Release 暖缓存基准全部目标通过（.benchmark/collection-card-projection/20260929T190712-373fd4a9/results.json）：合集首屏 P95 163.3 ms、9 SQL、677 KiB；上一轮显式实体加载为 166.4 ms、10 SQL、2703 KiB。查询减少一条，分配下降约 75%；延迟接近，不宣称明显提速。

### 专辑时长数据库分组汇总（2026-09-30）

- GetAlbumFactsAsync 不再读取当前页专辑的每首歌曲时长并逐专辑扫描内存数组；数据库按直接专辑 ID 分组求和，只返回具有已知时长的专辑结果。保持既有单曲多版本/分段/流取最大时长语义，不引入父子关系推断。
- 先过滤未知时长再分组，保留已知零值与无资料的区别。新增多版本单曲 20/30 秒、另一曲 15 秒合计 45 秒，以及未知时长歌曲、零值专辑、全未知和空专辑回归。
- Core 合集专项 21/21（TestResults/album-duration-aggregate.log），WinUI 构建与合集 Bus/导航/选择契约 17/17（TestResults/album-duration-aggregate-ui.log）通过。本次未测量大量歌曲场景的 P95，不宣称延迟收益；无 schema 或用户库修改，完整专用 DTO/游标和桌面验收仍待完成。

### 合集卡片显式加载与规模验收（2026-09-30）

- 合集卡片关闭 AutoInclude，显式保留 Membership、图片文件 StorageRoot 与正式资产，移除摘要不使用的版本/分段、祖先及发现来源加载；季父级与缩略图路径仍由既有关系读取。
- 基准新增 200 个电影合集、100,000 条直接成员关系，首屏每项断言 500 个成员。首次暴露手写种子 GUID 小写与 EF 大写参数不一致，已修正隔离种子；首轮无有效合集性能结果，不用于前后比较。
- 最终隔离 Release 暖缓存全部目标通过：合集首屏 60 条 P95 166.4 ms、10 SQL、2703 KiB，捕获 SQL 不含 MediaVersions/VersionParts/MediaRoots（.benchmark/collection-explicit-loading/20260929T185813-c3a03b4e/results.json）。不代表冷缓存或真实图片解码性能，也不宣称相对前版提速。
- Core 合集专项 20/20（TestResults/collection-explicit-loading.log），WinUI 构建与合集 Bus/导航/选择契约 17/17（TestResults/collection-explicit-loading-ui.log）通过。没有 schema 或用户数据库修改；合集游标、专用 DTO 与桌面验收仍待完成。

### 合集列表先确定当前页身份（2026-09-30）

- 合集 SearchAsync 先按既有筛选和排序取得当前页 ID，再按 ID 加载图片与资料，避免每个 split include 重复整库筛选/排序；按原 ID 顺序组装结果，保留季编号优先、同名实体独立、分页及计数语义。两次读取间已删除的条目跳过，不凭名称替代。
- 新增同名剧集/季、倒序输入、父级/名称筛选、中间页和结束空页回归。Core 合集专项 20/20（TestResults/collection-page-keys.log），WinUI 构建与合集 Bus/导航/选择契约 17/17（TestResults/collection-page-keys-ui.log）通过。
- 此改动增加一次页 ID 查询，尚未测量整体延迟收益。合集仍使用偏移分页和实体资料加载，完整游标及专用 DTO 尚未完成；没有操作用户库或变更 schema。

### 卡片附件可用性下推到数据库（2026-09-30）

- 普通列表和相似作品的附件批量查询只读取 Available/Unmanaged 文件，匹配既有 Bus 展示规则；Missing/Excluded 等附件不再先物化后丢弃。详情仍读取完整附件，便于诊断和修复，不删除关系或文件。
- 新增所有文件可用状态、共享物理文件、普通列表/相似作品与详情对照回归；Core 卡片专项 12/12（TestResults/card-attachment-availability.log），WinUI 构建及 MediaVersionBusTests 7/7（TestResults/card-attachment-availability-ui.log）通过。
- 无 schema 或用户库操作。本次没有重新测量性能，不宣称延迟收益；完整卡片 DTO、其余游标入口及真实桌面验收仍未完成。

### 单集卡片保留直接季身份（2026-09-30）

- 回归复现单集卡片 CollectionId 正确但 SeasonId 为空：Bus 需要直接父级类型，原卡片只读取成员边，没有父级实体。现在仅对当前页 TvEpisode 的直接父 ID 去重批量查询，关闭父级自动包含，补全现有导航；非单集列表不增加该查询。
- 新增同名剧集/季以及同名两个单集测试，分别直接归属剧集和归属季。修复前明确失败在 SeasonId=null；修复后两者均指向正确剧集，只有归属季者具有对应 SeasonId，没有名称推断或实体合并，读取不附着实体。
- WinUI 构建及版本/分类/接口专项 16/16（TestResults/episode-card-parent-final.log），Data 卡片/分类专项 17/17（TestResults/episode-card-parent-core.log）通过。没有 schema 或用户数据修改，真实桌面导航与完整卡片投影仍待继续。

### 卡片祖先资料按页递归（2026-09-30）

- 卡片关系查询关闭隐式 AutoInclude，显式加载成员关系、版本状态、物理路径/发现来源等所需资料；祖先资料不再随各条 split query 重复连接 MediaRoots。只读卡片的祖先导航由 Data 内部填充，不新增存储字段或第二套权威层级。
- 祖先读取每批最多 400 个当前页 ID，通过参数化 json_each 限定递归起点，沿直接父关系读取终端祖先。保留 UNION 去重和“无父节点才是终端祖先”的既有语义，不扫描无关作品的包含链。
- 新增剧集→季→单集回归，验证直接父 ID、终端祖先 ID/类型/名称及无跟踪。显式加载阶段 Core 432/432、WinUI 构建与确定性测试 381/381 通过（TestResults/card-ancestry-core.log、TestResults/card-ancestry-ui.log）；最终限定递归起点后卡片/分类专项 17/17（TestResults/card-ancestry-final-tests.log）。
- 基准追加 200 个合集与 100,000 条包含关系，断言卡片仍有父级和祖先。读取全视图一次时首屏 P95 130.9 ms；最终页内递归降至 39.8 ms / 12 SQL，EXPLAIN 确认起点和递归均按 ChildId 索引查找。全部规模目标通过（.benchmark/card-ancestry-final/20260929T184326-a61640a0/results.json）。相比更早空层级库多一条显式祖先 SQL，不把空库比较当作层级收益。
- 没有 schema 或实际用户库修改。仍非完整卡片 DTO；更深层级规模、跨进程/冷缓存与桌面验收仍待继续。

### 图片卡片尺寸按主文件读取（2026-09-30）

- 复核发现 Bus 卡片映射读取 ImageInfo 宽高，但 Data 列表并未加载该导航，清空跟踪状态后图片尺寸丢失。当前页图片主文件现按 ID 去重、每批最多 400 个 ID 读取 ImageInfos，仅对图片实体执行，不为音视频页面增加该查询。
- 新增 Bus 回归：主图 3200×1800、备用版本 640×480，清空跟踪后查询卡片仍返回主图尺寸和文件 ID，且没有实体附着。WinUI 构建及版本/接口专项 8/8（TestResults/image-card-dimensions.log），Data 卡片专项 10/10（TestResults/image-card-core.log）。
- 没有 schema、UI 布局或实际用户库修改。本轮修正查询资料完整性，没有宣称性能提速；完整卡片 DTO、图片桌面展示和剩余规模场景仍待完成。

### 大量排除文件验收与空页短路（2026-09-30）

- 隔离基准新增 50% 和 100% 文件被排除的场景，断言可见总数分别为 50,000 和 0，空页无续页；场景完成后恢复隔离数据的原状态，避免影响后续基准。
- 初次发现全排除 P95 401.8 ms / 2 SQL 超过 300 ms 目标：已统计为零仍重复执行分页筛选。生产 SearchAsync 现在总数为零直接返回空页；普通非空分页保持不变。
- 最终 Data 可见性/游标/搜索专项 10/10，WinUI 构建及分类/接口 Bus 专项 9/9 通过（TestResults/empty-page-focused.log、TestResults/empty-page-bus.log）。测试初次用词命中混合作品的共享文件路径，改为唯一作品名后验证正确空结果。没有 schema 或实际用户库修改。
- 最终规模日志 TestResults/excluded-density-final.log。完整卡片投影、跨进程/冷缓存和桌面验收仍待继续。
- 最终全部目标达标（.benchmark/excluded-density-final/20260929T183414-033a5655/results.json）：一半排除 P95 202.4 ms，全部排除降至 236.7 ms / 1 SQL / 67 KiB；原全排除为 401.8 ms / 2 SQL。仅证明本合成暖缓存数据分布。

### 普通列表可见性计数优化（2026-09-30）

- 执行计划显示普通首屏 COUNT 对每部作品执行“无文件/存在非排除文件”两次关联探测。计数改为先构建涉及排除文件的作品集合，只有集合内作品才检查是否也有非排除文件；无文件作品继续可见。显式 Availability 筛选保持原逻辑。
- 新增行为测试覆盖无版本、空版本、仅缺失、全部排除及排除/可用混合版本，并同时验证总数与结果、显式排除筛选。Core 431/431、WinUI 构建与确定性测试 380/380 通过（TestResults/media-visibility-core.log、TestResults/media-visibility-ui.log）。
- 首轮把集合策略用于所有查询，首屏从约 189 ms 降至 51.3 ms，但深页从约 12 ms 增至 31.8 ms；执行计划显示每页重复扫描文件表。因此最终只在 COUNT 使用集合策略，分页保留相关索引探测。最终基准日志 TestResults/media-visibility-final.log；没有新增 schema 或修改用户库。
- 最终全部目标通过（.benchmark/media-visibility-final/20260929T182928-d460c56b/results.json）：普通首屏 P95 45.4 ms、深页 22.5 ms，图片密集首屏 38.1 ms、深页 18.4 ms。首屏收益明确；普通深页虽恢复原 SQL/索引计划，本轮仍高于先前约 12 ms，不宣称深页提速。该合成库排除记录稀少，大量排除文件分布仍需补充测量。

### 搜索由 FTS 驱动实体回查（2026-09-30）

- 执行计划确认原搜索从实体表扫描，再逐行按 rowid 查 FTS，人物候选查询没有有效发挥 trigram 筛选。Match 改为 FTS 表 CROSS JOIN 实体表并以 rowid 相等回查，固定搜索表先筛选；保留参数化输入、来源白名单、规范化和短词/字面通配符 instr 分支。
- 搜索及人物候选专项通过；规模报告 .benchmark/search-driver/20260929T182156-7c4381ff/results.json 全部目标达标。人物候选首屏 P95 85.3 ms / 4 SQL，深页 16.0 ms / 3 SQL，相比游标基线 252.4/99.9 ms 明显降低。EXPLAIN 为 search VIRTUAL TABLE INDEX 0:L0 后接 source INTEGER PRIMARY KEY(rowid=?)，不再对每个实体执行 FTS rowid 探测。
- 普通媒体搜索本轮未见明显提速，不将候选收益外推到所有查询。仍为隔离合成暖缓存；无 schema 或用户数据修改。完整回归日志 TestResults/search-driver-core.log、TestResults/search-driver-ui.log。
- 最终 Core 430/430、WinUI 构建与确定性测试 380/380 通过。

### 人物候选查询的执行计划复核（2026-09-30）

- 实测“先选 ID、再加载候选资料”的两阶段查询：候选首屏/深页 P95 250.5/99.6 ms，与原来的 252.4/99.9 ms 接近，但多一次 SQL、约 60 KiB 分配。因此撤回这一拆分，没有把无收益实验保留为生产优化。
- 最终只提前移除 Take+1 的额外候选，再构造本页人物 ID 集合；代表作品和来源身份查询不再包含用于判断下一页但不显示的人。查询条数保持原结构，分页排序、计数与游标不变。
- 两阶段实验报告保留在 .benchmark/candidate-page-projection/20260929T181908-e0cb7785/results.json，仅供比较，不代表最终代码。实验期间 Data 专项 13/13、WinUI 构建与 Bus/接口专项 15/15 通过；撤回额外查询后最终 Data 专项 13/13（TestResults/candidate-lookahead-final.log）。未将测量波动描述为提速；其他既定优化继续未完成。

### 人物关联编辑器候选游标分页（2026-09-30）

- IMediaCreditAssociationBus.SearchPeopleAsync 与 Data 候选接口撤除 skip 输入，改为可空 cursor；按有效排序名及 ID 续页，数据库 Take+1 判断结束，后续页复用首次总数。游标绑定规范化搜索文本并校验版本、格式、长度与身份，复用现有姓名表达式索引。
- 编辑器加载更多改用 NextCursor，不再以已显示数量执行 OFFSET；搜索变化清空游标，追加失败保留原候选与游标，沿用取消旧请求、原生虚拟列表、主题及焦点逻辑，没有新增视觉资源。PagedResult.Skip 仅作已显示数量信息。
- Data 专项 13/13，覆盖同名/孤立人物、分页、删除锚点后续页、变更页大小、错搜索与坏游标；Core 全量 430/430、WinUI 构建与确定性测试 379/379 通过。随后新增 Bus 两页游标传递与去重验证，关联及接口专项 15/15（TestResults/candidate-cursor-bus-final.log）。日志前缀 TestResults/candidate-cursor-*；没有 schema 或实际用户库修改。
- 规模基准新增 6,000 条之后的候选游标场景。实际桌面候选滚动、错误重试与键盘操作仍未实测，其他入口及卡片专用投影仍待继续。
- 隔离 Release 规模基准全部目标通过（.benchmark/candidate-cursor/20260929T181559-24092d99/results.json）：候选首屏 P95 252.4 ms / 4 SQL，6,000 条之后 P95 99.9 ms / 3 SQL / 493 KiB。深页不再执行 OFFSET 或重新统计候选总数；仍为合成暖缓存结果。

### 人物关联的真实双写者竞争验证（2026-09-30）

- 新增 CreditConcurrentWriterTests，使用隔离文件库、WAL 和两个独立 DbContext/线程任务。屏障确保两个编辑器先读到同一 Revision，再同时提交各自的新人物与演员/导演两条关系；运行三轮，任意一方都可以获胜。
- 每轮要求恰好一个完整成功、另一个收到业务 Conflict；另查数据库确认 Revision 只增加一次、两条关系和作品署名全部属于获胜者、People 用户来源与锁存在、失败方新人物没有遗留。
- 专项 3/3 通过（TestResults/credit-concurrent-writers.log）。本轮只新增确定性竞争回归，没有生产代码、schema 或实际用户库修改，未重复 WinUI 构建。仍未覆盖跨进程多写者、持锁超时、断电恢复或所有业务聚合的竞争路径。

### 独立连接写入期间的列表规模验证（2026-09-30）

- Release 基准在十万媒体/百万人员关联/五十万图片关联的隔离库中增加两个读写并行场景。后台独立 WAL 连接每隔 20 ms 对 UserMediaStates 执行一次自提交更新，前台分别测量首屏和图片密集区游标页；没有使用同一个 DbContext 并发操作。
- 结束后核对成功提交次数与数据库 PlayCount，要求多次提交；任何写异常或计数不符都会使基准失败。报告记录写入 P95/最大耗时，并注明这是语句执行及提交总耗时（含可能的等待），不是独立锁等待测量；并发场景内存分配为全进程，包含后台写入。
- 最终全部目标通过（.benchmark/concurrent-cards/20260929T180755-6c2445da/results.json，TestResults/concurrent-cards-benchmark.log）：并发首屏 P95 187.7 ms，游标页 19.1 ms；后台 137 次提交全部匹配，写入 P95 0.9 ms、最大 1.9 ms。无写入异常。
- 本轮只改基准，未修改生产代码或用户数据库。该结果只覆盖单进程双连接的一读一写暖缓存场景，不证明多写者竞争、跨进程、冷缓存、断电恢复或实际桌面验收完成。

### 图片密集数据的规模验收（2026-09-30）

- Release 基准增加 500,000 条正式图片关联，覆盖排序靠前的 10,000 部作品，每部五用途各十个候选。使用共享资产刻意隔离关联查询开销，不生成或解码真实图片；所有数据仍在新建隔离目录。
- 新增首屏和 6,000 条之后的游标页场景，后者仍处于图片密集区。每次测量强制检查每卡四张图且顺序为零，防止缺失结果导致虚假提速；现有 SQL、内存、P95 和执行计划报告继续保留。
- 首轮首屏 P95 186.4 ms / 11 SQL / 8894 KiB；EXPLAIN 确认按 ItemId 使用 IX_MediaArtwork_ItemId_ImageType_ImageIndex，候选排除按 ItemId/ImageType/ImageIndex 范围查找。最终增加深页场景后的日志为 TestResults/artwork-scale-final.log。本轮仅扩充基准，没有改动生产代码或实际用户数据库，未重复 WinUI 全量测试。
- 最终全部基准目标通过（.benchmark/artwork-scale-final/20260929T180520-2299bd16/results.json）：图片密集首屏 P95 184.4 ms / 11 SQL / 8883 KiB，深页 19.3 ms / 10 SQL / 8854 KiB。仅证明合成暖缓存关联查询，真实图片解码、冷缓存及并发写仍未覆盖。

### 卡片正式图片按用途选取首张（2026-09-30）

- 卡片正式图片查询在 SQLite 中以 NOT EXISTS 选择每种用途按 ImageIndex/ID 排序的首张，只加载 Primary、Backdrop、Thumb、Banner；Logo 与后续候选不进入卡片图。详情查询保持完整图片列表，缺失物理图片不解除资料关联。
- 派生图片关联只加载 Thumb，Bus 的派生缩略图选择补充 ID 稳定排序。仍读取现有缩略图候选，以保留路径回退语义。
- 新增 15 张正式图片（五用途各三张）的回归：卡片仅含四张，资产路径正常解析，详情仍含 15 张；卡片专项 10/10 通过（TestResults/card-artwork-focused.log）。初次查询因 SQLite 不支持 APPLY 已替换为 NOT EXISTS；测试中的重复 ImageIndex 被现有唯一约束正确拒绝，已使用合法不同顺序数据。
- 全量日志为 TestResults/card-artwork-core.log、TestResults/card-artwork-ui.log。没有数据库结构、资料或 UI 修改；专用卡片 DTO 与桌面验证仍待继续。
- Core 427/427、WinUI 构建与确定性测试 379/379 通过。隔离规模基准全部目标通过（.benchmark/card-artwork/20260929T180143-9a094981/results.json），普通首屏 P95 199.4 ms、深页 12.0 ms、相似作品 218.5 ms。此基准不是多图片分布测试；图片减量由专项证明，不据此宣称实际图片库提速幅度。

### 卡片署名按媒体类型精确查询（2026-09-30）

- 将三类候选职务预筛选进一步限制为媒体类型对应的主要职务：专辑 AlbumArtist，书籍/有声书及其系列 Author，其余沿用既有 Artist 投影。过滤在 SQL 中完成，避免加载同一作品的其他署名候选。
- 新增七种媒体类型的关系与展示一致性测试，所有候选角色同时存在时仅加载主要职务，保留 CreditedAs；详情仍含全部四种职务（含 Narrator）。专项 9/9 通过（TestResults/card-primary-role-focused.log）。不改变身份、关系、资料编辑或数据库结构。
- 全量日志：TestResults/card-primary-role-core.log、TestResults/card-primary-role-ui.log。专用卡片 DTO 和真实桌面验收仍未完成。
- Core 426/426、WinUI 构建与确定性测试 379/379 通过。隔离十万媒体/百万关联 Release 暖缓存基准全部目标通过（.benchmark/card-primary-role/20260929T175548-b7e77b68/results.json）：首屏 P95 187.9 ms、深页 11.5 ms、相似作品 215.5 ms；与上一轮接近，不能将小幅波动认定为进一步提速。此次类型一致性由七类专项测试验证，真实多媒体分布与桌面验收仍待进行。

### 卡片人员查询按署名职务预筛选（2026-09-30）

- 普通列表与相似作品在数据库中只加载 Artist、AlbumArtist、Author 三种署名候选关系；最终显示仍使用既有 MediaCreditProjection，按媒体类型选取主要职务，保留作品署名、顺序和人物 ID 去重语义。演员、导演等非署名职务不再随卡片读取。
- 专项测试覆盖同一人物同时具有艺人和演员记录：卡片只加载署名关系、相似作品同样筛选，详情仍保留两条关系；原有同名作品、共享人物/文件和无跟踪验证继续通过（TestResults/card-credit-focused.log）。
- 本次不改变演职员详情、编辑器或数据库内容。仍加载署名候选实体，尚不是完整卡片专用 DTO；全量日志为 TestResults/card-credit-core.log、TestResults/card-credit-ui.log。
- Core 419/419、WinUI 构建与确定性测试 379/379 通过。十万媒体/百万关联 Release 暖缓存基准全部目标通过（.benchmark/card-credit/20260929T175117-0e10823f/results.json）：普通首屏 P95 192.8 ms / 6565 KiB，深页 11.9 ms / 6518 KiB；上一轮为 214.3/24.1 ms、12172/12116 KiB。本数据集以演员关联为主，本次收益包含剔除这些非署名关系，不能外推为音乐/书籍库同等提速。没有真实桌面验收结论。

### 卡片附件限定到选中文件（2026-09-30）

- 普通列表、相似作品不再包含全部版本/分段的附件图。与技术流共用当前页选中文件 ID，去重并分批读取附件；附件只显式包含物理文件和存储根，避免自动加载发现来源等无关状态。
- 专项验证续播分段字幕、清除续播后首段字幕、未选中分段不加载附件，以及详情仍包含全部分段的流和附件（TestResults/card-attachment-focused.log）。保持按文件绑定附件、稳定关联 ID 和顺序，不修改数据库内容或 UI。
- 卡片仍需继续收敛到专用投影；本次只移除未选中文件的附件加载，没有声称整体卡片查询完成。全量验证日志：TestResults/card-attachment-core.log、TestResults/card-attachment-ui.log。
- Core 419/419、WinUI 构建与确定性测试 379/379 通过。此次未重新测量规模性能，也未进行真实桌面播放/附件切换验收。

### 卡片技术流按选中文件批量读取（2026-09-30）

- 普通列表和相似作品取消整图包含所有版本/分段的 MediaStreams，改为本页选中文件 ID 去重后分批读取（每批最多 400 个 ID）。续播分段优先，缺少续播选择时遵循默认版本、分段顺序及 ID；Data 与 Bus 共用 GetPrimaryFile，避免显示与取数选择不一致。
- 详情和播放的完整技术流查询保留。新增行为测试验证多版本、多分段、续播与清除续播后的首段选择，以及未选择文件无流加载、无实体跟踪；共享文件/人物身份测试同时通过（TestResults/card-stream-focused.log）。
- 这仍是卡片投影之前的减量：版本、附件和人员实体仍会读取，不能视为专用卡片 DTO 完成。没有 schema 或 UI 变更，没有操作用户数据库。
- Core 419/419、WinUI 构建与确定性测试 379/379 通过（TestResults/card-stream-core.log、TestResults/card-stream-ui.log）。十万媒体/百万关联 Release 暖缓存基准全部目标通过（.benchmark/card-stream/20260929T174302-aaa0e583/results.json）：普通首屏 P95 214.3 ms、深页 24.1 ms、相似作品 218.4 ms；SQL 数量仍 11/10/13。现有规模数据不代表真实多版本分段分布，不能据此宣称多版本场景提速幅度；减少非选中文件流加载由专项行为测试证明。

### 属性窗口按文件身份读取技术资料（2026-09-30）

- 新增 IMediaFileBus.GetTechnicalDetailsAsync，按物理文件 ID 读取当前存储根与技术流，不推断作品归属；Data 禁止自动包含，不加载元数据快照、发现来源、附件或作品关系，也不向上下文附着实体。
- 媒体库卡片 ViewModel 保留文件 ID，刷新快照同步该身份。属性窗口按需读取技术资料，音频歌词偏好直接使用文件 ID，不再加载整部作品详情来寻找文件。路径展示、探测回退和歌词路径查询使用本次读取的位置，文件大小优先使用当前物理记录。
- 新增 Data 与 Bus 回归，覆盖独立文件、指定流、无作品身份推断、缺失 ID、非法 ID 和无跟踪读取。最终验证见 TestResults/file-technical-core-final.log 与 TestResults/file-technical-ui-final.log。
- 最终 Core 全量 418/418、WinUI 构建与确定性测试 379/379 通过。
- 本阶段只拆分属性操作取数，普通卡片仍携带技术流及附件，尚未完成卡片专用投影。没有主题或布局修改，没有操作实际用户数据库；桌面重定位后打开属性窗口的实测仍待完成。

### 媒体卡片页内身份复用（2026-09-30）

- 普通媒体列表与相似作品结果的只读加载改为独立查询范围的身份解析，共享文件/人物不再在同一结果图里产生多个实体实例。保持作品 ID、人员参与记录和现有附件/探测/播放字段，不附着到应用 DbContext 的 ChangeTracker。
- 新测试验证四部同名作品共享文件与人物时，作品及角色各自独立，文件和人物实例页内复用；相似结果也覆盖，读取后无实体跟踪（TestResults/card-identity-focused.log）。
- 十万媒体/百万关系的 Release 暖缓存基准全部通过（.benchmark/card-identity/20260929T172538-ed1be9d8/results.json）：普通首屏 P95 214.4 ms / 12223 KiB，深页 27.8 ms / 12180 KiB，相似作品 221.0 ms / 2888 KiB。分配小幅下降，SQL 数量仍 10–11/13 条，不能视为卡片专用投影完成。
- 全量验证日志 TestResults/card-identity-core.log、TestResults/card-identity-ui.log。当前卡片契约仍提供文件流、附件及探测状态，下一阶段需同步拆分操作取数和卡片投影，不能直接删除这些数据。没有 schema、UI 或实际用户资料变更。
- 最终 Core 417/417、WinUI 构建与确定性测试 378/378 通过。

### 待处理偏移契约撤除（2026-09-30）

- 两类 Data SearchAttentionAsync 均移除 skip 参数和 OFFSET 分支，Bus、测试及规模基准调用全部切换为锚点。生产接口不再保留偏移兼容路径；PagedResult 的公共计数字段继续服务其他查询，未借机修改无关接口。
- 组织/文件专项 3/3（TestResults/attention-no-offset-focused.log），包括非首屏范围、同时间同名称、跨分组及删除锚点；基准 Release 构建通过（TestResults/attention-no-offset-benchmark-build.log）。历史偏移性能保留在先前报告中，当前基准仅在测量外准备锚点时使用一次偏移投影。
- 全量验证日志 TestResults/attention-no-offset-core.log、TestResults/attention-no-offset-ui.log。没有 schema、页面布局或实际用户库变更；真实桌面与剩余媒体列表查询优化仍待完成。
- 最终 Core 416/416、WinUI 构建与全量确定性测试 378/378 通过，包含补充 Unicode 排序回归。当前普通媒体列表仍存在人员、文件流及附件的整图加载，是后续专用投影优化的实际剩余项。

### 待处理 Bus 与页面游标接入（2026-09-30）

- 公共 MediaAttentionQuery 移除 Skip 输入，改为 Cursor、默认 60 条。游标绑定规范化搜索和分组，校验格式、长度、锚点及计数；仅缓存只读计数，不作为写权限或实体身份依据。改变查询必须重新从首屏加载。
- Bus 向两个来源传递同一个全局锚点，每类最多读取 Take+1 条，排序合并后以实际展示的末项生成下一游标；后续页复用各分组首屏计数。移除 Skip+Take 前缀重读循环，用额外一条检测结束，删除锚点后不重复或遗漏剩余记录。PagedResult.Skip 仅为已展示数量，不参与数据库偏移。
- 待处理页每批 60 条，原生 ListView 底部复用“加载更多”文字按钮；追加失败保留条目及游标，刷新/筛选从首屏重新开始，关闭/离页取消。续页使用已加载列表的搜索条件，不把尚未提交的输入误用到旧游标。沿用现有主题、虚拟化、多选和操作入口，没有新增视觉 token。
- Bus 专项及接口边界 7/7（TestResults/attention-cursor-focused.log），首轮 WinUI 全量 377/377。最终日志 TestResults/attention-cursor-core.log、TestResults/attention-cursor-ui-final.log，新增跨分组连续页、搜索/分组不匹配、非法游标、删除锚点及改变批大小覆盖。实际桌面主题、焦点、窄窗及真实大量数据滚动仍待验收；未操作实际用户库。
- 最终 Core 416/416、WinUI 全量 377/377。复核发现 UTF-16 Ordinal 与 SQLite UTF-8 BINARY 对补充平面字符排序不同，Bus 合并已按 Unicode 标量比较，避免续页跳过条目；新增 U+E000 与 U+10000 的逐页测试，最后待处理/边界专项 8/8（TestResults/attention-cursor-unicode-final.log）。Data 的偏移参数目前仅用于对照基准及测试，生产待处理 Bus 已不使用偏移；后续仍需清理这一阶段性查询契约。

### 待处理跨分组续页基础（2026-09-30）

- Data 两类待处理查询新增共享锚点（时间降序、规范化名称、分组、ID），按全局顺序判断是否位于锚点之后。文件分组在前、整理分组在后，同名同时间也不吞掉另一分组；锚点不需要仍存在于数据库。
- 续页可复用首屏总数，不执行 COUNT；不允许锚点与非零偏移并用，零偏移路径也不生成 OFFSET。保留当前生产调用的偏移参数作为分阶段切换中的现状，Bus 与页面尚未完成游标切换，不能视为端到端完成或永久兼容方案。
- 专项 3/3（TestResults/attention-anchor-focused.log），覆盖跨分组同键、删除锚点、结束页及无 COUNT/OFFSET；新增基准对比六万条后的偏移和锚点读取。全量日志 TestResults/attention-anchor-core.log、TestResults/attention-anchor-ui.log。没有 schema、页面布局或实际用户数据库变更。
- 最终 Core 416/416、WinUI 构建与确定性测试 377/377。十万媒体/百万关系/十万待处理文件基准全部通过（.benchmark/attention-anchor/20260929T170938-c9ef6bdd/results.json）：偏移六万条 P95 26.3 ms / 2 SQL，锚点续页 6.9 ms / 1 SQL / 144 KiB。EXPLAIN 为 SEARCH USING IX_MediaFiles_AttentionOrder 的范围查找；仍是合成暖缓存且仅 Data 续页测量，生产页面尚未切换。

### 待处理文件排序索引（2026-09-30）

- 新增 AttentionFileOrderIndex 增量迁移：以 COALESCE(LastProbeAt, DateDiscovered) 降序、规范化 FileName、ID 建立表达式索引，只包含未排除且非 Pending 的文件。原有是否关联/探测失败的业务筛选保持不变；没有把索引成员等同于全部待处理文件。
- schema 自检纳入索引名称和完整表达式/条件定义；测试捕获 EXPLAIN 确认索引使用，兼容带数据升级。专项 15/15，Core 全量 415/415、WinUI 构建与确定性测试 377/377（TestResults/attention-index-focused.log、TestResults/attention-index-core.log、TestResults/attention-index-ui.log）。
- 使用相同十万媒体、百万关联、十万待处理文件重跑 Release 暖缓存基准（TestResults/attention-index-benchmark.log），与上一轮保存的排序计划及分配对照。实际用户库未操作；统一游标、冷缓存/竞争写和桌面验收仍待完成。
- 全部基准通过（.benchmark/attention-index/20260929T170357-22324aba/results.json）：首屏 P95 14.1 ms / 157 KiB，偏移六万条 P95 25.1 ms / 160 KiB，均为 2 SQL；上一轮分别 48.0/78.8 ms、约 31411 KiB。EXPLAIN 确认分页前扫描排序索引而非建立全量排序 B-tree，外层仅排序已选中的当前页。COUNT 仍扫描，深页仍有 OFFSET；不把本次收益当作游标改造完成。

### 文件待处理投影与十万文件基准（2026-09-30）

- 文件待处理查询改为 MediaFileAttentionItem，直接投影名称、定位、探测状态/错误/证据及时间，不再物化 MediaFile 或读取哈希、物理身份、大小和内容修订。作品所有者原已在数据库聚合，保持两条批量 SQL 的关联查询。
- Core 全量 415/415、WinUI 构建与确定性测试 377/377（TestResults/file-attention-projection-core.log、TestResults/file-attention-projection-ui.log）。专项验证 60 条 DTO、零文件实体、无无关物理列，并保留真实路径及失败状态。
- Release 基准在既有普通查询测量后，将隔离库十万文件设为 Failed，增加待处理首屏与偏移六万条的场景；全部目标通过（.benchmark/attention-files-projection/20260929T165847-7ef70d1f/results.json）。两者均为 2 SQL，P95 分别 48.0 ms / 78.8 ms，但每次最大分配约 31411 KiB，不能因延迟通过就视为优化完成。
- 保存的 EXPLAIN 显示分页前扫描 MediaFiles 并建立排序临时 B-tree，规范化文件名函数参与每条候选排序。下一步需针对排序索引及统一游标继续优化；这次结果仍只是合成暖缓存，不包含竞争写、真实文件解码或桌面操作。未修改实际用户库。

### 整理待处理列表专用投影（2026-09-30）

- SearchAttentionAsync 不再调用完整收件箱资料加载器，新增职责明确的 MediaOrganizationAttentionItem，只返回身份、名称、主文件路径、时间、类型和首个建议的展示字段。Bus 直接映射待处理条目，不再借用缺字段的完整资料 DTO。
- 每页三条 SQL：计数、带主文件路径的当前页投影、当前页每项首个建议。建议用数据库分组窗口选择，不将一项的全部候选加载到内存；SortOrder/Confidence 相同时加入 ID 稳定选择。没有加载人物、文件流、附件、简介、资料快照或整理编辑指纹。
- 专项通过后增加 SQL 与物化断言：两页六条 SQL，零 MediaFile 实体，查询不含 Overview/ItemPeople/MediaStreams/MediaFileMetadataSnapshots；保留主文件路径、低置信度和分页结果验证。全量日志 TestResults/attention-projection-core.log、TestResults/attention-projection-ui.log。
- 仍待完成统一游标、文件分组专用投影及规模查询计划验证；“全部”深页暂时仍取各分组 Skip+Take 候选。没有 schema、UI 布局或实际用户资料改动。
- 最终 Core 全量 415/415、WinUI 构建与全量确定性测试 377/377 通过，包含跨分组合并分页对照。

### 整理待处理判定与跨分组有界合并（2026-09-30）

- 将整理待处理筛选放入 Data 查询，复用收件箱候选、结构冲突与已处理判定。严格保留按 SortOrder、Confidence 排列的首个建议语义，没有改用所有建议的最高置信度。摘要现在两个分组均为数据库计数，不加载完整作品或文件图。
- 整理分组按资料更新时间、规范化名称和 ID 在数据库选页，再只加载当前页。名称及主文件路径支持规范化搜索；不会用其他版本路径匹配主文件展示。专项覆盖独立作品、首个 None/后续 High、已处理记录、全角名称、中文主文件路径和分页。
- “全部”列表改为从各分组最多读取 Skip+Take 条候选后合并，首屏不再读取所有问题；没有简单截断一个分组而漏掉另一组的候选。数据库保存准确总数。尚未变成统一游标，深页读取仍随 Skip 增长，整理页结果仍有完整详情投影，继续属于剩余优化。
- Data 专项通过（TestResults/attention-organization-core-focused.log），WinUI 构建及全量确定性测试 376/376（TestResults/attention-bounded-ui.log）。跨分组分页对照及移除 Bus 重复筛选后专项日志为 TestResults/attention-bounded-bus-final.log；Core 全量日志为 TestResults/attention-bounded-core.log。没有 schema 或实际用户库改动，尚无待处理规模性能或桌面验收结论。
- 最终 Core 全量 415/415、待处理 Bus 专项 5/5 通过；跨分组用例验证 24 条混合结果的连续八页与完整排序及摘要一致。

### 待处理文件分组的数据库分页（2026-09-30）

- “文件问题”分组由 Data 完成筛选、计数、探测时间/规范化名称/ID 排序和分页，只对当前页查询作品所有者。搜索复用文件路径 FTS，中文短搜索及百分号等按字面匹配，名称兼容规范化大小写和全角。文件统计不再读取文件对象；“全部”摘要也改为文件数据库计数加整理问题数量。
- 保留现有待处理页面接口和操作语义，重试/排除仍走原事务及变更通知；所有分组的搜索与名称排序统一规范化，避免分组页和汇总结果不一致。未新增 UI 或 schema。
- 新 Data 用例用 241 条失败文件验证第 181–240 条只物化 60 个文件、两条 SQL、过滤待探测/已排除文件、不加载文件流，计数为一条 SQL 且零文件物化。专项通过；UI/Bus 全量 376/376（TestResults/attention-files-ui.log）。补充跨视图全角搜索一致性后重跑待处理专项，日志 TestResults/attention-files-bus-final.log；Core 全量日志 TestResults/attention-files-core.log。
- 仍有明确剩余：整理问题及“全部”列表会全量汇总；本分组仍使用数据库偏移分页并每次计数，尚未转换整个待处理接口和页面为游标。没有把这一阶段当作整个待处理查询优化完成，也未验证十万条待处理性能。
- 最终 Core 414/414、待处理 Bus 专项 4/4 通过。所有测试使用隔离数据库，没有操作实际用户资料。

### 未关联文件分页弹窗（2026-09-30）

- 替换媒体库内只查询前 200 条的临时弹窗，接入 IMediaFileBus 游标，每批 60 条并支持加载更多。使用 KoukeiDialogScaffold、可换行工具栏及原生虚拟化 ListView；列表在有界区域内滚动，没有外层 ScrollViewer。文件名称、路径和本地化可用状态保留。
- 读取逻辑独立为 UnassignedFilesModel：刷新失败保留已有列表及游标，加载更多失败按原请求重试，关闭取消并拒绝迟到响应。追加保留现有列表项及原生选择；没有添加独立侧栏或人物列表。
- 新增中英文资源和静态几何 token KoukeiFileInventoryListMaxHeight，沿用原生主题、焦点及文字按钮语义。测试覆盖 241 条连续加载、刷新重置、分页失败重试、刷新失败保留和关闭取消。最终验证日志为 TestResults/unassigned-files-ui-final.log；实际主题、窄窗口、文本缩放和键盘桌面矩阵仍待验收。
- 最终 WinUI 构建及确定性测试 376/376 通过；没有 schema 或实际用户数据变更。本轮修复了测试项目遗漏新模型源文件的编译配置，未修改其他测试断言。

### 文件库存游标契约与索引（2026-09-30）

- 文件库存 Data/Bus 查询移除 Skip 输入，默认每批 60 项；以发现时间降序、ID 升序继续，游标绑定全部筛选条件。后续页复用首次计数，通过额外一条记录判断结束；刷新重新计数。待处理服务内部文件遍历已改用游标，但仍会汇总全量结果，不能视为待处理页面数据库分页完成。
- 新增 FileInventoryCursorIndex 增量迁移及 schema 索引校验。分页测试覆盖同时间排序、删除锚点、改变批大小、无重复遗漏、非法/跨筛选游标、后续页无 COUNT/OFFSET 及无文件流图加载。只修改测试库，没有操作实际用户数据库。
- 文件服务专项 28/28，WinUI 构建与确定性测试 373/373（TestResults/file-cursor-focused.log、TestResults/file-cursor-ui.log）。首次 Core 全量 412/413，唯一失败是旧物化数量断言不允许游标的一条前瞻记录，已调整为明确验证有界前瞻；最终回归结果见 TestResults/file-cursor-core-final.log。
- 最终 Core 全量 413/413（TestResults/file-cursor-core-final.log）。未关联文件弹窗仍限制前 200 条，加载更多、错误重试和关闭取消尚未接入；本项不代表完整文件分页交付，也未做文件库存十万条深页性能及真实桌面验收。

### 导入预检的共享文件聚合（2026-09-30）

- 路径预检继续每批 400 项索引查找，命中后在数据库内按文件聚合去重后的作品数量及唯一身份，不再把共享文件的全部作品 ID 返回到内存。按目标媒体库筛选的语义保留，同一作品多版本仍只算一个身份；多作品引用返回歧义，不任取作品。完全未命中的批次跳过作品关联查询。
- 专项 16/16（TestResults/preflight-aggregation-focused.log），新用例覆盖同名作品、多版本、按库唯一/全局歧义、重复路径、801 条路径分批、SQL 聚合及只读无实体追踪；三个批次只有一个命中时共 4 条 SQL。
- 扩展 Release 规模基准，在原十万媒体、百万人员关联、十万文件/发现记录上，增加 400 条路径预检和单文件被十万作品共享的场景。全部达标（.benchmark/preflight-aggregation/20260929T162308-b4e651ee/results.json）：400 条预检 P95 5.5 ms / 2 SQL / 1113 KiB；十万作品共享的单文件预检 P95 114.1 ms / 2 SQL / 142 KiB，确认返回歧义身份。共享版本分段在普通列表等既有测量结束后添加，报告注明对应规模；仍是暖缓存合成读测试。
- 最终 Core 全量 412/412（TestResults/preflight-core-full.log），WinUI 构建及确定性测试 373/373（TestResults/preflight-ui-full.log）。本轮不改变 schema、UI 布局或实际用户库；仍未完成所有入口的轻量投影、游标分页和真实桌面/并发验收。

### 文件发现状态与物理库存分离（2026-09-30）

- 从 MediaFiles 删除 MediaLibraryId、LibraryRootId、LastSeenScanId 及导航/索引；新增 FileDiscoveryStates 保存最后一次发现的库、扫描根和扫描记录，不作为作品所有者。MediaFile 只通过独立 Discovery 状态读取来源，没有旧字段或双写。MediaLibrary / MediaLibraryRoot 的反向集合改为发现记录，作品库归属仍由 LibraryMembership 决定。
- 文件登记、临时作品创建、探测、库/根筛选、整理预览与快照、元数据快照、播放 DTO 及存储根改址全部切换。仅更新技术事实不会清空已有发现记录；有扫描 ID 时校验扫描存在、库/根/路径一致，未提供库和根则从该扫描读取，拒绝在无效来源下留下文件或待提交修改。发现状态变化不增加文件内容修订或作品资料版本。
- 新增 SeparateFileDiscovery 与 RestoreFileDiscoveryIndexes 两个增量迁移：先复制既有来源，再重建物理文件表，后恢复位置视图/约束和 FTS。带数据迁移保留文件 ID、内容修订、扫描来源、版本分段及改址后的搜索；不推断作品收录。删除扫描根只清空对应来源引用，文件、作品和既有收录均保留。移除了没有生产查询使用的旧根/文件系统身份复合索引。
- Core 全量 409/409（TestResults/discovery-core-full.log），WinUI 构建及确定性测试 373/373（TestResults/discovery-ui-full.log）。最后补充扫描一致性校验后，Data 专项 35/35（TestResults/discovery-final-focused.log），WinUI 构建和 Bus 专项 11/11（TestResults/discovery-bus-final.log）。没有操作实际用户库，尚未做桌面重定位/真实扫描验收。
- 最后补充已有未管理文件首次获得发现来源的测试，发现状态专项 4/4（TestResults/discovery-observation-final.log），证明不会创建作品、收录或增加内容修订。十万媒体、百万关联、十万物理文件且全部带发现记录的 Release 暖缓存基准全部通过（.benchmark/file-discovery-populated/20260929T161921-7eec328f/results.json）：首屏 P95 203.5 ms、深页 27.1 ms、相似作品 221.3 ms、人物候选 257.3 ms；不代表冷缓存、竞争写入、实际文件或图片/网络性能。

### 重新探测不再由物理发现库覆盖作品身份（2026-09-30）

- CompleteProbe 对已有作品以明确选择的作品 ID 和作品类型为准，不再拿文件最初发现库的类型拒绝重新探测；新发现且尚无作品身份的文件仍校验发现库类型并初始化收录。共享物理文件的多个作品继续要求明确选择，不改写其他作品名称或库收录。
- 新探测的字幕等附件只创建文件关系，不复制主文件的 MediaLibraryId / LibraryRootId，避免将扫描根外的附件登记到错误目录。已有附件的物理事实保持不变。补齐显式登记新附件图，确保保存前准备其存储位置；新测试曾暴露延迟登记导致的外键失败，已修复。
- Core 全量 406/406（TestResults/probe-library-core-full.log），WinUI 构建与确定性测试 373/373（TestResults/probe-library-ui-full.log）；最后扩展到不同类型作品共享文件的三种场景专项 3/3（TestResults/probe-library-shared-final.log）。覆盖新作品类别不匹配时整组回滚、已有资料保留、共享身份隔离及扫描根外附件。无 schema 变更，未操作实际用户数据库。
- 这是去除物理库归属依赖的一步，尚未移除 MediaFile 的库/扫描根字段、扫描状态及对应筛选；完整计划仍以剩余项目为准。

### 物理文件角色撤除与多用途查询（2026-09-30）

- 删除 MediaFile.Role、物理登记请求的 Role 及对应索引；用途只来自 VersionPart、FileAttachment、MediaMetadataDocument 和派生图片关联。附件的角色仍保留在关系上，不修改角色枚举。未关联文件没有用途，Bus 的 Roles 为空，单值显示为 Other，不猜测扩展名，也不回退为 Playable。
- 图片登记不再因文件曾有另一种用途而拒绝复用。同一物理文件可同时参与播放及缩略图，解除图片关联保留播放关系、稳定文件 ID 和物理记录。文件用途筛选、未关联/待处理筛选纳入图片及资料文档关系；扫描创建临时作品时跳过只有附件/资料/图片关联的已登记文件，避免自动制造播放身份。
- 文件库存的所有者/用途分两次批量 SQL 查询（原四次），多个用途完整返回，不任取一个作品作为所有者。导入预检查、探测工厂、缩略图及 Bus 映射已切换，旧测试夹具改为在真实关系中保存角色。
- 新增 20260929155449_RemovePhysicalFileRole 增量迁移，采用 SQLite 原生删列保留位置视图、校验及搜索触发器；不重建用户库、不修改历史基线。带数据升级测试保留文件内容修订、分段 ID 和关系，即使旧物理 Role 与关系矛盾也以真实关系为准；验证升级后改址和搜索更新、schema 定义与模型一致性。
- Core 全量 404/404（TestResults/file-role-core-full.log），WinUI 构建及确定性测试 373/373（TestResults/file-role-ui-full.log）。开发中修正了旧 schema 索引清单和迁移测试相对路径键，最终全量通过。尚未操作实际用户库或进行桌面验收；MediaFile.MediaLibraryId / LibraryRootId 的物理库定位仍待撤除。
- 最后补充解除关联后的 Bus 空角色断言，版本/附件专项 4/4（TestResults/file-role-bus-final.log）。新 schema 的十万媒体/百万关联/十万文件 Release 暖缓存基准全部达标（.benchmark/physical-file-roles/20260929T160202-872d9a76/results.json）：普通首屏 P95 204.4 ms、深页 27.4 ms，相似作品 218.0 ms、人物候选 254.7 ms；仍不包含冷缓存、网络、图片解码或竞争写入。

### 相似作品查询的轻量来源与分层评分（2026-09-29）

- 来源作品及剧集代表作品只读取身份、名称、类型、年份和层级键，不再加载文件、流、附件、简介或人员图片图；流派与标签合并一次查询。候选仍按直接库收录筛选、排除来源层级，不推断合集收录。
- 数据库先按流派/标签分数、年份距离和评分计算 RANK，保留可能进入结果页的完整边界并列组，再计算名称相似度。没有用固定候选截断代替完整排序；同分候选仍以名称相似度、有效排序名和 ID 决定顺序。专项 6/6（TestResults/similarity-ranking-reference.log）覆盖空年份、所有排序键、不同限量、剧集代表、并列边界及 SQL 投影；100 个低优先级候选的用例仅对 2 个真正并列候选调用名称评分。
- 十万媒体、百万关联及十万文件/版本/分段的 Release 暖缓存基准全部通过（.benchmark/similarity-pruned/20260929T154845-c0b684cc/results.json）。相似作品 SQL 由原 30 条降至 13 条，最大分配由约 33 MiB 降至 3.2 MiB；P95 为 222.1 ms，低于 500 ms 目标，但高于仅优化来源投影时的 130.4 ms，体现额外数据库排序与托管内存之间的权衡。普通列表首屏 202.0 ms、六万条后 27.0 ms；不代表冷缓存、并发写或实际图片解码性能。
- 结果卡片仍使用现有完整映射，尚未完成普通列表及相似作品结果的专用投影。不能把本项当作全部查询优化完成；没有修改实际用户数据库。
- 最终 Core 全量 401/401（TestResults/similarity-pruned-core-full.log），WinUI 构建及确定性测试 373/373（TestResults/similarity-pruned-ui-full.log）。这轮没有桌面交互验收。物理文件旧字段仍被发现文件的临时作品创建、扫描库定位及派生图片登记使用，清理必须同步调整这些入口，不能只删除模型列。

### 存储位置管理、精确查询与版本反查索引（2026-09-29）

- 新增 StorageLocationStore → IStorageLocationBus → 设置页“媒体文件位置”入口。支持每页 60 项、登记子目录和版本校验改址。登记把由上级根管理的文件转换到新根的相对位置；改址同步嵌套存储根和对应扫描目录，文件 ID、内容修订及版本/附件关系保持不变。只修改记录，不移动、删除或探测原始文件。冲突回滚整组修改，成功提交后发布媒体库通知；已归扫描库的部分目录改址会要求按完整库目录操作。
- 新界面使用 KoukeiDialogScaffold、KoukeiPageToolbar、原生虚拟化 ListView 和既有主题资源；新增列表高度 token KoukeiStorageLocationsListMaxHeight 与中英文资源。单列输入、窄屏工具栏换行，关闭取消请求；失败保留列表和编辑草稿，刷新不偷偷换掉草稿的预期版本。没有新增实体侧栏入口。三主题、缩放和真实键盘/目录改址的桌面检查仍未完成。
- FileLocationLookup 统一导入查重、附件、缓存、整理、播放等精确路径查询，用参数化 JSON 请求表和存储根/相对路径组合索引查文件 ID；执行计划验证同时使用两列，不遍历 MediaFiles。补齐新唯一约束的导入错误识别。绝对路径输入虽不再是 EF 映射属性，仍通过 HasPendingChanges 纳入所有原有修改保护，避免另一项操作清掉未保存路径。
- 扩充规模基准到十万媒体、百万人员关联、十万物理文件及版本/分段、20 个存储根，暴露原 MediaVersions 只有默认版本条件索引的遗漏：全部版本反查无法有效利用索引，旧基准在游标锚点查询长时间停留。保留诊断 TestResults/version-owner-index-before.log，停止该进程后新增 IX_MediaVersions_ItemId_Id 与增量迁移 20260929152942_VersionOwnerLookupIndex；移除未使用的整实体游标构造方法，基准采用正式分页键投影。
- 修复后的 Release 暖缓存合成基准全部达标（.benchmark/storage-locations-indexed/20260929T153017-ffe34265/results.json）：首屏 P95 205.2 ms，六万条后 27.5 ms；单文件路径 0.3 ms/1 SQL，400 路径 4.9 ms/1 SQL。文件是数据库合成记录，不包含真实文件解码、网络、冷缓存或并发写验收。部分普通列表仍有 10–11 条 SQL/约 12 MiB 分配，相似媒体 30 条 SQL/约 33 MiB，专用投影仍应继续优化，不能因延迟达标视为整个查询计划完成。
- Core 全量 395/395（TestResults/storage-management-core-final.log），WinUI 构建及确定性测试 373/373（TestResults/storage-management-ui-final.log）；最后增加的物理路径碰撞回滚测试与全部位置服务专项 7/7（TestResults/storage-management-atomic-final.log）。覆盖 Unicode 子目录重定位、嵌套根、扫描目录、过期版本、游标分页、失败通知、草稿保留及取消。没有操作实际用户库。

### 存储根与相对路径持久模型（2026-09-29）

- MediaFiles 的绝对 Path/NormalizedPath 持久列改为 StorageRootId、RelativePath、NormalizedRelativePath；StorageRoots 独立保存根位置及整数 Revision。绝对路径是只读计算结果（登记时可通过 Path 输入），不再双写。现有文件登记、整理导入、查询和播放通过统一定位读取。
- 在重建基线之后增加 FileStorageLocations、FileLocationIndexes 两个增量迁移：先转换已有位置并保留文件 ID 和引用，再安装路径视图、约束和全文索引。拆分原因是 EF SQLite 会延后执行表重建。迁移按规范化根去重，处理大小写不同的盘符；不修改实际用户数据库。
- 数据库拒绝越界相对位置和重叠根下的重复绝对位置。根修改参与 Revision 并发检查，路径搜索随根更新，不增加文件内容修订。归档兼容历史绝对路径和新位置视图；schema 校验纳入新表、索引、视图和触发器。整理导入复用文件时保留其定位，显式播放和文件清单补齐根投影。
- Core 全量 383/383（TestResults/storage-locations-core-verified.log），WinUI 构建及全量确定性测试 370/370（TestResults/storage-locations-ui.log）。后补路径越界/重叠根约束及播放专项 27/27（TestResults/storage-locations-final-focused.log），最后盘符大小写迁移及全部定位专项 8/8（TestResults/storage-location-case-upgrade.log）。有数据的升级验证文件 ID、内容修订、分段、附件和搜索保留；不是只验证空库。
- 尚未完成根目录改址的 Data→Bus→UI 操作、所有精确路径查询的索引优化，以及物理 Role/媒体库字段清理。当前全量测试不代表十万文件定位性能或真实桌面改盘符验收。

### 文件根目录边界与隔离桌面检查（2026-09-29）

- Upsert 文件登记原先只检查根目录是否存在及其媒体库归属，却允许把根目录外的文件挂到该根下。现在在创建或修改文件前校验规范化后的路径边界，拒绝根目录本身、相邻前缀目录、`..` 越界、不同盘符和不同 UNC 共享；拒绝后 ChangeTracker 无待提交修改。未指定根目录的文件仍可登记，校验不要求文件在线。
- 新增 PathNormalizer.TryGetRelativeFilePath 作为文件定位计算，明确是词法定位，不把同内容、文件系统 ID 或路径前缀当成同一业务身份。MediaFileService 测试夹具的根改为其实际测试文件所在目录。Core 全量 381/381（`TestResults/file-location-boundary-core.log`）。此项是文件定位约束收敛，不代表 StorageRoot/FileEntry/相对路径持久模型已完成，也没有变更实际用户 schema。
- WinUI 构建与全量确定性测试 370/370（`TestResults/file-location-boundary-ui.log`），发现文件的 Bus 路径继续调用统一 Upsert 校验。
- 使用 `.benchmark/desktop-rebuild-20260929` 隔离数据和生成的 AVI，在可见桌面确认新库初始化、深色主页、其他视频空列表和添加媒体向导能够显示。操作工具连续两次报告检测到用户输入，已停止输入并结束本轮启动的测试进程。没有完成文件选择、提交、播放或完整 Light/HighContrast/尺寸/键盘矩阵；不能把窗口成功显示当成端到端验收。当前用户媒体库未操作。

### 人物／公司作品游标与轻量查询（2026-09-29）

- 分类作品的 Data → Bus → UI 全链路改用游标，移除该查询的 Skip 输入。游标绑定实体种类、ID、搜索、媒体家族和分区，以年份降序、有效排序名及 ID 稳定继续；空年份、同名及锚点删除均有测试。继续分页复用首次计数，查询改变或媒体库通知刷新重新取计数；通过 NextCursor 判断结束，避免记录删除后反复请求空页。
- 分区 ViewModel 保存游标，刷新时先在临时列表重建已加载页，成功后一起提交内容和游标，失败继续保留原内容与位置。沿用原有取消、横向滚动、焦点和主题资源，没有新增文字或样式。
- 分区计数与作品搜索统一使用现有规范化 FTS 搜索，一至两字符和通配字符仍用字面子串查询。作品先按人物／公司反查索引筛选 ID，只投影卡片公共字段及首选图片，不加载媒体详情、层级、文件流或完整图片集合。测试核对分页 SQL 不含 OFFSET、后续页不重计数、卡片不查询 MediaRoots/Overview/MediaStreams。
- 人物候选的代表作品改成每位候选独立取前三部，取消对所有关联作品 ROW_NUMBER 排序；原有多职务去重及同名不同作品测试保留。
- Core 全量 379/379（`TestResults/credit-works-core-final.log`）；最后反查过滤调整另跑相关专项。规模基准新增一位人物直接关联十万作品、总计百万关联的倾斜分布，保留原规模及所有原测量项。完整桌面验收和所有入口的游标覆盖仍未完成。本轮不改变 schema 或实际用户库。
- 最后反查过滤及 SQL 投影专项 16/16（`TestResults/credit-works-final-focused.log`）。Release 暖缓存合成基准全部达标：作品首屏 P95 232.6 ms/4 SQL、六万条后 118.6 ms/3 SQL、人物候选 399.8 ms/4 SQL。结果 `.benchmark/credit-works-indexed/20260929T143052-72d3c46e/results.json`；不计图片与网络，未代表冷缓存/并发写验收。原代表作品窗口排序在相同倾斜数据下曾达 702.8 ms，优化后通过 500 ms 门槛。
- 排查 WinUI 验证缓慢时发现不同 BaseOutputPath 的旧 bin 产物递归进入资源清单（约 50 MB）。终止该次资源生成后，在 Directory.Build.props 明确排除所有 bin/obj 生成目录；项目求值确认 Content 仅 2 项、生成目录 0 项。未删除旧输出或用户文件。
- 修复后的资源清单为 60 字节；最终 WinUI 构建与全量确定性测试 370/370（`TestResults/credit-works-ui-final.log`），包括 Bus 游标传递及现有导航契约。尚未执行实际桌面滚动/主题矩阵。

### 实际默认数据库重建完成（2026-09-29）

- 用户确认目标 `C:\Users\alone\Documents\Koukei\koukei.db` 后，使用共享归档服务和独立离线维护入口完成一致备份、独立目录新库准备、schema/外键/完整性校验及原路径原子替换。数据路径不变，无需修改 LocalSettings；活跃旧库已退役，新库为空，需要重新导入。
- 归档位于 `C:\Users\alone\Documents\Koukei\Archives\rebuild-20260929-confirmed`，包含原库 20 条媒体记录及校验清单。旧迁移为 `20260920090000_PersonIdentityNames`，新基线为 `20260928154756_RebuiltDatabaseBaseline`，新来源标识 `61476830-8cce-3d0b-605f-c30e734a028a`。真实旧库无本地关联资料图片；导入草稿、整理草稿、原始媒体和历史备份均保留。
- 历史备份 `koukei.legacy-20260812-072520291.db` 前后 SHA256 均为 `AB51BD830D6D8A84523AA92A7ACC9CF700062F13785DDC612E8404769C987643`。实际执行日志 `TestResults/actual-database-rebuild.log`。
- 原路径安装只接受同卷空的新库；归档损坏、源库变化、占用或未关闭 WAL 时拒绝替换。发布时保持旧文件禁止写入，Windows 原子替换后删除空侧文件。失败保护与成功替换测试 11/11；Core 全量 373/373（`TestResults/in-place-core-full.log`）。维护工具构建零警告、零错误。
- 新增 `tools/Koukei.DatabaseMaintenance` 仅做参数解析、离线进程检查与结果输出，备份、校验及替换逻辑均在 Data 服务。新库仍可被正常应用初始化为 WAL。尚未声称完成桌面播放、主题或键盘矩阵。
- 最终 WinUI 构建及确定性测试 369/369（`TestResults/in-place-ui-full.log`）；新库只读复查媒体 0 条、新迁移/来源标识匹配、外键违规 0 条，归档旧库完整性检查通过且仍有 20 条媒体。

### 最终确定性测试收敛

- 修复资料识别弹窗遗漏 KoukeiDialogScaffold：保留 IdentifyScroll 和现有识别视图，复用 Standard 布局宽度与主题规则。
- 导入上下文切换将 returnFocusToMainWindow=false 传入保存草稿后的关闭流程，避免旧窗口关闭时抢回主窗口焦点；普通关闭保持现有返回焦点行为。契约测试改为核对 Workflow 分部中实际的上下文切换与参数传递，不再要求已移除的单文件旧调用。
- WinUI 构建及全量确定性测试 369/369（TestResults/final-ui-deterministic.log），两个此前记录的失败均已消除。Core 上一轮全量 369/369。尚未进行真实桌面主题/缩放/键盘矩阵；没有操作用户库。
- 实际数据目录确认仍待用户回复。不能将默认目录的发现视为已确认目标，也没有把未回复当作删除批准。


### 单一新库基线与设置页退役入口

- 生产迁移仅保留 20260928154756_RebuiltDatabaseBaseline，直接创建最终当前表、真实外键、CHECK、索引、FTS/层级/资产触发器和新来源身份；不携带旧结构升级链。87 个原开发迁移源文件完整归档于 .benchmark/schema-history-20260928.zip，保留未提交工作内容。旧结构测试改用显式原始 schema 样本，验证拒绝启动升级与保留旧资料；不继续测试已取消的自动升级行为。
- 设置页新增“验证并删除旧数据库”，仅在当前目录存在有效重建凭据且旧库仍存在时显示；归档路径可见，按钮复用原生主题和键盘交互。通过 Bus 执行全部校验，失败保留入口供重试；成功更新状态并恢复焦点。页面离开取消未开始删除的校验，不允许 UI 直接删除数据库。新增文字有中英文资源。
- Core 全量 369/369（TestResults/single-baseline-core-full.log）；WinUI 全量确定性测试 367/369，两个失败仍为已有 OwnedWindowContractTests.Secondary_windows_are_owned_by_the_main_window_without_becoming_embedded_controls 和 UiContainerFoundationContractTests.Dialogs_use_the_shared_dialog_scaffold_without_fixed_minimum_widths（TestResults/single-baseline-ui-full.log）。最终入口接口与设置回归 7/7（TestResults/retirement-settings-final.log）。桌面视觉矩阵未执行。
- 新基线 Release 合成基准十万媒体/百万关联：首屏 P95 43.3ms、深页29.8ms、trigram135.1ms、短中文116.2ms、人物候选198.9ms、相似136.5ms，均低于目标。报告 .benchmark/single-baseline/20260928T155659-8f8874d9/results.json；旧硬编码 Schema 标签已在生成器改为实际迁移 ID。测试范围不含并发写、网络和图片解码。
- 只读查看默认用户库 C:/Users/alone/Documents/Koukei/koukei.db：20 条媒体、0 条本地图片引用，最后迁移 PersonIdentityNames，未改动；旁边另有历史备份，需保留。已向用户异步确认实际数据目录，未获答复前不处理真实旧库。


### 历史图片引用归档与旧库退役服务

- 归档格式 2 逐张复制 LinkedImages→MediaFiles 的历史图片，记录原路径；不遍历图片旁边的媒体目录。原持久 Assets 按原有规则校验；缺失历史引用阻止完成归档。Restore 兼容格式 1/2，引用图片恢复至 AdditionalArtwork/References 并保留映射清单。启动重建不再复制整个 Cache。
- RetirePreparedSourceAsync/Bus 读取新目录重建凭据，验证新库 schema/完整性/身份、完整归档校验和与图片引用，再用 SQLite Backup API 对比旧库当前快照；独占文件句柄下复核旧 DB/WAL 指纹，仅删除匹配源库的 DB/WAL/SHM，保留归档、图片与原始媒体。活动旧连接、归档损坏及归档后新增写入均拒绝删除。服务已可调用，尚未把退役操作接到最终 UI/启动流程。
- Windows WAL 回归发现原始/规范化路径生成两个连接池，以及只读检查生成空 WAL 的边界；已统一连接串路径并将空 WAL 与无 WAL 按同一无数据状态处理，拒绝真实数据变化。
- Core 归档/恢复/重建/退役 27/27（TestResults/database-retirement-core-final.log）；WinUI 构建、Bus 旧 schema→归档→新库→源库退役与目录设置 7/7（TestResults/database-retirement-bus-final.log）。包括实际删除临时测试源库、保留归档和原始文件；没有操作用户数据库。
- 最终迁移基线、完整业务验收及用户库退役接入仍待完成。


### 显式重建准备与启动切换

- DatabaseArchiveService.PrepareRebuildAsync 先归档旧库和指定图片目录，再于独立临时目录创建空库/Assets、新来源身份，验证完整 schema、外键和完整性，关闭连接后发布目录与重建凭据；不迁移旧记录、不删除源库。失败保留归档和旧目录。
- IDatabaseArchiveBus 暴露独立准备结果，无 Data 类型泄漏。设置页新增中英文“安排重建”入口，复用原生设置卡片/按钮和现有重启通知；可取消。重启时即使旧 schema 初始化失败仍可执行明确安排的重建，通过候选身份验证才提交活动目录。初始化失败时进入设置页。
- 重建归档目前额外包含旧缓存根，防止历史正式图片位于缓存而遗漏；后续退役门禁需要验证所有历史图片引用并缩小至实际资产，尚未执行真实用户库操作。未删除旧库，也未实现自动退役。
- Core 归档/重建/迁移 17/17（TestResults/rebuild-preparation-core-final.log）；WinUI 构建、设置持久化及 Bus 切换 6/6（TestResults/rebuild-preparation-ui-final.log）。首次 Windows Bus 回归暴露校验连接池导致目录移动失败，现已改为只读无池校验并复验。
- 未实测桌面主题/窄窗；当前单一 schema 基线、完整业务验收及旧库退役门禁仍待完成，不能据此删除用户旧数据库。


### 删除物理文件的作品所有者列

- 删除 MediaFile.MediaItemId/MediaItem、MediaItem.Files 与对应外键和索引。业务文件归属统一来自版本分段、物理附件和显式资料文档；没有双写字段。迁移后重建文件 FTS 触发器。当前 46 个开发迁移，最终单一基线仍待整理。
- 路径搜索改为返回所有明确版本所有者或资料文档所有者；歌词偏好按音频版本关系校验，不依赖物理文件角色/旧所有者。测试构造改为明确版本关系，旧迁移测试通过显式参数保留历史 SQL 场景。
- Core 全量 359 项：358 通过、1 个旧外键存在断言失败；改为验证旧键不存在、资料文档外键正确后相关 24/24（TestResults/remove-owner-core-final.log）。新增共享文件路径搜索、解除单个所有者和资料文档搜索 2/2（TestResults/remove-owner-search.log）。WinUI 构建及相关 Bus 28/28（TestResults/remove-owner-ui-final.log）；首轮歌词测试缺少显式添加音频实体，已修正复验。
- 正式用户库未操作。下一步优先打通显式归档→全新目录建库→校验→切换→退役旧活动库流程，保留归档和原始媒体文件。


### 无播放文件的独立资料文档关联

- 新增 MediaMetadataDocuments，以真实外键绑定作品与物理 NFO；没有播放文件时也可登记、替换和解除资料文档，同一物理文档可被多个作品明确引用。解除关联保留文件，不创建播放版本。
- 资料快照、详情文件投影、文件归属/未关联查询及删除预览已接通；不再使用旧 MediaItem.Files 作为资料文档回退。关联变化递增作品 Revision，失败与过期请求保持事务原子性。
- 增量开发迁移 ExplicitMetadataDocuments，当前共 44 个开发迁移，尚非最终单一基线。启动旧库重建门禁同步更新。
- Core 文件服务/迁移 35/35（TestResults/metadata-document-core.log）；WinUI 构建及相关版本测试 10/10，新增业务端资料文档登记→详情→解除测试后 MediaVersionBusTests 4/4（TestResults/metadata-document-bus-final.log）。首轮新测试错误使用不存在的搜索 DTO 字段，已修正并复验通过。
- 实际用户库未操作。下一步删除物理文件旧作品归属字段与测试构造依赖，再完成重建切换工具。


### 探测临时图与删除预览切换版本关系

- MediaItemFactory 直接构造版本分段→文件→附件图，不再写物理文件的 MediaItem/MediaItemId 或通过 MediaItem.Files 暂存。整理导入复用该图，发现文件接管时替换分段引用；移除先写所有者再清空的过程。
- 重新探测只按 VersionParts 选择作品，明确传入错误作品 ID 时拒绝；删除预览只计算版本/附件关系，解除版本不修改物理文件旧所有者。缩略图不再受旧文件所有者阻止共享。
- Core 探测/整理/导入/删除相关 85/85（TestResults/version-probe-graph-core-final.log）；WinUI 构建与对应 Bus 36/36（TestResults/version-probe-graph-bus.log）；额外临时图直接持久化/附件回归 5/5（TestResults/probe-graph-persistence.log）。首轮两个旧契约断言已更新为版本关系及错误作品 ID 拒绝验证。
- 旧物理所有者列尚未删除，MetadataStore 的无播放文件 NFO 回退与测试构造仍依赖旧导航；下一步需要完整清除这些依赖及模型列。未运行实际用户数据库操作。

### 附件绑定收拢与物理关联状态删除

- MediaFileAttachOptions 增加 OwnerFileId。通用文件附加保存对非播放侧文件统一写 FileAttachment；多个版本/分段对应不同文件时必须明确选择物理文件，单一文件可以确定默认目标。Metadata/Other 注册入口与字幕/歌词一致，不再把关系写进 MediaFile.MediaItemId；图片使用既有图片资料入口。
- 复用 FileAttachmentStore 的全部作品版本检查、保存点及事务；注册失败不遗留新文件记录。新增元数据附件歧义回滚、指定所属文件、过期版本拒绝及物理所有者不被写入测试。
- 删除物理文件 AssociationSource/AssociationConfidence 两列，版本参与记录继续保留；Bus 无版本参与时返回空关联状态。开发迁移共 43 个，恢复文件 FTS 并提高显式重建启动门槛。
- Core 文件/附件/导入/迁移/完整性/搜索专项 89/89（TestResults/physical-association-core.log）；WinUI 构建及版本/附件/API/图片 15/15，补充 NFO 唯一文件推断与空来源断言后再次 15/15（TestResults/physical-association-bus-final.log）。未重复全量或桌面验收。
- 尚有 MediaFile.MediaItemId/Role/物理库字段及探测暂存图依赖；合集无播放文件的独立 NFO 定位、派生缩略图表示和最终重建切换仍待收拢。实际用户库与资产未修改。

### 删除作品单库归属字段

- MediaItem.MediaLibraryId/MediaLibrary、MediaLibrary.Items 及外键/索引已删除；作品收录只剩 LibraryMembership。新增 RemoveSingleLibraryOwnership 与 RestoreQueriesAfterLibraryOwnership 开发迁移（共 41 个），显式恢复媒体层级视图/约束和 FTS/有效排序索引。启动拒绝静默升级此前 schema。
- 整理收件箱/建议 DTO 返回 LibraryIds，LibraryId 仅作唯一收录投影。邻近证据按直接收录交集过滤，本地/联网目标匹配和草稿标识使用整个库集合；共享作品不再落入未收录分组。
- 文件路径/版本播放查询加载收录关系，仅唯一收录时返回单库 ID。缩略图校验不再把文件存储库与作品收录视为同一归属；正式资产仍与派生缩略图分开。增加共享播放及草稿集合稳定性回归。
- Core 专项 96/96（TestResults/single-library-removed-core.log）；WinUI 构建及整理/版本播放/专辑/详情 33/33（TestResults/single-library-removed-bus.log）。最终 Core 全量 354/354，4 分 2 秒（TestResults/single-library-removed-core-full.log），无失败。
- 更新合成基准收录写入并运行 Release：100,000 媒体、1,000,000 人物关联，普通列表/深页 P95 47.3/30.2 ms，全文/中文短搜索 140.1/125.9 ms，人物候选 215.9 ms，相似作品 143.1 ms。结果在 .benchmark/library-ownership-removal/20260928T143742-2d47361a/results.json。仅本机热缓存合成读取，不含图片/网络/并发写锁等待；不代表完整发布验收。
- 物理文件仍有旧单库/角色/所有者字段，派生缩略图旧表示与最终重建切换尚未完成；实际用户数据库、图片与媒体文件未改动。

### 删除合集旧范围表及整理写入依赖

- 整理预览/提交不再限制父子作品同库；显式共同新建合集允许跨库成员，各作品保留自己的收录，新合集/季度不推断或复制收录。保留草稿依赖失败、类型/季归属、版本冲突、事务与撤销规则。
- 删除启动范围补齐、旧范围冲突查询、保存锁定与范围推断辅助代码。撤销结构快照记录真实 LibraryIds，后来被用户收录的合集不会随撤销删除；新增跨库保存/撤销双分支测试。
- 删除 MediaCollectionScope 实体、DbSet、模型配置及 schema 校验清单；新增 20260928142058_RemoveCollectionScopes 开发迁移（共 39 个）。新库测试确认旧表不存在。启动要求此版本，旧开发 schema 也需明确重建，未运行实际用户库迁移。
- Core 专项 82/82（TestResults/removed-scope-core-final.log）；WinUI 构建及整理/导入/收录/归档 32/32（TestResults/removed-scope-bus-final.log）。最终 Core 全量 353/353，3 分 51 秒（TestResults/removed-scope-core-full.log），无失败。
- 旧作品单库字段仍有整理输入/邻近证据及部分播放/缩略图读取，物理文件旧字段亦未完全清理。最终单一 schema、实际用户库归档重建切换与桌面验收尚未完成，实际旧库未删除。

### 整理筛选与相关视频独立收录

- 整理收件箱的库/未收录筛选、目标合集分页改查 LibraryMembership；目标返回全部 LibraryIds，只有唯一收录时派生 LibraryId。本地及联网建议匹配目标时检查收录集合，共享目标不再因单库字段为空而漏匹配。
- 相关视频显式关联及导入不再读取、复制或校验旧作品单库字段；保留作品类型与重新归属确认规则，花絮与电影各自收录保持独立。
- Core 整理/音乐/导入/相关视频 50/50（TestResults/organization-related-final.log）；WinUI 构建及整理/关联/导入/API 边界 20/20（TestResults/organization-related-bus-final.log）。覆盖同名共享目标、计数分页、无文件根的已收录作品、跨库花絮导入及重分配不传播收录。测试开发中修正了查询参数类型后通过。
- 整理输入 DTO、邻近作品证据、预览/保存/撤销仍依赖旧单库或 scope，尚未完全切换；旧表和最终重建流程未清理。未操作实际用户库或资产，未做桌面验收，不能删除实际旧库。

### 通用合集分配不再维护旧库范围

- MediaCollectionService 删除全部 MediaCollectionScopes/MediaItem.MediaLibraryId 依赖及成员单库推断辅助代码。显式分配只改变父子包含关系；新合集和新季不复制成员/父级库归属，不向任何一方扩散收录。
- 保留类型、实体存在性、季编号唯一性、原生事务和层级校验。跨库明确选择合集可成功，作品原收录不变；跨库成员显式新建合集时，新合集没有隐式收录，后续使用统一收录接口指定。
- Core 合集/音乐/整理回归 52/52（TestResults/collection-independent-scope-final.log）；WinUI 构建与合集/整理/专辑播放/收录 Bus 18/18（TestResults/collection-independent-scope-bus.log）。更新原跨库拒绝用例，明确验证父级变化、两端收录不变及不再创建旧 scope 记录。首轮仅该旧契约用例失败，最终已通过。
- 旧 scope 的业务读写目前集中在 MediaOrganizationService，尚未移除表及整理依赖；实际旧库尚不可删除，本轮没有操作用户数据库或图片。

### 专辑创建与合集收录查询

- MusicAlbumRules 不再读写 MediaItem.MediaLibraryId 或 MediaCollectionScopes。新专辑使用明确导入库或歌曲唯一的直接收录库；多库歌曲创建专辑须明确目标。相同草稿 ID 跨库不能隐式复用，明确选择已有专辑可以关联，不向该专辑扩散歌曲收录。
- 合集的库筛选改为自身 LibraryMembership，去掉按音乐/有声书/广播/电影/剧集/季分别连接子文件推断归属的查询；空合集可正常出现。合集成员 DTO 加载收录关系，复用已切换的 Bus 多库投影。
- Core 合集/音乐/导入 50/50（TestResults/library-albums-core-final.log），最后补充空专辑显示后导入专项 4/4（TestResults/library-albums-empty.log）；WinUI 构建及合集/专辑播放/导入 Bus 13/13（TestResults/library-albums-bus.log）。初次两个测试仍用子作品推断合集归属，改为明确创建合集收录，并补充跨库不传播的验证。
- 合集通用分配和整理流程仍有旧 scope 限制及旧字段读写，尚未移除旧 schema 或完成实际重建切换。本轮未操作实际用户库、资产或媒体文件，未做桌面验收。

### 相似推荐、资料刷新与多库 DTO

- 相似推荐使用请求作品及其代表作品的直接收录库集合筛选候选，不再读取旧作品单库字段或合集单库范围；共享候选不会重复返回，继续排除同一层级、在 SQL 内排名和限量。
- 资料快照返回 LibraryIds，仅唯一收录时返回派生的 LibraryId。资料刷新范围改查收录关系，保留既有父合集刷新顺序并移除六组重复查询；多库共享作品/合集不隐式选取库设置，用户明确指定库时仍使用该库设置。
- 普通列表和详情加载收录关系，Bus 卡片/详情及页面复制逻辑保留全部 LibraryIds；分类操作可见性按收录数量判断，避免共享作品因派生 LibraryId 为空而被当成未归库。
- Core 资料/收录/导入专项 13/13（TestResults/library-metadata-core-final.log）；最终 WinUI 构建与详情/刷新/收录专项 22/22（TestResults/library-metadata-bus-final.log）。新增覆盖共享库候选去重、跨库排除、全部库 ID 映射、解除后唯一库恢复，以及共享合集不推断设置归属、明确库选择。开发中补齐 ViewModel 字段后消除了首次构建错误。
- 未重复全量测试或桌面主题/导航验证；无新视觉 token。合集编辑、整理、MusicAlbumRules、部分文件/播放 DTO 仍有旧单库字段，实际数据库未删除。

### 普通库筛选与扫描收录切换

- MediaLibraryService 的 LibraryId、OnlyManaged、OnlyUnmanaged 筛选统一查询 LibraryMembership，列表、分面和播放查询复用同一过滤逻辑；没有单库字段回退。
- 扫描的临时作品和探测新建作品改写收录关系，不再写作品的 MediaLibraryId；根目录登记的收录改写新关系。新登记的附加文件不再从作品推断物理库归属，显式跨库文件参与允许保存，保留文件原始存储信息且不自动扩散作品收录。
- 启动要求 LibraryMembershipFoundation 读写版本；此前单库 schema 拒绝自动升级，保留原归属和迁移历史，避免升级空关系后列表漏查。开发迁移共 38 个，仍未收敛最终基线。
- Core 全量首轮 345 通过、3 个失败：两个旧迁移名称/数量断言和一个旧跨库拒绝契约，均已更新；针对性回归首轮 52/52。UI/Bus 全量 360 通过、2 个既有窗口/对话框失败（TestResults/library-query-ui-full.log），无新增 UI 失败。最后补充启动保护的测试初次使用了不含 Revision 的旧数据辅助方法，已改为明确插入对应历史 schema。
- 此阶段之后继续切换了相似推荐、资料快照和详情 DTO（见上节）；合集、整理、MusicAlbumRules 及部分文件/播放 DTO 的单库读取仍待清理，不宣称全部跨库业务已完成，未删除实际旧库。
- 最后启动保护及更新断言后的 Core 相关回归 65/65；重新 WinUI 构建及 Bus/导入回归 8/8，日志 TestResults/library-query-core-verified.log、TestResults/library-query-bus-verified.log。未重复最后状态的 Core 全量或实际桌面测试。

### 媒体库收录关系与显式库导入（尚未完成页面切换）

- DirectMediaImportRequest / MediaImportCommitRequest 新增明确目标 LibraryId 和库/作品 ExpectedRevision。目标库导入仅在该库收录中判断文件重复；跨库同文件默认创建独立作品，明确 UseExisting 才共享，且明确选择优先于文件反查。新作品、文件、收录和库版本统一事务提交；过期库拒绝导入，收录插入故障回滚所有变更。
- Preflight 支持目标库，避免把其他库的同文件作品误判为当前库既有作品。Bus 已传递全部字段。ILibraryMembershipBus 提供名称 + ID 游标分页，最多每批 60 条，数据库直接投影身份、名称与版本，不加载文件图；拒绝其他库的游标。
- Core 导入/收录回归 16/16，WinUI 构建及 Bus/导入回归 8/8；最终日志 TestResults/library-import-final.log、TestResults/library-import-bus-final.log。验证跨库独立/明确共享、预检查隔离、同名分页、失败回滚及新接口实际参数传递。
- 这些是显式库导入及收录查询契约。现有普通媒体页、导入窗口尚未传入目标库，扫描/整理/合集仍有旧单库读取；旧 MediaItem.MediaLibraryId 尚未移除。不能据此宣布完成业务切换或删除旧库，未运行桌面验证。

- 已新增 ILibraryMembershipBus 及 DI 注册，读取在一致事务中返回双方 Revision 和收录状态；显式保存转换冲突为 Bus 异常，提交后发布既有变更通知，拒绝在未提交的外层事务中发布。WinUI 构建及真实 SQLite Bus 专项 1/1（TestResults/library-membership-bus.log），覆盖收录/解除、版本递增、过期保存不通知及 DTO 不暴露 Data 类型。普通列表、导入与界面尚未接入，不代表完整业务切换。

- 新增 LibraryMembership，以 LibraryId + ItemId 为唯一收录身份，反查索引及真实外键支持同一作品被明确收录到多个库；不根据名称推断共享，不回填旧单库字段。
- LibraryMembershipStore 显式添加/解除收录，同时校验作品与媒体库 Revision，在同一事务或外层保存点内更新两个版本；失败全部回滚，解除不删除作品。
- 专项测试 3/3，通过同名实体独立、明确共享、解除保留、过期请求拒绝及自有/外层事务故障回滚。日志：TestResults/library-membership-foundation.log。Data 构建通过；尚未完成导入、查询、Bus/UI 接入及旧单库字段移除，不能据此删除实际旧库。
- 用户要求优先完成重要部分、测试后接入业务并删除旧库。执行顺序为数据正确性和业务切换优先，实际旧库须一致备份并归档图片、新库验证和切换后再删除；目前未操作实际用户库或原始媒体。

### 整理快照整数版本

- 整理条目及结构快照加入 Revision，参与预览/撤销指纹。现有整理专项 16/16（TestResults/organization-snapshot-revision.log）；审计时间仍保留，不宣称全部整理并发路径已完成切换。

### 删除确认使用整数资料版本

- 删除预览指纹中的作品 / 播放列表并发标识从 DateLastSaved 改为 Revision，审计时间不再承担这两个聚合的确认版本校验。
- 新增媒体 / 播放列表两组回归：只递增 Revision、保持时间戳及内容不变，旧确认拒绝且实体保留，新预览可以删除。删除专项 17/17（deletion-revision-token.log）。
- 无 schema / 实际用户数据操作，未运行 WinUI 或全量，其他尚未收敛的版本契约仍待处理，完整重建未完成。

### 附件身份校验有界分批

- 保存中的文件存在性、播放分段冲突、关系归属检查统一按 400 ID 分批，保持同一事务内完整验证后才修改关系。
- 新增 405 附件回归覆盖跨批缺失文件拒绝且零写入、完整登记、跨批删除及物理文件保留。附件专项 22/22（attachment-validation-batches.log）。
- 此为批次边界验证，未测最终百万关联性能；无 schema / 实际用户库变更，完整重建未完成。

### 附件用途交换与混合更新故障验证

- 新增同文件 Subtitle / Lyrics 互换、另一关联同时重排的 SQLite 回归；分别在自有与外层事务内注入 INSERT 故障，验证此前 DELETE / UPDATE 一并回滚且作品版本不变。
- 移除故障后同一请求可成功，保留所有关系 ID 与物理文件，作品版本只递增一次。附件专项 21/21（attachment-swap-atomic.log）。
- 本轮新增确定性验证，无 schema / 实际用户库操作，未运行 WinUI / 全量，完整重建仍未完成。

### 附件按差异保存而非整组重建

- FileAttachmentStore 保留未变化关系，仅删除移除 / 改变目标用途的记录，顺序变化直接 UPDATE，新关系才 INSERT；删除按 400 ID 分批，仍在同一事务内校验并更新所有所属作品版本。
- 重排回归安装拒绝 DELETE / INSERT 的触发器，验证仅更新顺序即可成功且关联 ID 不变；附件专项 19/19（attachment-differential-save.log），原故障回滚回归继续通过。
- 本轮未运行 WinUI / 全量或大规模 SQL 基准，无 schema / 实际用户库变更，完整重建未完成。

### 完整附件保存与路径登记统一校验

- FileAttachmentStore.SaveAsync 在删除旧关系前拒绝把版本分段文件作为配套附件，补齐此前只在 RegisterSidecar 路径存在的检查。
- 新回归验证拒绝时已有字幕关系、作品版本号及播放分段均保留，跟踪器无修改。附件专项 19/19（attachment-save-playable-guard.log）。
- 本轮未重跑 WinUI 或全量，无 schema / 实际用户数据操作，完整重建未完成。

### 同一附件文件多用途回归

- 扩展真实 SQLite / Bus 回归：一个物理字幕文件分别关联到共享主文件和另一分段，使用 Subtitle / Other 两种用途。验证文件 ID 复用、关系 ID 独立，库存汇总两种用途且不任取作品归属，媒体详情保留两条参与记录及各自用途。
- WinUI 构建及版本 Bus 3/3（attachment-multiple-uses.log）。本轮增加验证，没有修改数据库结构或实际用户数据；多用途 UI 交互和完整重建仍未完成。

### 文件关联请求在写入前校验

- 登记 / 关联共用 ValidateAttachOptions，拒绝未知用途 / 来源 / 置信度、负顺序、空版本 ID 及非播放文件携带版本参数；在查找或修改实体前失败。移除已被前方 Playable 返回分支覆盖的不可达默认文件写入。
- 回归确认六类无效参数不留下待保存实体修改，文件 / 版本专项 33/33（file-attach-validation.log）。
- 本轮未运行 WinUI 或全量，无 schema / 实际用户库操作；旧非播放资料关联路径仍待替换，完整重建未完成。

### 清除无人使用的通用全量查询

- 删除 MediaLibraryService.GetChildrenAsync / GetByKindAsync / GetStatisticsAsync 及仅被后者引用的 MediaLibraryStatistics DTO；全仓库调用核对确认没有生产或测试调用者。界面同名自动化标识未修改。
- 避免保留按类型无界加载实体图的旧 API，现有分类 / 概览继续使用各自查询。WinUI 构建及分类 / 概览契约 12/12（remove-unused-library-queries.log）。
- 不代表现存全部列表已完成专用投影，无 schema / 实际用户数据操作，完整重建未完成。

### 待处理跨来源排序加入稳定身份

- 时间 / 标题相同后，按 Group、文件或作品 ID、Kind 排序，避免最终聚合分页依赖不同查询的输入顺序。
- 新增同名同探测时间、不同发现时间的三文件逐页回归，验证最终顺序按 ID、总数一致。WinUI 构建及待处理 Bus 4/4（attention-stable-order.log）。
- 这只保证静态结果的确定顺序；仍使用 Offset 与 Bus 聚合，不声称达到并发变更下的游标分页目标。无 schema / 实际用户数据变更，完整重建未完成。

### 共享文件归属在数据库汇总

- GetOwnershipAsync 对直接版本与附件作品关系先 Union 去重，再按 FileId 在 SQLite 计数；每个文件只返回归属数量和候选 ID，只有数量为一时使用该 ID。不再将全部文件 / 作品对加载到内存。
- WinUI 构建及共享版本 / 附件 / 待处理 Bus 6/6（file-owner-db-aggregate.log），验证 SQLite 能执行该聚合，重复版本参与不误判为多个作品，共享作品仍不任取一个。
- 本轮未跑百万关系性能基准，无 schema 或实际用户库变更，完整重建仍未完成。

### 库存用途来自版本与附件关系

- 当前页归属查询同时汇总去重用途，MediaFileSummary 增加 Roles；库存单一用途按关系显示，多用途完整保留在集合中，旧单值 Role 为 Other。具体详情参与仍按其显式版本 / 附件映射。
- 回归将共享可播放文件的旧物理 Role 设置为 Other，验证库存仍由版本关系返回 Playable，且不会错误选择共享作品。WinUI 构建和版本 / 待处理 Bus 6/6（inventory-roles-ui.log）。
- 无关联文件及旧派生图片仍有旧 Role 表示，后续需清除模型字段；未验证多用途 UI 展示，无 schema 或实际用户数据变更，完整重建未完成。

### 文件摘要不回退到旧物理归属

- ToBusFile 删除 file.MediaItemId / MediaItem.Versions 隐式回退；所属作品和分段由查询调用者显式传入。库存唯一归属为空时保持为空，不被残留旧归属覆盖；发现文件的临时作品入口显式提供分段。
- 回归使用有旧归属且实际被两个作品共享的文件，验证库存不任取作品，同页唯一归属文件仍显示正确作品，库存不捏造分段身份。WinUI 构建与版本 / 待处理 / 生命周期 Bus 测试见 file-summary-canonical-owner.log。
- 库存 Role 等旧物理字段仍待最终模型收敛；无 schema 或实际用户库变更，完整重建未完成。

### 文件分组摘要直接数据库计数

- 新增复用库存筛选条件的 CountAsync；无搜索条件的 Files 摘要直接执行计数，不加载候选文件和关系。GroupCounts 保持 All / Files 相同、Organization 为零的既有语义。
- Core 查询 / 计数一致性 9/9，WinUI 构建与待处理 Bus 3/3（attention-db-count-core.log、attention-db-count-ui.log）。
- All 分组及带搜索摘要仍待专用查询收敛，不将此优化称为整个待处理页数据库分页完成。无实际用户库或 schema 变更，完整重建未完成。

### 批量文件状态成功后统一发布通知

- MediaAttentionBus 在重试 / 排除事务成功后发布 MediaContentChangeNotifier；非页面调用也可同步列表和数量，失败不发布。排除页面移除重复 Publish，探测实际执行结束后的通知保留。
- 回归断言含失效目标时通知版本不变、成功时恰好递增一次；WinUI 构建与待处理 Bus 3/3（attention-batch-notification.log）。无布局 / 主题资源变化，未进行真实桌面交互检查。
- 无 schema 或实际用户数据修改，完整重建仍未完成。

### 批量状态写入故障后可重试

- 批量排除 / 重试保存失败后清理本次跟踪状态，避免数据库已回滚但后续操作因遗留修改被阻止。
- 新增四组 SQLite 故障注入：首次更新成功后第二次更新由触发器拒绝，覆盖重试 / 排除及自有 / 外层事务；断言两条记录完整回滚、错误信息保留、跟踪器干净，移除故障后同一服务可成功重试。
- 文件服务专项 24/24（TestResults/batch-state-failure.log）。本轮未重跑 WinUI 或全量，无 schema 和实际用户库操作，完整重建仍未完成。

### 待处理批量操作不再逐条提交

- RetryProbe / ExcludeFiles 改用 Data 批量方法：按 400 个 ID 预取，先检查全部存在，再更新状态并统一 SaveChanges，由现有保存事务提交。不再在 Bus 循环逐条持久化。
- 新回归覆盖后续目标不存在时前面文件的重试 / 排除状态均保持不变、跟踪器无待保存修改，以及有效请求正常应用。Core 文件服务 20/20（attention-batch-atomic.log），WinUI / 待处理 Bus 见 attention-batch-atomic-ui.log。
- 本轮没有再次验证全部事务故障类型或全量测试；无 schema 和实际用户数据变更，跨分组数据库分页等完整重建工作仍待完成。

### 待处理文件候选筛选下推 SQLite

- MediaFileQuery 增加 NeedsAttention，数据库排除 Pending / Excluded，保留失败、无法支持或未关联文件；基于版本参与与文件附件判断关联，计数与分页使用同一条件。
- MediaAttentionBus 不再扫描正常库存再丢弃，仅分页读取候选及其归属。新增回归验证正常主文件 / 附件排除、失败附件保留、Take=1 时总数仍准确。Core 版本查询 9/9（attention-db-filter.log），WinUI / 待处理 Bus 见 attention-db-filter-ui.log。
- 跨分组搜索、排序与最终分页仍在 Bus 聚合，后续继续下推；无 schema 或实际用户数据变更，完整重建未完成。

### 文件库存分页不加载详情图

- MediaFileService.SearchAsync 移除详情 Include 并关闭自动包含，只读取当前页物理文件；流、探测快照、附件及媒体版本不再随库存列表加载。显式 GetAsync(includeDetails: true) 保留详情能力。
- Bus 库存按当前页文件 ID 批量查询唯一作品归属，不依赖旧 MediaItem 导航加载整图。待处理文件读取也复用精简查询，但其最终数据库分页仍待完成。
- Core 文件 / 版本 28/28，新增查询回归后版本组 9/9；WinUI 构建及待处理 / 版本 Bus 6/6。日志 file-inventory-bounded.log、file-inventory-bounded-verified.log、file-inventory-bounded-ui.log。
- 仍返回文件实体，后续需专用库存 DTO、游标和 DB 端待处理筛选；无 schema 或实际用户数据操作，完整重建未完成。

### 移除普通文件登记的附件写入旁路

- UpsertMediaFileRequest 移除未被生产调用的 OwnerFileId，UpsertAsync 不再直接创建 FileAttachment；附件关联继续由专用保存事务以及导入 / 探测事务处理，普通登记只处理物理事实。
- 无效登记回归继续验证已有文件不被修改，失败目标改为不存在的存储根。文件服务 / 附件专项 37/37（remove-file-upsert-attachment.log），Bus 构建日志 remove-file-upsert-attachment-bus.log。
- 本轮无 schema、UI 或实际用户数据操作，旧字段和最终文件模型清理仍未完成，完整重建目标保持不变。

### 文件与缩略图调整后的全量回归

- 当前 Core 全量 331/331 通过（TestResults/rebuild-core-current.log，4m28s）；非 UIAutomation 全量 359 项，357 通过、2 失败（TestResults/rebuild-ui-current.log，1m55s），WinUI 构建成功。
- UI 失败仍为此前已记录的 Dialogs_use_the_shared_dialog_scaffold_without_fixed_minimum_widths 和 Secondary_windows_are_owned_by_the_main_window_without_becoming_embedded_controls；没有新增 UI 测试失败。这两项仍未修复，不算全部通过。
- 同步校正待完成清单：多作品 / 多版本文件参与及文件附件已实现，剩余是旧字段清理、媒体级资料和管理 UI 等，不再将已移除 ParentFileId 列为未完成。
- 未做真实桌面验证及最终规模性能验收，无实际用户数据变更，完整重建未完成。

### 缩略图登记不加载作品版本图

- SetThumbnailFileAsync 的作品校验改为只投影库 ID，关闭自动包含；不再为更新单个缩略图读取完整作品、版本、分段及播放状态。
- 新增 80 版本 SQLite 回归，以 EF 实体实例化拦截器验证注册期间没有物化 MediaItem / MediaVersion / VersionPart。ProbeArtworkTests 9/9（thumbnail-bounded-query.log）。这是查询形状验证，不是十万媒体最终性能基准。
- 无 schema、UI 或实际用户数据操作；派生图片独立模型及完整数据库重建仍未完成。

### 自动缩略图保护手动选择

- 确认派生 Thumb 写入已不触发资料 Revision；补齐旧缩略图入口的手动记录保护，自动生成与清空不覆盖 IsUserSelected 的图片关联，缺少文件引用时也保留用户选择。
- RegisterThumbnail 在登记新文件前检查保护状态，避免被拒绝的自动替换留下文件记录；底层 SetThumbnailFile 同步保护直接调用。ProbeArtworkTests 8/8（manual-thumbnail-protection.log），覆盖有文件 / 缺文件、自动替换 / 清空、关联 ID 与 Revision 不变。
- 仍须将派生图从旧关系模型分离；本轮无 schema、UI 和实际用户库变更，完整重建未完成。

### 缩略图登记与引用原子提交

- 将 Bus 的图片文件登记与缩略图关联两次提交合并到 Data RegisterThumbnailAsync；支持独立事务与外层事务保存点，失败回滚本次登记并清理跟踪状态。
- SQLite 触发器故障回归验证关联插入失败不遗留图片文件或引用，且可成功重试。ProbeArtworkTests 6/6（thumbnail-atomic.log），Bus 构建记录 thumbnail-atomic-bus.log。
- 此项只修复当前路径的事务缺口，未完成派生缩略图从旧 LinkedImages / MediaFile 模型分离；无 schema 或实际用户数据操作，完整重建仍未完成。

### 移除按缓存目录清除图片关联的旧接口

- 设置清缓存已走 IDerivedCacheMaintenanceBus；移除无人调用的 Data / Bus ClearArtworkReferencesUnderAsync 及其目录匹配辅助方法，避免重新引入清缓存顺带删除图片选择的写入路径。
- 首轮接口边界测试发现上一轮新增 AttachmentLinkId 尚未同步精确 DTO 字段预期，已补齐。WinUI 构建与接口边界 / 派生缓存键 / 图片 Bus 回归 5/5（remove-artwork-clear-api-verified.log）。
- 本轮没有清理实际缓存、修改实际图片或用户库，未运行全量和真实桌面验证；旧 LinkedImages 模型等后续收敛仍未完成，不代表完整重建完成。

### 附件关系身份贯穿查询与注册返回

- 文件摘要和播放附件 DTO 增加 AttachmentLinkId；物理文件 Id 继续表示文件实体，关系身份从实际 FileAttachment 记录映射。Data 播放投影与 Bus 列表 / 详情 / 播放映射同步更新。
- 注册附件返回真实保存的关系 ID，不再使用临时 FileAttachment 的新 GUID；新增回归比较数据库关系、注册结果、播放查询及重复登记身份。
- 验证日志 TestResults/attachment-link-identity.log；无 schema 和实际用户数据操作，完整重建未完成。

### 播放和列表自动附件登记传递物理身份

- PlaybackCoordinator 将当前队列条目的 MediaFileId 传给附件登记；媒体库列表 DTO 增加与 Path 同源的 MediaFileId，MediaLibraryPage 自动发现字幕 / 歌词时一并传递，避免多文件作品使用隐式默认目标。
- 增加 Bus 映射断言，验证导入 / 重导入的列表文件身份与物理记录一致。WinUI 构建与相关测试结果见 TestResults/playback-attachment-file-identity.log。
- 本轮只调整身份参数传递，无主题 / 布局 / schema 变化；没有真实桌面播放验证，没有操作实际用户库，完整重建未完成。

### 多文件作品附件不再隐式选择默认文件

- Bus 注册字幕 / 歌词时，若作品关联多个不同物理文件且没有 OwnerFileId，则拒绝歧义；同文件出现在多个版本仍按物理 ID 去重，不误报。明确指定文件后通过既有附件事务保存。
- MediaVersionBus 回归验证歧义请求不遗留文件、明确指定非默认分段文件后归属正确。WinUI 构建及相关 Bus 回归见 TestResults/attachment-owner-choice.log。
- 发现播放侧自动登记附件仍有未传文件 ID 的调用，后续需传递当前播放文件身份；多文件场景目前会报告登记失败而不写错关联。本轮未修改 UI、schema 或实际用户库，完整重建未完成。

### 分段解除的断点引用和事务故障验证

- 增加真实 SQLite 删除触发器故障注入，分别验证自有事务及外层事务：删除失败时保留分段、播放断点和作品 Revision，随后可在同一服务中成功重试。
- 成功解除当前断点所在分段后，该版本的旧播放状态随外键级联删除，剩余分段仍可作为播放入口；主文件、字幕文件及文件附件关系保留。此验证不代表保留已删除断点记录中的播放次数。
- VersionFileLookupTests 9/9（TestResults/detach-resume-atomic.log）。本轮只增加确定性数据回归，无 schema、UI 或实际用户库变更；完整重建未完成。

### 按稳定分段 ID 解除文件参与

- Data / Bus 增加 DetachVersionPartAsync，校验作品、物理文件、分段三者归属及 ExpectedRevision，仅解除选定分段；空版本随之移除，其他版本和物理文件保留。成功后发布媒体库变更通知。
- 新回归覆盖无效分段拒绝、同文件双版本中只移除指定版本、默认版本及物理文件保留、聚合版本递增。原有 DetachFileAsync 仍表达解除该作品全部文件参与，不替代精确分段操作。
- 验证日志：version-part-detach.log、version-part-detach-bus.log。本轮未接入 UI 分段解除按钮，无 schema / 实际用户数据操作，完整重建未完成。

### 文件参与编辑显式指定版本

- Data / Bus 的 MediaFileAttachOptions 增加 VersionId，Bus 原样传递；共享文件可明确编辑选定版本，校验版本属于当前作品。省略版本且存在多条参与关系时继续拒绝歧义，不任取一条。
- 回归覆盖歧义、无效版本、指定版本更新、其他版本不变、分段 ID 保留以及过期 Revision 拒绝。VersionFileLookupTests 7/7（explicit-version-attach.log），Bus 项目构建通过（explicit-version-attach-bus-build.log）。
- 本轮未增加 UI 版本选择入口，未运行 WinUI / 全量套件；无 schema 或实际用户数据变更。完整重建仍未完成。

### 共享物理文件重新探测保留版本参与关系

- CompleteProbe 不再按文件唯一选择版本参与记录；同一物理文件用于多个版本时，保留各版本和分段 ID、名称、版次、默认标记、顺序及手动关联来源。仅新建参与关系初始化 Scan / Exact。
- 新增持久化回归，验证重新探测更新文件大小且不改变上述版本结构、手动标题或重新写入物理旧归属。VersionFileLookup / ProbeArtwork / MediaFileService 相关测试 29/29（TestResults/reprobe-version-preservation.log）。
- 本轮无 schema 和实际用户库变更；未重跑全量或 WinUI 桌面验证。文件附件沿用文件到文件的关系，媒体级资料文件与旧字段清理仍待完成，完整重建未完成。

### 版本切换后的完整回归审计

- Core 全量 322 项：314 通过、8 失败（version-cutover-core-full.log，4m8s）；失败为专辑删除测试仍按物理归属计数，以及封面测试在 CompleteProbe 清理跟踪后继续修改旧实体。计数改用 VersionParts.Any，封面测试使用返回的当前实体，保持原文件保留 / 回滚 / 手动图片保护语义。
- 非 UIAutomation 全量 359 项：356 通过、3 失败（version-cutover-ui-full.log，1m49s）。元数据测试改由版本分段读取文件，元数据组随后 9/9（version-cutover-metadata-verified.log）。另外两项仍为已记录基线：UiContainerFoundationContractTests.Dialogs_use_the_shared_dialog_scaffold_without_fixed_minimum_widths、OwnedWindowContractTests.Secondary_windows_are_owned_by_the_main_window_without_becoming_embedded_controls。
- 修正后分别复验相关测试组，未再次运行全部套件；不将局部复验当作全量绿灯。实际用户库未改动，完整数据库重整仍未完成。
- Core 专辑规则 / 探测封面复验 21/21（version-cutover-core-verified.log）。

### 整理导入提交版本文件关系

- 整理导入完成发现文件复用后，把草稿文件连接到版本分段并清除物理旧归属；草稿 Files 仅作构造缓冲，不随作品持久化。分段记录 User / Exact 来源。
- AdoptDiscoveredFilesAsync 使用版本关联判定预览后是否被其他作品占用，替换物理 MediaItemId 判断。
- 回归不再人为清空导入文件旧归属，而直接断言新提交文件无旧归属且分段来源正确；Core 整理 16/16（organization-version-write-final.log），WinUI 构建及整理 Bus 11/11（organization-version-write-ui.log）。
- 仍存在草稿构造、非播放资料等旧字段引用，尚未完成模型列清理；无 schema 或实际用户库操作，未执行全量及真实桌面回归，完整重建未完成。

### 删除预览覆盖版本与附件文件

- 删除计划从版本分段与文件附件纳入关联文件，按物理文件 ID 去重计数；确认指纹中的文件 / 作品对按稳定顺序排列。尚未迁移的旧资料文件关联暂纳入原查询，待旧字段移除时收敛。
- 新回归从没有物理旧归属的共享主文件开始，删除一部作品后另一作品及版本分段、主文件、字幕关系完整保留，预览正确计数两个物理文件。删除服务 15/15（deletion-version-files.log）。
- 本轮 Data / 测试改动，未重复 WinUI 或全量回归；schema 和实际用户库未改动，完整重建仍未完成。

### 整理导入预览按版本查重

- PreviewImportAsync 的已有路径查询改为 VersionParts.Any，每批 400 个去重路径，不再要求物理文件 MediaItemId 非空。
- 整理回归在成功导入后清空旧物理归属，再执行原预览，断言拒绝且明确原因为路径已在媒体库存在。整理服务 16/16（organization-version-duplicates.log），补充精确冲突断言后单项复验 1/1（organization-version-duplicates-verified.log）。
- 本轮 Data / 测试改动，未重复 WinUI 或全量回归；schema 和实际用户库未改动，整理写入旧字段等仍待清理，完整重建未完成。

### 待整理文件基于规范关联判断

- 新增 Data 批量 GetOwnershipAsync，每批 400 ID，联合版本分段和文件附件的作品归属；无直接作品的附件也可识别为已关联，多作品不任取唯一 ID。
- 待整理文件不再依据物理 MediaItemId 是否为空判定未识别；已关联正常文件 / 字幕隐藏，失败仍展示并在唯一归属时提供作品 ID。新增导入主文件与手动字幕回归，验证正常隐藏、字幕失败显示及作品身份。
- 首次查询触发 SQLite 不支持 APPLY，改为显式 Join 后 WinUI 构建及待整理 / 版本测试 6/6（attention-version-ownership-verified.log）。待整理仍需最终数据库端分页与计数优化，未改 schema 或实际用户库，完整重建未完成。

### 导入预检查询规范归属

- PreflightPathsAsync 改为每批 400 路径的小投影及版本归属查询，不再加载完整文件或读取物理作品 ID。重复输入去重，唯一作品返回其 ID，多作品保留文件匹配且不任取作品；有版本分段时 Role 投影为 Playable。
- Core 归属 / 导入 15/15（preflight-version-owners.log），新增共享文件预检无任意作品 ID 断言；WinUI 构建及导入 / 版本非自动化测试 106/106（preflight-version-owners-ui.log），含无旧归属文件的唯一 ID 预检投影。
- 多归属预检尚未提供完整候选列表，提交端仍要求明确目标；待整理查询仍待切换。没有 schema 或实际用户库改动，未执行全量或真实桌面回归，完整重建未完成。

### 文件资料刷新校验版本归属

- RefreshFileFactsAsync 从目标作品版本分段验证文件，替换旧 MediaItemId 判断，并将明确的目标作品 ID 传入探测请求。新模型下无旧归属的文件可正常刷新，无关作品 ID 拒绝更新。
- Bus 回归验证重复导入保留资料之后可主动刷新文件大小，作品和分段数量不增加；无关作品刷新失败且大小不变。WinUI 构建及版本 / 分类测试 10/10（refresh-version-owner.log）。
- 审查仍发现导入预检与待整理文件查询使用旧归属，后续需继续切换；未改 schema 或实际用户库，未运行全量或真实桌面，完整重建未完成。

### Bus 重复导入查询版本归属

- ImportFileFirstAsync 使用 GetUniqueMediaIdByPathAsync 判定已有作品，不再读取物理文件 MediaItemId；唯一作品正常复用，多作品歧义不任取。新增测试首次导入后无旧归属，允许重复路径时仍返回原 ID / 名称且不重探测覆盖文件大小。
- 测试修正：新增夹具最初误用不存在的 Kind.Movie，改为 Kind.Video；重复调用明确传 rejectDuplicatePath:false。分类往返测试原本依赖物理归属查询而得到零文件，改为 VersionParts 查询并保留原分类 / 数量 / 播放断言。
- WinUI 构建及版本 / 分类 Bus 最终 10/10（bus-reimport-version-final.log）。未运行全量 / 真实桌面验证，无 schema 或实际用户库改动；完整重建仍未完成。

### 直接导入主文件使用版本归属

- 直接导入从 VersionParts 反查已有作品，多作品归属要求显式选择；不再从物理 MediaItemId 判重，也不再把新主文件加入作品 Files 或写入物理归属。
- 旧导入测试夹具补齐版本分段，保留原有标题保护、类别冲突、剧集层级修复 / 不迁移和花絮版次断言；新导入断言物理文件无作品归属。初次 4/10，修正夹具后 Core 导入 10/10（import-version-only-verified.log）。WinUI 构建及导入 / 版本非自动化测试 105/105（import-version-only-ui.log）。
- 跨库默认独立与显式复用规则尚待收录模型完整切换；本轮不宣称导入身份所有规则已完成。非播放旧归属和旧列仍存在，实际用户库未改动，完整重建未完成。

### 临时作品使用版本关系查重

- EnsureProvisionalMediaAsync 通过版本分段查询已有作品，唯一结果直接复用；多个作品时拒绝无目标选择，不任取旧物理归属。新临时作品只建立版本分段，不再写文件 MediaItemId 或作品 Files。
- 回归验证重复调用仅一个作品、新文件无旧归属、探测失败后临时作品及版本仍可读取，共享文件不新建临时记录。Core 24/24（provisional-version-only.log）；WinUI 构建及待整理 / 探测 / 文件边界 6/6（provisional-version-only-ui.log）。
- 直接导入、非播放资料归属及物理旧列清理仍未完成；未改 schema 或实际用户库，未进行全量与真实桌面回归。

### 探测主文件停止写入旧单作品归属

- CompleteProbe 不再设置主文件 MediaItem / MediaItemId，也不再加入目标作品 Files；内部 Playable 关联助手仅更新版本分段和来源。首次探测、重复探测及共享文件明确选择均通过版本关联读取。
- 更新首次探测夹具读取版本分段文件，断言无物理作品归属；共享文件探测同样断言不被写成某一作品独占。Core 24/24（probe-main-version-only.log），WinUI 构建及探测 / 版本 / 待整理 Bus 5/5（probe-main-version-only-ui.log）。
- 预建临时作品、直接导入和非播放资料路径仍有旧归属写入，尚未移除物理旧列。实际用户库未改动，未运行全量或真实桌面回归，完整重建仍未完成。

### 探测事务及规范归属查询（2026-09-28）

- CompleteProbe 使用自有事务或外层事务保存点，异常回滚并清空失败跟踪状态，防止随后 SaveChanges 意外提交。故障注入在分段插入时失败，覆盖新作品 / 附件无遗留、文件事实恢复及成功重试；中断前 Core 29/29（probe-atomic.log），WinUI 构建及相关 Bus 3/3（probe-atomic-ui.log），本轮核对日志确认。
- 探测优先从 VersionParts 反查作品；多作品共享文件时要求 MediaItemId 明确属于这些作品，缺失 / 无关 ID 均在修改前拒绝，避免从空的物理旧归属创建重复作品。单归属使用规范关联定位现有作品。
- 新回归从无物理作品归属的共享文件开始，验证歧义拒绝无修改、明确选择第二作品后作品与分段数量不增加且第一作品名称不变。相关 Core 24/24（probe-canonical-owner.log）。本轮未重复 WinUI，主文件旧归属写入仍待清理；实际用户库未改动，完整重建未完成。

### 重复探测复用文件附件

- CompleteProbe 预取同路径附件并复用物理实体，已存在的主文件 / 附件 / 用途关系保留原 ID；新主文件可以关联已有字幕，不再尝试插入重复路径。保留已登记附件的存储根等物理事实，拒绝把播放分段作为探测附件。
- 探测测试新增连续两次探测，验证两个关系 ID 不变、三个物理文件不增加；再探测第二个主文件复用两个字幕，验证四条关系仍仅引用两个附件。文件服务 17/17（repeated-probe-attachments.log）。
- 本轮 Data 与测试修改，无 schema 或实际用户库操作；未重复 WinUI / 全量测试。探测整体事务、共享主文件目标身份等仍需进一步切换，不作为完整重建完成依据。

### 导入附件复用保留物理事实

- 直接导入仅对新附件应用探测资料，已有附件保留大小、哈希、探测状态 / 错误及可用状态；新附件物理 Role 为 Other，用途留在 FileAttachment，不再写入物理关联来源。
- 共享字幕回归扩为新建 / 已有两种路径，断言无作品归属、只有一个物理记录，已有探测失败资料不被覆盖且两个主文件均可读取字幕，解除一端不影响另一端。Core 导入 / 附件 28/28（import-sidecar-facts.log）。
- WinUI 构建及文件边界 / 版本测试 5/5（import-sidecar-facts-ui.log）。筛选中的 ImportLocalMetadataSmokeTests 实际类名为 NavigationSmokeTests，未被该筛选选中，不能据此宣称桌面导入验证。未改 schema 或实际用户库，完整重整继续保持未完成。

### 探测附件仅经主文件关联

- MediaItemFactory 创建探测附件时不再设置 MediaItem / MediaItemId 或加入作品 Files，物理 Role 为 Other，用途由 FileAttachment.Role 保存。CompleteProbe 不再把附件重新归到作品或调用作品文件关联助手。
- 更新探测持久化断言：作品直属文件仅主文件，两个字幕附件均无物理作品归属，主文件播放投影仍读到两个字幕。Core 文件 / 导入相关 26/26（probe-attachment-ownership.log）；WinUI 构建及文件边界 / 探测封面 / 版本 Bus 6/6（probe-attachment-ownership-ui.log）。
- 尚未完成主文件旧归属及其他附件写入路径的全面切换；未改 schema 或真实用户库，未重复全量测试或桌面检查。

### 可播放文件来源停止双写

- 导入 ApplyPlayableFacts 不再修改物理文件的关联来源 / 置信度；探测 AttachToItem 的 Playable 分支只写版本分段，非播放旧路径暂保留待后续迁移。
- 导入与探测测试分别断言分段来源 User / Scan、置信度 Exact，物理文件来源保持 SystemDefault。首次断言误认为旧物理置信度默认为 None，核对实体默认 Exact 后修正，导入 / 文件服务复验 26/26（association-single-write-verified.log）。未修改物理字段默认值以迎合测试。
- 本轮仅 Data 与测试改动，未重复 WinUI 或全量测试；schema 与实际用户库未改动。完整重整仍未完成。

### 版本分段保存关联来源

- VersionPart 增加 AssociationSource / AssociationConfidence；ConfigureFileVersion 返回实际分段，显式 Attach、探测关联及导入将来源写入该分段。Bus 有分段上下文时只读取分段来源，不再从共享物理文件投影来源。
- 新增开发迁移 20260927125515_VersionPartAssociation，开发迁移数 37，启动 schema 门槛及迁移断言同步。EF has-pending-model-changes 确认无模型漂移。仍未收敛最终单一基线，未迁移真实用户库。
- WinUI 构建及版本 / 导入工作流 Bus 测试 8/8（version-part-association-ui.log）；未进行真实桌面或全量回归。
- Core 文件服务 / 迁移 / 专辑规则 42/42（version-part-association.log），覆盖共享文件两端分别保存 User/Exact 与 Scan/Low。旧物理来源字段仍供尚未切换的非播放附件路径使用，后续需移除；本阶段不宣称物理字段清理完成。

### 文件复用保护与完整 Core 回归

- 新增 RegisterFileAsync 回归：已登记文件的缺失状态、大小、哈希、容器和存储根保持不变；过期登记请求不新增文件 / 分段或递增作品版本。文件服务测试 17/17（register-existing-file.log）。
- 完整 Core 共 317 项，316 通过、1 失败（file-version-core-full.log，3m13s）。唯一失败为分类测试仍仅建立旧文件归属，未建立可播放版本；夹具改为无物理作品归属的独立文件加版本分段，保留全部分类 / 播放 / 排除合集断言，分类测试随后 6/6（version-classification-verified.log）。修正后未重复完整套件，不将局部复验表述为全量绿灯。
- 本轮未改 schema 或真实用户库；完整重整仍未完成。

### 文件登记与关联原子提交

- MediaFileService.RegisterFileAsync 统一版本校验、物理文件登记及作品关联；自有事务失败完整回滚，外层事务使用独立保存点。失败清理跟踪状态，允许重试。复用已登记文件不重新写入探测 / 可用状态。
- Bus 普通文件登记改为一次调用该事务入口，仅成功后通知。文件附件仍使用已有 FileAttachmentStore 事务入口。
- Core 文件服务 16/16（register-file-atomic.log），包含独立事务和外层事务中插入后校验失败无遗留、原版本不变及成功重试；WinUI 构建与相关 Bus 4/4（register-file-atomic-ui.log）。实际用户库未改动，未执行真实桌面或全量回归；非播放资料归属与来源信息仍待新模型切换。

### 显式文件关联携带作品版本

- Data / Bus AttachFileAsync 两种重载都要求 expectedRevision，不再提供无版本入口。修改关系前校验跟踪实体和数据库版本，关联保存继续由现有 EF 聚合并发令牌保护。
- MediaLibraryItem 增加 Revision 投影，待整理页传入候选列表读取时的版本；Bus 在成功保存后发布通知，页面不再重复发布。RegisterFileAsync 传入读取到的作品版本。
- Core 文件服务 14/14（attach-revision.log），新增过期请求与无遗留修改断言 1/1（attach-revision-conflict.log）；WinUI 构建及相关 Bus 4/4（attach-revision-ui.log）。没有真实桌面验证。新文件登记与后续 Attach 的整体事务仍需收拢，当前不宣称所有入口原子化完成；实际用户库未改动。

### 可播放文件的显式关联使用版本归属

- MediaFileService.AttachFileAsync 的 Playable 分支只修改所选作品的版本分段，不再改写物理文件 MediaItemId / Role 或强制单作品归属；明确关联到另一作品可共享文件，解除其中一端不影响另一端播放。跨库限制暂保留，待媒体库收录与存储根切换。
- RegisterFileAsync 保存后读取目标作品的版本分段生成返回 DTO，避免从物理文件旧归属生成作品 / 版本身份。
- Core 文件服务与版本测试 25/25（attach-version-ownership.log），WinUI 构建及版本 / 待整理 Bus 测试 4/4（attach-version-ownership-ui.log）。实际用户库未改动。
- 尚未完成：关联来源与置信度从物理文件迁往版本分段、Attach 的 ExpectedRevision 契约、非播放资料关系和探测 / 导入旧归属写入。当前不能视为文件模型整体切换完成。

### 版本写入允许明确复用文件

- MediaItem.ConfigureFileVersion 明确提供版本 ID 时只定位该版本，允许同一物理文件用于同一作品的多个版本；各版本保持独立分段 ID、名称、版次和顺序。省略版本 ID 且文件属于多个版本时拒绝歧义写入，不任取版本。
- 新持久化测试验证共享文件只登记一次、分段身份独立且重排不变、修改第二版本不影响第一版本、歧义失败不留下待保存修改。版本存储、文件查询及服务相关 Core 29/29（shared-version-write.log）。本轮没有 schema 变更或实际用户库操作；AttachFile 的旧单归属写入仍需后续整体切换。

### 文件级 NFO 与其他附件的事务登记

- 显式指定主文件的 Metadata / Other 附件改走 FileAttachmentStore，与字幕、歌词使用同一事务登记路径；用途保存在关系上，新物理文件不写作品归属。未指定主文件的作品级资料仍待独立关联契约切换。
- 四种附件用途均验证追加、重复登记不变更版本、并发冲突回滚新文件；Core 附件测试 18/18（file-attachment-all-roles.log）。WinUI 构建及 MediaVersionBusTests 2/2（file-attachment-all-roles-ui.log），覆盖共享主文件上的 NFO / Other 关系及物理文件无作品归属。首次测试编译遗漏 EF 扩展命名空间，补齐后通过。
- 实际用户库未改动；未进行桌面或全量回归，完整重建继续保持未完成。

### 共享主文件附件登记

- MediaFileBus.RegisterFileAsync 的显式主文件验证和默认主文件选择均改为作品版本分段，不再从 item.Files 或物理 Role 判断归属。
- 从共享作品的另一端登记字幕，验证 OwnerFileId、调用作品 ID 正确且原作品对应分段同样读到附件；WinUI 构建及版本／歌词相关 7/7（shared-owner-sidecar-registration.log）。未重复全量或真实播放，实际用户库未改动。

### 整理查询使用版本文件

- MediaOrganizationService 路径搜索、存储根／未归库筛选和候选文件加载切换到版本分段；主文件按默认版本及分段顺序确定，不再按物理 Role 任取。导入草稿中尚未建立导航的文件仅按明确分段 FileId 解析，整理采用及文件替换写入仍待后续拆分。
- 原有整理测试 18/18，补充两个共享文件作品都能按文件名搜索且路径正确的回归后 22/22（organization-version-files-verified.log）。未重复 WinUI 或全量；实际用户库未改动。

### 元数据快照主文件使用版本

- MetadataStore 主路径及存储根改从默认版本分段取得，取消 Playable／Other 物理用途回退；共享作品分别读取相同物理主文件的正确路径。无版本的合集 NFO 仍通过明确 Metadata 文件用途读取，不将资料文件放入播放分段；这一剩余旧关联需由后续作品级资料文件模型替换。
- Core 快照及共享文件相关 14/14（metadata-version-files.log）。WinUI 首次 8/11，书籍／电影测试未建立版本、合集 NFO 独立路径被漏掉；已补齐主文件版本并恢复限定 Metadata 资料文件读取，WinUI 构建及预览／刷新／本地导入复测 11/11（metadata-version-files-ui-verified.log）。未重复全量或桌面检查；实际用户库未改动。

### 最近打开与独立关联视频读取

- UserMediaStateService.GetRecentlyOpenedAsync 和 MediaRelatedVideoService.GetForOwnerAsync 改为加载版本分段文件的媒体流；后者移除已无用途的旧文件状态导航，版本状态继续由现有模型加载。
- 增加共享文件的另一作品出现在最近打开记录时，默认分段仍具备正确文件路径的断言。Core 最近状态、关联视频与共享文件相关 13/13（recent-related-version-files.log）。未重复 WinUI 或全量，实际用户库未改动。

### 合集成员版本文件读取

- MediaCollectionService 成员分页改为加载版本分段文件的媒体流；专辑曲目时长聚合改为读取版本文件的流，不再通过旧 Files 归属或物理 Role 确定候选。当前保留既有“每曲目取最大流时长”的统计口径。
- 合集与专辑规则 Core 36/36（collection-version-files.log）。未重复 WinUI、全量或大规模性能基准；实际用户库未改动。

### 播放列表版本文件读取

- PlaylistService.GetAsync 的媒体流与附件加载改为 Versions→Parts→File，并采用拆分查询；PlaylistBus 复用统一的版本主文件选择，移除按旧物理 Role 查找文件的独立分支。
- 新增两个共享同一物理文件的作品位于同一播放列表的回归，验证作品 ID 顺序及路径均保留。Core 播放列表 5/5，WinUI 构建及版本 Bus 2/2（playlist-version-files-core.log、playlist-version-files-ui.log）。未重复全量或真实播放检查，实际用户库未改动。

### 媒体库查询加载版本文件

- 分类封面 SQL 同步改用 MediaVersions/VersionParts 判断排除状态，与分类计数保持一致，不再通过 MediaFiles.MediaItemId 判断。回归采用无旧归属且物理 Role=Other 的排除文件，验证作品和封面都不进入分类摘要；封面与共享文件相关 Core 6/6（version-category-covers.log）。未重复全量、WinUI 或性能基准。

- 后续筛选／排序切换：MediaLibraryService 和 MediaLibraryCursor 删除所有旧 .Files 读取；来源类型、存储根、可用性、排除状态、分类计数、LastModified 排序及游标键均通过版本分段文件计算。共享文件缺失或排除时，所有引用作品按同一规则筛选。
- Core 查询及游标相关 11/11；将共享文件修改时间设为非空后再次 11/11（version-library-filters.log、version-library-cursor-verified.log），覆盖相同时间的 ID 稳定翻页和共享可用性筛选。未重复 WinUI、全量或性能基准。

- MediaLibraryService 的详情、卡片和播放加载均改用 Versions→Parts→File；移除重复的旧 Files 媒体流、状态及附件 Include。库播放文件候选来自分段，取消物理 Role 判断；同文件多版本按默认版本和稳定顺序取分段，避免 SingleOrDefault 歧义。补齐库播放附件加载。
- Core 相关 23/23（library-version-navigation.log），WinUI 构建及详情、版本、整理、生命周期相关 19/19（library-version-navigation-ui.log）。新增跨作品共享文件、同作品多版本的库播放断言。查询筛选、排序及部分写入仍使用旧文件导航，文件模型尚未完成；未重复全量或桌面检查，实际用户库未改动。

### 详情文件列表使用版本分段

- 关联视频同步切换：RelatedVideos 摘要复用版本分段文件投影，并移除关联视频的旧 Files 导航加载，改为加载版本分段文件和媒体流。测试用仅有版本关系、无旧文件归属且物理 Role=Other 的预告片验证作品 ID、版本 ID 和 Playable 用途均正确；WinUI 构建及详情／版本相关 5/5（related-video-version-files.log）。未重复全量或桌面检查。

- 主文件投影随后切换：GetPrimaryMediaFile 以默认／续播分段确定文件，其他候选也必须来自版本分段，删除按物理文件 Role 任取的回退。旧查询已加载的 Files 只用于按分段 FileId 解析实体，不再决定身份或顺序；全部查询导航仍待后续替换。图片技术信息取主文件，避免混读另一文件。
- 新增共享作品详情 Path 断言；WinUI 构建及版本、生命周期、封面、合集相关 10/10（version-primary-file.log）。未重复全量或桌面验证。

- MediaLibraryService 详情加载版本分段的文件、媒体流和附件；ToBusFiles 从版本关系生成条目，不再沿 item.Files 决定文件归属。共享文件在各作品下携带各自的 MediaItemId；同文件多个版本保留各自 VersionId/VersionPartId，附件按主文件去重展开。
- ToBusFile 允许传入明确分段，上下文中的分段决定 Playable 用途、版本标签、顺序及状态；旧无上下文文件摘要仍待后续接口拆分，其他旧 Files 导航尚未删除。
- WinUI 构建及版本、生命周期、封面和歌词相关 11/11（version-detail-files.log），新增共享文件跨作品详情及同文件多版本身份断言。未重复全量或真实桌面检查；实际用户库未改动。

### 单作品路径查找消除隐式归属

- MediaFileBus.GetByPathAsync 通过版本分段查找唯一作品，删除沿 MediaFile.MediaItemId 推断的读取。Data 查询在数据库中去重并最多读取两个作品 ID；零匹配返回空，多作品匹配明确拒绝，不任取记录。同作品多版本不会被视为多个身份。
- Core 共享文件相关 4/4，WinUI 构建及整理／封面／边界相关 15/15（unique-path-owner.log、unique-path-owner-ui.log）。未重复完整测试或桌面检查。作品卡片和详情的其他文件投影仍待整体拆分，不代表所有旧文件归属引用均已删除。

### 显式版本播放的有界读取

- 版本播放关闭不需要的自动导航加载，显式过滤到指定版本；单分段播放进一步过滤目标分段，其媒体流和附件仅随目标文件加载。保留现有封面和人物署名投影，Bus 继续独立读取播放状态。
- 新增 EF 实体物化计数回归，验证两分段版本仅加载两份文件、单分段仅加载一份，其他版本文件不被加载；版本、共享文件和续播相关 Core 21/21（bounded-version-playback.log）。这是加载范围验证，不是十万媒体规模的性能基准。未重复 WinUI 或完整测试，实际用户库未改动。

### 显式分段播放可用性

- GetPartPlaybackAsync 在指定作品和分段验证后检查文件可用性，缺失或排除的文件拒绝生成实际播放请求；恢复 Available 后重新允许播放。完整版本查询仍返回分段信息，不静默丢弃缺失分段。
- Core 版本、共享文件和续播相关 20/20（version-part-availability.log），覆盖 Missing、Excluded 和恢复可用状态。未进行真实播放器、WinUI 或全量回归；实际用户库未改动。

### 默认版本失败清理

- SetDefaultVersionAsync 拒绝夹带待保存修改，重新读取作品版本；失败时回滚自有事务并清除本次跟踪状态，防止稍后的 SaveChanges 提交失败请求中的默认版本变化。继续复用 DbContext 的事务／保存点保护，成功更新关系时递增作品 Revision。
- 新增触发器故障注入：设定新默认版本时数据库拒绝写入，验证旧默认和 Revision 完整、跟踪上下文无待写状态，移除故障后同一预期版本可以成功重试。相关 Core 24/24，收紧异常断言后专项再次通过（default-version-failure.log、default-version-failure-verified.log）。未重复 WinUI 或全量；实际用户库未改动。

### 按作品解除版本文件关系

- 后续契约收拢：删除不指定作品的 DetachFileAsync 重载；Data/Bus 统一要求作品 ID、文件 ID 和 ExpectedRevision，返回提交后的 Revision。事务内读取与验证关系，过期请求不修改关系；拒绝夹带待保存上下文修改，失败清除本次跟踪状态。Bus 成功后发布变更通知，失败不发布。
- 契约切换 Core 26/26、WinUI 构建及相关 8/8（version-detach-revision.log、version-detach-revision-ui.log），包含冲突后关系保留及通知次数验证。此前“不指定作品”描述仅为前序实现，当前入口已删除。文件绑定和探测写入的其他旧契约仍待处理。

- 显式 DetachFileAsync 通过版本分段验证归属，只移除指定作品中引用该文件的分段及空版本；增加目标作品 Revision，不修改其他作品的版本或资料。物理文件与附件关系保留。旧文件归属字段仅在指向当前作品时清空，仍待整个文件模型拆分时删除。
- 无作品 ID 的解除入口通过版本反查拥有者：多个作品引用时拒绝并要求指定作品；仅一个拥有者时转入同一实现，不再任取旧 MediaItemId。
- Core 27/27（version-detach.log），WinUI 构建及相关 11/11（version-detach-ui.log），新增验证同文件多版本、跨作品共享、无目标拒绝及独立 Revision。未重复全量或桌面检查；ExpectedRevision 编辑契约与统一变更通知仍待继续收拢，不能视为完整文件写入改造完成。

### 文件模型阶段完整回归

- Core 全量 309 项中 305 通过、4 失败（file-model-core-full.log）。原因包括 schema 自检仍要求文件身份索引唯一，以及两处迁移清单／计数未跟随第 36 个开发迁移更新；已修正。schema、搜索、层级与归档相关复测 30/30，专辑空库检查另行复测通过（file-model-schema-verified.log、file-model-album-schema-verified.log）。修复后未再次跑全量。
- WinUI 构建通过，全量 357 项中 355 通过、2 个既有窗口所有权／对话框规范失败（file-model-ui-full.log），未出现其他失败。无真实桌面验证，不视为最终验收。
- 当前探测完成、单作品路径查找、文件绑定和解除绑定等仍依赖旧 MediaFile.MediaItemId，物理文件字段拆分尚未完成；此回归仅确认当前阶段的集成状态。

### 文件系统身份仅作为证据

- 登记预校验随后调整：媒体库、存储根和附件主文件存在性／归属检查全部在新建或修改实体前完成。失败请求不遗留 Added 实体，也不改变已有文件的库、根和路径；后续同上下文 SaveChanges 不会意外提交它。文件服务回归 15/15（file-registration-validation.log），包含失败后再次保存的验证。

- UpsertAsync 不再通过 LibraryRootId＋FileIdentity 隐式复用其他路径的文件；无显式 ID 时仅按规范化路径查找。携带 ID 时以该 ID 为目标，目标路径属于另一文件则在变更前拒绝，不再使用 ID 或路径的混合 FirstOrDefault 查询任取记录。
- 文件系统身份索引改为非唯一，保留查找能力；同身份、同哈希的不同路径仍可保有独立稳定 ID。显式重定位保留 ID。开发迁移 FileIdentityIsEvidence 仅替换该索引，当前 36 个中间迁移，最终单一基线仍未完成。启动重建门禁更新为当前版本，不静默修改旧库。
- Data 构建通过，EF 模型无漂移；文件服务和 schema 相关复测见 file-identity-verified.log，覆盖身份相同、路径重复、显式重定位冲突和旧 schema 启动拒绝。仅操作临时测试数据库；未重复 WinUI、完整测试或真实扫描检查。

### 文件资料提升明确作品目标

- PromoteFileMetadataRequest 必须携带 MediaItemId 和 ExpectedRevision。Data 服务通过版本分段验证文件属于指定作品，不再沿物理文件 MediaItemId 导航推断目标；读取、版本检查及保存位于事务中，失败清除待写状态。
- 文件标签提升遵守作品锁、字段锁及用户来源保护。来源记录与资料同次提交，资料或来源变化递增目标作品 Revision，不更新共享文件引用的其他作品。原始 Artist 仍不生成正式人物署名。
- Core 相关 22/22（file-promotion-target.log），覆盖共享文件指定目标、锁定字段、用户来源、过期版本及错误文件关联；现有测试调用同步传入明确目标并建立真实版本。此接口当前没有 Bus/UI 调用，本轮未新增入口、未重复 WinUI 或全量测试。实际用户库未改动。

### 路径播放与已收录查询使用版本关系

- 默认播放文件选择随后切换：SelectPlaybackFileAsync 根据 VersionPart 反查作品文件，数据库过滤不可用文件，不再读取物理文件的 MediaItemId/Role。共享文件可分别作为两个作品的默认文件；缺失时两边均不会选中。备用版本继续按已有媒体质量规则回退。初次相关测试 21/22，一个旧测试仅为默认文件建立版本，已补齐备用版本后 22/22（version-playback-selection-verified.log）。本次未重复全量、WinUI 或真实播放检查。

- 用途筛选切换：Playable 根据 VersionPart 判断；字幕、歌词、元数据及 Other 根据 FileAttachment.Role 判断，同时限定关联所属作品，避免一个共享文件在另一作品中的用途污染当前筛选。Artwork 的旧物理用途判断仍待图片清理阶段删除。回归涵盖同一附件在两个作品下不同用途、无关联文件不作为可播放条目；Core 相关 15/15（version-file-role-query.log），未重复 UI 或全量测试。

- 文件清单查询随后切换：MediaItemId 筛选通过版本分段和主文件的附件关系查找，OnlyUnassigned 仅返回既非播放分段、也未被作为附件引用的文件，不再根据旧单一 MediaItemId 判断。新增测试验证无旧归属字段的主文件及字幕均能按作品检索，且不会混入未归属清单。Core 相关 15/15（version-file-inventory.log）；此次为 Data 查询修改，未重复 WinUI 或完整测试。

- GetImportedPathsAsync 根据 VersionPart 判断文件是否已被作品引用，不再读取物理文件的 MediaItemId。路径播放候选查询、文件选择和 VersionId/PartId 投影均使用 MediaVersion/VersionPart，不再依赖 item.Files 或物理文件 Role。
- 同一物理文件允许被不同作品或同一作品的多个版本引用；路径播放按作品返回结果，优先匹配默认版本，随后以稳定 ID 和分段顺序消除歧义。显式版本／分段播放接口继续保持精确选择。
- 新增回归以没有 MediaItemId、Role=Other 的共享文件验证两个作品的播放结果及默认版本选择。相关 Core 41/41，WinUI 构建及相关 8/8（version-file-lookup.log、version-file-lookup-ui.log）。完整 Core 304 项中 303 通过；一个旧测试未建立播放版本，已补齐版本后通过相关复测 7/7（version-file-lookup-core-full.log、version-file-lookup-verified.log）。测试准备修正后未重复全量。
- 仅切换上述查询，不代表物理文件模型拆分完成；GetByPathAsync 的单作品 Bus 契约和导入／整理中的旧文件拥有者字段仍需继续清除。未修改实际用户库，未验证真实播放器。

### 手动字幕关联的事务保存

- 后续自动发现切换：RegisterFileAsync 的字幕／歌词路径改用同一个事务 Store 的追加操作，保留已有附件。重复登记复用文件及稳定关系 ID，不增加作品 Revision；过期版本拒绝写入且回滚新文件登记。其他类型的登记路径仍待收拢。
- 自动发现切换验证：Core 7/7，WinUI 构建及相关测试 8/8（sidecar-discovery-core.log、sidecar-discovery-ui.log）。未重复全量或桌面检查。

- 媒体库的视频字幕选择改用 FileAttachmentStore：读取当前主文件所属作品的 Revision，统一替换该文件的字幕关系。保留歌词、其他主文件的关系和旧附件物理文件；清除字幕只解除关系。
- 新附件登记、关系替换和作品版本递增在同一事务内完成。过期草稿失败时回滚新文件记录，Bus 仅在提交成功后发布变更通知。
- Core 事务专项 6/6，WinUI 构建及 Bus/接口专项 8/8（sidecar-edit-transaction.log、sidecar-edit-ui.log）。未进行实际桌面验证，未修改用户数据库或媒体文件。
- 音频手选歌词仍使用原有文件级偏好。物理文件字段拆分、最终迁移基线及完整重建流程尚未完成。

### 旧署名列与状态删除

- 从 Audio/MediaItem 实体及当前模型删除 ArtistName、PeopleResolutionState，并删除状态枚举；快照、Data 服务、Bus、UI 和基准种子已不依赖它们。原始 Artist 仅保留在文件探测快照，正式署名来自人员参与关系。
- 开发迁移 RemoveLegacyCreditColumns 删除两列，RestoreQueriesAfterCreditCleanup 恢复 SQLite 重建表时移除的全文搜索、排序索引、祖先视图和层级约束。当前 35 个中间迁移，仍待最终单一基线。普通启动要求新 schema，不自动升级实际旧库；本次只操作临时测试数据库。
- 类型转换和整理撤销测试改为校验真实 PersonId 和 Role 保留，转换媒体类型不推断新职务；旧数据库测试以历史 SQL 准备数据，避免拿新实体模型写已经退休的旧列。新库 schema 检查明确断言两列均不存在。
- 旧署名列/状态的当前清理已完成；下节“仍待删除”的文字记录的是前序阶段，本节为当前状态。它不代表整个数据库重整已完成。
- 验证：Core 初次全量 301 项中 292 通过，9 个历史 schema 准备失败已修复，相关复测 13/13（remove-credit-columns-core-full.log、remove-credit-columns-verified.log）。WinUI 构建及相关 25/25（remove-credit-columns-ui.log），EF 模型无漂移；修复后未重复全量或桌面验证。

### 正式署名取消旧 Artist 回退

- 旧状态契约退休：MetadataItemSnapshot 不再携带 PeopleResolutionState；当前本地资料的 People 始终是明确提供的完整集合（包括空集合）。联网预览对所有类型一致拒绝只有 Artist 字符串而无 People 的人员更新。业务保存不再设置 Legacy/Managed，Data 服务、Bus 和 UI 已无此状态引用；实体中的旧列及枚举仍待 schema 删除。来源文件未提供 People 的语义继续由 MetadataValue.IsProvided 表达，不与本地空集合混淆。
- 该契约切换验证：Core 相关 30/30，WinUI 构建及元数据/人物相关 21/21（people-state-retirement-core.log、people-state-retirement-ui.log）。本次未重复全量测试，未操作实际用户库。
- 写入端后续切换：移除 Factory、直接导入、重新探测、文件资料提升和 MetadataStore 对 Audio.ArtistName 的写入。资料应用不论 Legacy/Managed 都拒绝没有 People 的 Artist 单字段请求；拒绝发生在其他字段变更之前。旧列尚保留，未批量改写历史值。
- MediaProbeSnapshot 将解析后的探测媒体资料（含未拆分 Artist）保存在文件快照 koukeiProbe 节点；导入和重新探测复用此逻辑。保留未知原始 JSON 字段，非对象或损坏源载荷分别保存在 sourceMetadata/sourcePayload；再次探测只替换自己的 koukeiProbe 节点。重新探测不再以临时快照覆盖已有源载荷。此为解析后的探测信息快照，不宣称保存了原始文件标签的全部字节。
- MediaCreditProjection.Artist 在缺少对应人物关系时返回空值，不再因 Legacy 状态使用 Audio.ArtistName；播放、详情、列表和元数据快照共用此规则。带有 &、feat. 或斜杠的旧文本不拆分、不生成新人物。
- 删除 Bus DTO 与界面中的 ArtistIsLegacy 回退标记及“原始署名”展示分支；专辑搜索不再匹配歌曲旧 Artist 文本，也移除专辑统计对未使用 ArtistName 的读取。仍保留按真实人物关系搜索及作品署名显示。
- 旧 ArtistName 列和 Legacy/Managed 状态契约暂时仍存在；后续写入切换已移除业务服务中的 ArtistName 赋值，保留列并不作为正式署名来源。历史列和状态的最终删除仍待实现。
- 音频播放页同时取消库内作品空署名向文件标签的回退，只有无 MediaId 的外部文件继续使用文件标签；没有改动页面布局、主题和输入交互。真实音频播放和桌面检查仍未进行。
- 写入切换验证：Core 全量 302/302（probe-credit-snapshot-core-full.log）；WinUI 全量 349 通过、2 项已有契约失败（probe-credit-snapshot-ui.log）。最后播放器修正后重新构建并通过相关 6/6（probe-credit-player-final.log）；没有修改实际用户库或执行旧数据迁移。
- 回归发现并修复合集成员查询未加载人物关系的问题；合集 Bus 测试现在使用正式人物身份＋作品署名，验证不会误读不同的旧标签值。Core 初次全量 298 项中 296 通过，两个旧回退假设已更新并通过相关 9/9；UI 初次全量 351 项中 348 通过，新增的合集署名失败已修复并通过合集专项 4/4，另两个窗口/对话框失败属于已有基线。最终 WinUI 构建通过。日志 relationship-only-credits-core-full.log、relationship-only-credits-ui.log、relationship-only-credits-verified.log、relationship-only-credits-ui-final.log；修复后未重复全量，也未进行桌面验证。

### 文件附件业务路径切换（当前阶段）

- 后续共享隔离修正：两个 DetachFileAsync 重载只解除指定主文件，不再沿附件关系清空其他物理文件的 MediaItemId。手动 RegisterFileAsync 在存在主文件时只保存附件关系并发布变化，不再调用作品独占文件绑定；返回摘要携带此次关系的 OwnerFileId。同一歌词可手动登记到两首音频，仍只保留一条物理文件记录。相关 Core 14/14，WinUI 构建及专项 7/7（attachment-detach-isolation.log、attachment-registration-isolation.log）；本次未重复全量测试或执行桌面验证。
- MediaFile 移除 ParentFileId、ParentFile 和旧 Attachments 导航，改由 FileAttachment 保存所有附件指向。探测建图、文件登记、导入、整理文件身份替换、媒体/版本/播放列表播放投影均改用关系；DTO 和详情页筛选改用 OwnerFileId。关系用途和顺序用于播放投影，物理文件仍待后续整体转换为 FileEntry。
- 详情资料按主文件展开附件关系，同一物理附件可以显示在不同主文件下。直接导入允许共享已有 sidecar，不把它重新指定给新作品；已经作为播放分段的文件不自动当作附件。解除主文件与作品的关联保留物理附件及文件间关系。
- 新开发迁移 RemovePhysicalFileParent 删除旧列和外键；另加 RestoreFileSearchAfterAttachments 修复 SQLite 表重建移除的 FTS 触发器。当前 33 个中间迁移，仍不可作为最终单一基线发布。初次专项 32/32、WinUI 构建及相关 6/6 已通过；新增双作品共享附件回归及全量测试正在继续。
- 已有文件登记/导入事务切换到新关系，但交互式附件编辑尚未统一接入 FileAttachmentStore 的 ExpectedRevision 保存，物理文件中的 MediaItemId/Role 等旧组织字段也尚未完成拆分。因此这里只确认附件指向的单一存储，不能视为整个文件模型重整完成。
- 完整 Core 293/293（attachment-cutover-core-full.log）；WinUI 构建通过，全量 348 通过、2 个既有窗口/对话框契约失败（attachment-cutover-ui-full.log）。最后补充关系顺序/用途投影后，Core 专项 6/6、WinUI 重建及专项 6/6（attachment-cutover-final.log、attachment-cutover-ui-final.log），EF 无模型漂移。未执行真实桌面或播放器验证，未改动实际用户数据库。

### 文件附件关系基础（前序记录，业务切换见上节）

- 根据最新确认，字幕和歌词跟随具体物理文件，不统一挂在版本/分段上。移除上一轮尚未接入的 VersionAttachment 代码，改为 FileAttachment：稳定关系 ID、OwnerFileId、AttachmentFileId、用途及顺序；同一附件可由多个文件明确引用。
- 数据库约束拒绝重复组合、自引用、负顺序、不合法用途和缺失文件；递归触发器同时检查新增和修改引入的循环。删除主文件只级联删除关系，仍被引用的附件文件禁止删除；解除关系不删除文件。schema 自检包含循环触发器定义。
- 基础阶段新增开发迁移 20260927100043_FileAttachmentRelationships，当时为 31 个中间迁移，仅建立新关系约束，没有增加双写。后续上节已完成旧字段删除和业务投影切换，当前迁移数量以上节为准。
- 此次只更新源码和临时测试数据库，未运行实际用户库迁移。版本级说明文件等需求仍需独立实现；不将这类需求强行映射成字幕文件关联。
- 验证：附件约束及空库 schema 专项 9/9，Core 全量 288/288；WinUI 构建及归档、歌词、文件边界相关测试 8/8；EF 模型与迁移一致。日志为 TestResults/file-attachments-tests.log、file-attachments-core-full.log、file-attachments-ui.log。未进行桌面交互验证。
- 后续补充 FileAttachmentStore 事务保存：一次读取关系及通过 VersionPart 引用主文件的全部作品 Revision；保存校验完整拥有者集合、文件存在性和关系 ID 归属，重排保留 ID，无变化不增加 Revision。更改关系与递增所有拥有者版本在同一事务/保存点完成；失败恢复原关系及版本。未归属作品的主文件暂不开放交互保存，由导入/探测事务处理。已通过附件约束和保存专项 12/12（file-attachment-save.log），包含共享拥有者、新增拥有者导致草稿失效、实体删除、冲突及外层事务中失败回滚。该 Store 尚未接入旧导入/播放/UI 路径。

最新附件事务阶段的 WinUI 构建通过，文件边界与歌词专项 6/6（TestResults/file-attachment-save-ui.log）；该阶段没有重新运行全部 UI 测试或桌面验证。

### 重启时切换数据目录

- 设置页移除运行时递归 File.Move 和即时修改数据路径。现在只持久化预约（源路径、数据库来源 ID、新建目标子目录和归档位置），支持取消；当前会话继续使用原目录，重启后再执行。重置外观/语言不再隐式改变存储位置，环境指定数据目录时禁用位置变更。
- App 在主窗口、播放服务、任务协调器和周期维护启动前，通过归档 Bus 创建原库快照、恢复到新目录并初始化候选服务。归档前和候选初始化后复核来源 ID；成功后才保存活动路径并切换服务，释放旧服务。请求已改变、验证失败、取消或位置保存失败均保留原活动路径及源数据；失败的准备目录和归档不自动删除。
- 新启动进度窗口显示归档、恢复、验证和取消阶段，先于主窗口显示；取消和窗口关闭均请求取消操作，主窗口激活后才关闭进度窗口。复用主题文本/背景/间距及原生控件，按 DPI 调整最小窗口，滚动支持放大文字，提供中英文文案。重启后自动进入设置页显示结果。
- 数据位置成功后保留原目录和归档；恢复任意历史备份的选择入口及旧 schema 的破坏性重建入口尚未完成。当前流程验证了单应用启动顺序；多进程写入隔离、真实重启/断电、480/800/1280 和三主题桌面检查仍未完成，不视为最终重建交付。

### 验证后恢复到新目录

- DatabaseArchiveService.RestoreAsync 读取版本化清单，拒绝越界/异常路径、重复条目、不支持版本及不完整校验信息；仅复制清单中声明的数据库和图片，逐个核对长度及 SHA-256。所有内容先写入独立 incomplete 目录，不覆盖现有目标，不移动正在使用的数据目录。
- 发布前使用完整 schema 定义比较（含列、外键、CHECK、索引、搜索和层级触发器），执行完整性/外键检查，并再次验证快照中的引用图片。旧 schema 不自动迁移，必须由匹配版本的应用恢复；失败保留源库、归档和未完成目录。
- 当前持久图片恢复为新目录的 Assets，实体 ID 和 DatabaseIdentity.OriginId 保持不变；额外历史图片目录保存在 AdditionalArtwork，并保留原清单映射，不擅自重写历史绝对路径。此功能不承诺不兼容旧应用图片路径在新应用中可直接使用。
- 新增 IDatabaseArchiveBus，备份默认包含当前数据库及 Assets，可显式附加历史图片目录；恢复明确只写新目录。同步 SQLite Backup API 经后台任务执行，UI 不需要直接访问数据库或移动文件。恢复接口本身不切换活动目录；设置迁移现已接入上述重启流程，旧库重建与历史备份选择入口仍待实现。

### 归档与资产回收协调

- DatabaseArchiveService 与 ArtworkMaintenanceService 共用数据库目录中的文件句柄锁。归档从 SQLite 快照到图片复制、清单验证和最终发布期间持锁；回收在恢复隔离文件、处理登记资产和扫描孤立文件之前持锁。不同服务实例及采用此协议的进程不能同时执行这两类操作，等待可取消；释放后保留锁文件，避免路径被重新创建造成锁失效。
- 发布归档前按快照中媒体、人物、公司真实引用检查图片：必须包含 Assets 根目录，已复制文件的长度和 SHA-256 必须匹配数据库。漏选目录、缺图、同长度损坏均拒绝发布完成目录，保留 incomplete 归档及源资料。尚无 ArtworkAssets 的历史 schema 继续按调用方提供的旧图片目录归档。
- 此项保护当前持久资产模型，不代表暂停全部业务写任务、恢复目录切换或旧缓存目录归档已经完成。未做独立进程压力测试、真实进程崩溃或桌面重建流程验证。

### 周期维护与历史保留

- IDataMaintenanceBus 在成功初始化、恢复刷新任务之后后台执行一轮，并每小时执行；关闭主窗口取消。每阶段使用独立 DI scope，顺序执行 2 GiB 派生缓存回收、持久资产七天宽限回收、数据库记录保留。单阶段失败写入已有诊断，继续其他阶段；同一协调器串行化维护轮次，不启动并行清理。
- DataRetentionService / IDataRetentionBus 删除过期且不处于失败冷却期的提供方缓存；扫描、资料刷新和整理建议任务按 CompletedAt 保留至少 30 天。只选择明确结束状态；运行中、缺失完成时间及仍有待处理/待确认子项的任务保留。原始媒体、实体、字段来源、建议结果及可撤销操作历史不参与保留清理。
- 每张表每轮最多删除 256 行；先逐批删除符合条件的子记录，待子记录清空才删除父任务，避免大任务的一次性级联删除。资格查询和删除共用 SQLite 写事务，取消或任一步数据库失败均回滚本轮数据库清理。大历史可能在多轮后清空。
- 扫描状态改为显式枚举，保留整数存储。开发迁移 20260927090926_BoundedDataRetention 增加任务状态/完成时间/ID 索引，当前共 30 个中间迁移；最终单一基线仍未完成。长期后台运行、最终规模清理基准及归档/目录切换与维护的整体互斥尚待验证。

### 整理操作与派生缓存解耦

- 导入预览指纹及整理撤销的合集结构指纹不再包含派生图片；保留正式 ArtworkAsset 关联的哈希、用途、顺序、来源及用户选择校验，并移除结构快照加载旧缓存图片的 Include。生成或替换缓存不会使未改变的导入草稿失效，也不会阻止撤销清理新建合集。
- 行为测试验证无缓存、首次生成和替换缓存的预览令牌一致，旧令牌仍能提交；生成缓存不增加合集 Revision 且撤销可删除空合集，手动正式封面增加 Revision 并使撤销保留合集。这是旧关系移除前的行为修正，LinkedImages 表和派生 MediaFile 记录尚未删除。

### 派生缓存源身份与内容修订

- 音频内嵌封面、视频缩略图、系统缩略图及播放器时间点预览统一通过 IDerivedCacheKeyBus 取得缓存键，包含稳定文件 ID、ContentRevision、生成器及版本、用途、尺寸和时间点。播放器预览不再使用会话随机目录，可以复用跨会话缓存。正式 ArtworkAsset 尚未接入派生缩放生成器。
- MediaFile.ContentRevision 使用正整数 CHECK 与 EF 并发令牌；大小、修改/创建时间、哈希或文件系统身份变化递增，改路径和探测状态不递增。时间比较统一到 SQLite 转换器的 100 微秒精度，避免反复读取同一文件导致缓存失效；物理事实未变时只读查询，不开启写事务。仅凭物理事实无法检测大小、时间等证据均未变化的字节替换，仍需后续内容探测。
- 缓存可先登记未导入文件，普通及整理导入接管原有 ID，并重新绑定版本分段；GetImportedPathsAsync 只排除已关联作品的文件，避免预览后无法导入。参数校验发生在文件登记前。列表处理中单个文件消失或不可访问不再中断其余缩略图。
- 新增开发迁移 20260927083123_FileContentRevision，该阶段共 29 个中间迁移。采用原表 ADD COLUMN 和列 CHECK 保留全文搜索触发器，启动要求当前版本。最终单一基线、独立 FileEntry、旧 LinkedImage/MediaFile 派生关联移除仍未完成。

### 派生缓存发布收拢

- GenerateAsync 给视频生成器分配唯一受管暂存目录，生成完成后读取最多 32 MiB 的完整输出，再由缓存服务原子发布。生成期间不长期持有服务锁，暂存目录持有跨实例文件占用标记，Clear/Trim 在遍历及删除前检查并跳过。取消、生成异常、空输出、返回外部文件均不发布，清理当前暂存文件。
- 媒体列表视频缩略图和播放器时间点预览已接入此方法，UI 不再创建视频缓存输出目录，FFmpeg/mpv 只写被分配的暂存位置。已存在的完整缓存直接返回并记录访问，不重复调用生成器。原生生成器本身的解码算法未更改。

- DerivedCacheMaintenanceService 新增原子发布，经 IDerivedCacheMaintenanceBus 提供给 UI。发布、清空与容量回收共用服务锁；图片先写同目录临时文件，再原子替换，取消或发布失败清理临时文件，已存在且被占用的缓存不会先被删除。
- 发布校验受管命名空间、图片/负缓存扩展名、空值规则及文件系统链接；拒绝写入 Assets 或其他外部路径。正缓存发布成功后由同一服务清除对应负缓存标记。
- 音频封面和负缓存不再由 MediaThumbnailResolver 直接写入/删除；VideoThumbnailCache 移除独立的旧版本缓存清理，统一由缓存服务回收。视频缩略图和播放预览也已通过 GenerateAsync 分离生成与发布；源 ID、内容修订、尺寸和生成器版本键已接入上述四类入口，旧 LinkedImage/MediaFile 派生关系仍存在。

### 封面拼图与资产引用状态

- ArtworkMaintenanceService / IArtworkMaintenanceBus 每次最多回收 64 个登记资产，要求无引用至少七天，并在 SQLite 写事务内重新检查媒体/人物/公司引用。正式图片准备持有禁止删除/替换的读取句柄，导入、整理预览/提交、人物/公司编辑及媒体资料应用在成功、取消或异常时释放。占用文件跳过，不阻塞本地编辑。
- 回收先移动到 Assets/.gc，删除资产行提交后才删除隔离文件；失败恢复原路径。下次维护按隔离文件中的实体 ID 检查数据库，未提交删除则恢复，已提交则完成清理。原路径重新发布不会被后续隔离文件删除误伤。仅操作应用管理目录，不跟随目录/文件链接。
- 未登记图片只扫描 Assets/Images 下应用哈希命名及已知图片扩展名，创建和修改时间均满七天后才参与回收；再次检查相对路径/哈希没有登记记录，并遵守准备期间读取保护。每次最多检查 64 个目录项，持久游标以常量内存逐批遍历，目录变化可能推迟到下一次环绕扫描。未知文件名、外部媒体、近期文件保留。
- 应用成功初始化并显示主窗口后通过独立 DI scope 在后台运行维护，现已接入上述每小时调度，结果写入已有诊断，失败不阻断浏览；初始化失败不执行。完整归档与维护互斥，以及断电和目录替换的真实桌面故障场景仍未验证。

- 分类、播放列表和合集成员封面共用 ArtworkCoverQuery，优先正式 Thumb/Primary 资产，再回退派生缩略图。SQLite 完成排序、路径去重和每组最多四张的限制，不再读取全部文件/图片对象后在内存截断。分类沿用排除文件过滤，播放列表沿用条目顺序，合集沿用最新成员顺序并加入稳定 ID。
- 结果中的正式图片按相对路径解析到当前数据库旁的 Assets；缺失文件保留用户选择。测试通过 SQLite Backup API 复制数据库到新目录，验证封面查询重新解析新根目录；此测试不代表完整备份恢复 UI 已完成。
- MediaArtwork、PersonArtwork、StudioArtwork 的数据库触发器在同一写事务内维护 ArtworkAsset.UnreferencedSince，覆盖插入、替换、解除及实体级联删除。共享引用未全部解除时保持空值；重新引用取消旧计时，之后解除重新开始。schema 自检比较触发器定义，拒绝缺失或篡改。
- 新增开发迁移 20260927075230_ArtworkReferenceLifecycle，该阶段共 28 个中间迁移。实际回收已通过独立 Bus 接入后台维护：读取句柄保护准备/保存，事务内重新检查引用，隔离暂存支持失败及中断恢复；现已补充周期调度，大数据长期回收仍需验证。

### 身份、事务和编辑

- 媒体、媒体库、播放列表增加整数 Revision 并配置 EF 并发令牌；媒体资料和人员编辑使用 ExpectedRevision。
- 人员、公司、分类、来源和正式图片关联变化更新媒体版本；默认文件循环外键已移除，新媒体及默认版本、分段、文件通过一次 EF 保存原子提交。
- 人物参与使用稳定 CreditId。ID 贯穿 Data、Bus、编辑草稿；修改职务、角色、署名及重排保留 ID。人物组顺序与组内顺序分开，规范化角色与职务组合唯一。
- 公司名称不唯一。公司写入明确区分已有 ID、新建草稿和提供方身份；取消按名称自动复用。TMDB 公司来源 ID 贯穿映射。公司选择器支持本地分页、零作品记录、新建草稿、辨识备注和顺序调整。
- 合集导入明确选择已有 ID、新建草稿或不设置合集。普通导入不再按名称复用电影合集、剧集、有声书系列或广播。专辑预填不扫描已有同名专辑；新草稿按来源目录隔离。合集 ID 经草稿持久化、拆分和提交保持一致。
- 共用合集选择器提供每批 60 项、原生虚拟化、过期搜索取消、重试和中英文资源。
- 标签和流派按 NFKC、去首尾空白及不变大写规范化名称批量复用；数据库表达式唯一索引拒绝规范化重复。不会将这一规则用于人物、公司或作品。
- 播放列表多次保存的删除、重排与其他写操作使用事务；编辑和重排检查页面所持 Revision，包括没有字段变化的旧请求。故障注入验证中途失败不留下部分顺序或条目。资料编辑失败保留对话框输入。

### 单一包含关系

- 新增 `MediaMembership`，以 ChildId 为主键保证单一直接父级，顺序属于关系；真实外键只级联删除关系，不删除另一端作品。
- 数据库 CHECK 拒绝自引用与负顺序，INSERT/UPDATE 触发器用递归查询拒绝循环；schema 自检比较触发器定义，不能用同名空触发器绕过。
- `MediaHierarchyStore` 提供递归祖先、后代查询和批量关联事务；校验实体、媒体类型以及孩子、原父级、新父级的预期版本。
- 独立调用拥有事务；加入导入或整理的外层事务时使用保存点，不提前提交外层工作。失败时恢复关系和版本，解除关联不删除作品。
- 已从实体、映射及 schema 移除 12 个重复类型父键，以及公共 ParentId、TopParentId。包含关系只保存在 MediaMembership；MediaItem 通过 Membership/Members 导航读取，不保留旧字段或双写。
- 导入、合集管理、成员计数/分页/封面、删除、资料保存、类型转换、整理 SQL、撤销、最近播放和 Bus 映射已切换。DTO 的合集、剧集、季 ID 仍按业务含义投影，单集移出季后不再显示季 ID。
- 剧季编号唯一性通过关系表触发器检查，覆盖新增关系、移季和修改编号。搜索和有效排序索引在中间 schema 重建后重新建立。
- 已移除持久化 TopParentId、外键与写入逻辑，使用只读递归 MediaRoots 视图投影根祖先。移动季不再逐个更新单集根键；详情、合集查询、元数据快照及整理撤销使用计算结果。解除季归属后，单集根节点为季，剧集 DTO 不会误用季 ID。
- 新增回归验证同名剧集间移季、剧集改名和解除季归属均不改变单集 Revision 或审计时间，并拒绝同名错误定义的祖先视图。EF Core 8 的批量删除不能携带此自动加载的只读导航，直接表删除查询使用 IgnoreAutoIncludes；后续专用投影切换仍需收拢自动加载。
- 关系变化更新孩子、新旧父级 Revision；上下文保存与整理 SQL 都在事务内完成。新增竞争测试验证旧请求解除关联失败时，获胜关系及版本保持完整。跨类型写入在保存事务内校验，数据库拒绝循环、自引用、重复父级及负顺序。
- 整理新建合集的撤销指纹在全部关系提交后捕获；撤销先在事务内校验，再移除成员及空合集，避免自身版本更新被误判为外部修改。
- 普通启动拒绝仍含旧父键的 schema，不会自动执行删列；四种旧结构专项验证旧关系值、记录数和迁移历史均保持不变。当前仍有中间迁移链，完整归档、单一基线与重建 UI 待实现。

### 独立作品之间的关联

- 新增 MediaRelations，以稳定 GUID 标识关系，SourceId/TargetId 均为真实媒体外键；源、目标、关系类型组合唯一，数据库拒绝自引用、负顺序和未知类型。
- 有声书→书籍、有声书系列→书籍系列、MV→歌曲通过此表保存。移除原 LinkedBookId、LinkedBookSeriesId、LinkedMusicId 及对应导航和索引；这些关系不参与 MediaMembership 包含树。已有花絮关系仍使用独立 MediaRelatedVideos 表。
- 两端均可读取同一关系记录，重排保留关联 ID；保存校验两端媒体类型、实体存在性和全部受影响作品的预期 Revision。关系与版本在单一事务或外层事务保存点内提交，失败恢复旧状态。
- 类型转换清除不再适用的关系，整理快照保存完整关联身份、方向和顺序，撤销可恢复。删除任一端只移除边、不删除另一作品，同时更新存活端版本。
- 新增 IMediaRelationsBus，契约不包含 Data 类型；成功保存发布现有媒体库变更通知，并将并发冲突转换为 Bus 异常。尚未新增关系编辑 UI。

### 查询

- 普通媒体列表支持包含 ID 的游标，后续页复用总数；分页先选键，再只为本页 ID 加载资料，避免 split query 反复执行全库筛选排序。
- 新增媒体、人物和公司有效排序名索引；实测游标页执行计划使用媒体类型与有效排序名索引。
- 媒体、物理路径、人物、公司具备 FTS5 trigram 搜索和数据库触发器维护。短中文及含通配字符的输入采用字面子串查询。
- 相似媒体在数据库筛选、计分、排序和限制数量，再读取结果资料。
- 人物候选的代表作品按当前候选页查询，并通过窗口函数在去重后选前三项；不再为每个候选重复扫描全库。

### 图片、缓存和维护基础

- 探测/文件优先导入与整理导入已接入正式资产准备。Bus 的 ArtworkFiles 明确区分 IsDerived；UI 生成的缩略图标记为派生，其他图片通过现有图片存储复制到 Assets，再在事务外准备物理事实。工厂拒绝未经准备的正式图片和伪装为派生的海报；Data 保存时按内容复用资产，正式图片不再创建 LinkedImage / Artwork MediaFile。整理预览按内容哈希计算稳定指纹，预览不登记资产，提交时才与作品一并登记。重扫保留用户选图、图片字段锁以及用户来源的明确清空。派生 Thumb 仍写旧 LinkedImage / MediaFile，下一阶段需独立缓存引用并移除旧图片表；分类及播放列表拼图查询已切换到正式资产优先。

- 媒体联网/编辑元数据图片写入切换到 MediaArtwork → ArtworkAsset，MetadataStore 在事务外准备文件，事务内与资料一起保存；快照返回资产哈希、尺寸和当前持久路径。媒体卡片、详情正式图片区、关联作品、合集详情和播放条目读取新资产，整理撤销指纹包含正式图片身份，清空关联不删除共享资产。探测/导入也已接入正式资产，旧正式图片不作为回退。分类/播放列表拼图查询已切换；仍需分离派生缩略图并删除旧表。

- 人物与公司资料图片读写现已切换到 PersonArtwork / StudioArtwork → ArtworkAsset，没有继续写入 LinkedImage / MediaFile。资料保存、只读详情、人物候选、关联编辑器和媒体详情演职员头像均读取新关联；SQL 先分页投影相对路径，Data 层按当前数据库 Assets 目录解析，实体物化时生成非持久路径。共享哈希只复用图片字节，实体身份不合并。明确清空只解除该实体图片关联，保留资产供其他实体及后续宽限回收使用。
- 人物/公司图片在事务外验证持久路径并计算哈希，事务内与简介、来源身份、锁定状态及 Revision 一起提交。普通启动拒绝此前图片关系版本，避免旧图片关系静默不可见。媒体正式图片已接入同一资产模型；派生缩略图仍需独立，旧表尚未移除。

- 新增独立 ArtworkAsset，内容哈希与相对路径唯一，保存文件大小、格式、尺寸及无引用时间；MediaArtwork / PersonArtwork / StudioArtwork 使用三个实体表和真实外键，位置、来源、手动选择属于关联。共享资产删除受引用约束，删除实体只级联自身关联，媒体图片关联修改更新作品 Revision。媒体、人物和公司正式图片均已接入；旧 LinkedImage / MediaFile 图片关系只剩派生缩略图待移除，没有正式图片双写。
- ArtworkAssetStore 只登记数据库目录下 Assets 内的文件，拒绝路径越界和文件系统链接；事务外计算哈希，调用方事务内按内容身份复用，失败回滚不删除落盘文件。实际图片格式检测/落盘仍由现有 MetadataImageStore 完成。正式图片业务入口已切换；数据库触发器维护无引用状态，七天回收、准备期间读取保护及未登记文件扫描已接入启动维护。

- 正式资料图片的新写入目录为 UserData/Assets/Images。
- 派生缓存维护增加默认 2 GiB 容量回收和显式访问时间记录，跨 MediaThumbnails / SeekPreviews 按最近使用排序，负缓存超过 24 小时即使未超容量也回收。删除前复查目录链接和文件变更；占用文件保留并报告，资产和其他目录不参与。缩略图解析/生成入口在后台记录访问，并最多每十分钟触发一次回收。播放预览新文件也改存应用缓存的 SeekPreviews 目录并记录使用，页面不再自行递归删除预览目录。仍缺其他直接读取入口接入、统一生成键、空目录回收和完整运行生命周期调度，不能称为全部缓存服务已完成。
- 设置页经 Bus 调用派生缓存清理服务，仅清理 MediaThumbnails、SeekPreviews 命名空间，不再递归删除缓存根目录，不再清除正式图片选择。服务不跟随文件系统链接；报告无法删除或占用文件。
- 音频与系统缩略图遵循统一 CacheLocation，尊重环境目录覆盖；音频缺图负缓存 24 小时后重试。
- DatabaseArchiveService 使用 SQLite Backup API、一致快照校验、资料图片复制、SHA256 清单和暂存目录原子发布，不移动源库；现已加入上述资产回收互斥及引用文件校验。尚未接入暂停全部写任务和重建 UI。
- schema 自检覆盖列、外键、索引结构/定义、CHECK、FTS 表/触发器和完整性。校验连接注册应用的规范化函数，以支持表达式索引。
- 初始化器拒绝旧 schema，不会自动清空。旧库重建入口尚未完成，因此中间版本无法直接打开旧库。

## 规模基准

新增 `tests/Koukei.Data.Benchmarks`，独立创建 10 万媒体、1 万人物、100 万参与关系，覆盖多语言和同名记录。每项预热后执行 20 次，保存 SQL、EXPLAIN QUERY PLAN、P95、命令数及内存指标。基准验证各项确实返回 60 条或 12 条，不允许空结果被当作性能达标。

有效报告：`.benchmark/database/20260926T142412-0f570bf7/results.json`。Windows 10.0.26200，.NET 8.0.31，X64，20 逻辑处理器，Intel Family 6 Model 183，约 31.7 GiB 可用物理内存。

| 查询 | P95 | SQL 数量 |
|---|---:|---:|
| 首页 60 条 | 42.5 ms | 6 |
| 6 万条后的游标页 | 22.2 ms | 5 |
| trigram 搜索 | 185.8 ms | 6 |
| 中文短词搜索 | 176.7 ms | 6 |
| 人物候选 60 条 | 372.4 ms | 4 |
| 相似媒体 12 条 | 136.4 ms | 16 |

这些是**当前中间结构的合成热缓存读测试**；没有物理文件、图片解码、网络或并发写入，不代表完整发布验收。相似媒体引入连接内有界名称计分缓存，每次最大托管分配从约 154 MiB 降到约 31.4 MiB；仍需在大量不同名称与真实文件资料下验证。报告副本保存在 `tests/Koukei.Data.Benchmarks/baselines/2026-09-26-windows-x64.json`。早期基准存在时间值编码和缺失媒体库归属问题，相关报告作废；并行构建期间的计时也不用于验收。

## 版本与分段第一阶段

- 新增 `MediaVersion`、`VersionPart`，版本名称和版次归版本，顺序归分段；数据库拒绝同作品多个默认版本、重复分段位置及负顺序。
- 移除 `MediaItems.PreferredMediaFileId` 与对应外键，移除物理文件上的版本名称、版次和分段序号。首次保存不再二次更新作品。
- 导入草稿的版本 ID 贯穿 UI、Bus、Data；按明确 ID 归组，同名版本不会自动合并。现有详情文件投影包含版本及分段 ID。
- 默认切换及删除替换在同一事务中执行；外层事务使用保存点，失败不会留下被提前清除的默认标记。直接编辑分段也递增作品 Revision。
- 版本选择器改用 Bus 的统一身份分组：只按 VersionId 聚合分段，无版本身份的文件独立展示，不再按名称、版次或空标签合并。剧集季逐集显示各自默认版本，不推断整季版本，也不跨单集批量设置默认文件。
- 重新探测文件只更新技术资料，保留已有版本名称、版次、分段身份/顺序及默认选择；回归测试覆盖备用分段重新探测。
- 默认版本编辑已直接切换到 `SetDefaultVersionAsync(itemId, versionId, expectedRevision)`，旧文件 ID 写入接口移除。详情 DTO 携带 Revision，保存返回新 Revision，页面保留选择并显示中英文冲突提示；Bus 仅成功后发布变更通知。版本必须属于当前作品，不能借同名或其他作品的版本更改默认设置。
- 播放状态新增 `UserMediaVersionState`，以 VersionId 为键并记录 PartId；复合外键保证续播分段属于版本。物理文件状态移除播放字段，仅保留歌词偏好。Bus 与播放器保存接口改用明确分段 ID，播放投影携带版本/分段身份，其他分段不会读取该时间位置。进度修改不递增资料 Revision。
- 作品级 `PlaybackPositionTicks` 字段及无分段 ID 的进度写入接口已移除；列表、播放列表和详情进度从默认版本读取。默认播放选择该版本有进度的分段，清空后回到首段；默认版本身份不因续播改变。电影/视频详情的初始选择使用 DTO 携带的 PlaybackPartId，明确文件路由仍优先。
- 新增 `GetVersionPlaybackAsync(itemId, versionId)` 与 `GetPartPlaybackAsync(itemId, partId)`：按明确身份读取有序分段，保留缺失文件状态；共享文件不会混用不同版本进度，跨作品版本/分段读取被拒绝。详情队列携带 PartId，播放器优先使用该接口，明确分段删除后不退回路径猜测。
- 队列同步改为同时核对作品与分段身份；同路径多个身份不再取最后一条覆盖正在播放或待续播状态。没有明确身份且存在歧义时保留原始队列状态。
- 已接入版本队列展开：加载所选版本的全部有序分段，保留当前续播分段、音轨选择和原队列位置；已有明确分段不重复插入。同版本重复出现使用独立队列序列身份，展开同步重映射随机历史索引。
- 分段内前后导航及自动完成优先保持顺序；随机候选只使用版本序列首项，循环单项播放完整版本后回到首段。队列内存进度按分段与版本更新，不再按作品 ID 或路径覆盖其他版本。明确 PartId 的文件重定位会更新播放路径。
- **播放状态切换仍未完成：** 全部入口与队列编辑操作的身份保持、版本详情 DTO 和共享文件选择 UI 仍需继续；原生播放器自动续播/随机/循环的桌面回归尚未进行。未携带分段身份的旧路径入口仍不能区分多个版本引用同一文件，不能视为完整播放验收。
- 当前仍有临时的版本自动加载及单作品文件归属；最终专用投影、FileEntry、附件和播放契约尚未完成。当前迁移链为中间开发结构，不能作为最终重建基线发布。

## 剩余项目（2026-09-30 复核）

当前数据库架构范围已完成矩阵核对，见 design/database-architecture-acceptance.md。以下主要为业务接入、桌面验收及可选性能优化，按用户最新要求暂不继续交互开发；其中文件状态的事务提交契约已有 Data 实现，文件系统探测入口仍独立待接入。

1. 实际用户库已在 2026-09-29 经确认完成归档和原路径原子替换；活跃旧库退役，归档和历史备份保留。新库为空，后续由用户重新导入媒体。
2. 存储根/相对路径、改址 Data→Bus→UI 及主要精确路径索引查询已接入并验证；物理 Role、媒体库/扫描根/扫描 ID、作品所有者和父文件字段均已移除，发现来源移到独立状态记录，版本、附件和资料文档关系已接入。真实 AVI/SRT 移动后已验证 Bus 版本/分段、字幕和续播投影；设置存储根取消/保存改址并实际播放已通过 Light/Dark 桌面验收。电影默认双分段实际播放、主动切换及关闭后续播已验证并修复总播放入口；备用版本选择/独立进度及片尾 EOF 自动连续播放也已验证并修复引擎恢复播放。已恢复存储目录手动发现新文件并交给现有导入预览，明暗桌面确认导入通过；仍需完成扫描根改址后的完整重扫、已登记文件缺失/恢复检测、其他媒体类型的版本/分段播放和其他文件操作验收。
3. 当前 Data 源码已无数据库 Skip/OFFSET，主要连续滚动入口已接入游标。依据用户最新要求，进一步专用投影、跨作品分类词/身份预取和严格规模性能验收暂缓，作为可选优化；正常规模下的查询正确性、分页、虚拟化及可操作性继续保留为验收要求。历史百万关联暖缓存基准仅为参考。
4. 人员编辑的独立进程版本竞争、未提交写入进程终止及重开后的完整性/外键检查已验证；媒体图片保存中断和归档/原路径重建四阶段进程中断也已验证，边界见顶部记录。隔离桌面回归覆盖媒体详情明暗/缺图/长名称、真实视频导入/草稿、各分类、480 等宽度工具栏、播放列表和队列焦点、人物关联编辑、人物/公司作品返回、公司简介取消/保存及图片/外链本地编辑、设置存储根改址及电影版本播放。上述证据均限定各自用例，尚未完成系统高对比度、文字缩放、普通大库持续滚动、外部浏览器启动、其他资产发布失败、Windows LocalSettings 真实重启/路径切换、其他媒体类型和未覆盖的返回路径；真实断电没有验证。严格规模性能、冷缓存与极限压力按用户要求暂缓，不再列为硬性门槛。

以下为历史增量验证记录，旧“尚未完成”描述不代表最新状态；以本节及文档顶部的最新证据为准。

## 验证

预约数据位置切换：WinUI 构建通过，全量 UI/Bus 348 通过、两个相同既有窗口/对话框契约失败。最后补充来源 ID 前后复核后，重建及相关专项 6/6。行为测试覆盖预约/取消不改活动路径或创建目录、过期请求拒绝、设置持久化失败保留旧路径，以及预约后继续保存的数据在重启准备快照中存在、候选库初始化后才提交活动路径并保留原库/归档。初次构建的 Path 命名冲突和静态方法字段访问已修复。日志：`TestResults/data-location-ui-full.log`、`TestResults/data-location-final.log`。测试使用临时数据库和字典设置，不写实际 LocalSettings；本轮未运行真实重启、取消窗口、主题/文本缩放或多实例竞争验证。

新目录恢复：Core 归档/恢复专项最终 18/18；WinUI 构建与归档 Bus/公共接口边界 3/3。验证新目录图片解析、实体/来源身份保持、额外图片保留、既有目标拒绝、取消、清单空字段/版本/路径穿越/重复条目拒绝、长度与哈希不符、漏掉引用资产，以及重新计算文件哈希后仍被 schema 校验拒绝的索引损坏。Bus 测试验证恢复的是备份时状态，原库后续修改仍保留且服务未切换。日志：`TestResults/archive-restore-verified.log`、`TestResults/archive-restore-ui.log`。最后两项空字段校验由最终 Core 专项覆盖；未重复全量测试，未进行桌面激活切换、真实崩溃恢复或大规模归档内存基准。

归档与回收协调：Core 归档/资产回收专项 12/12；WinUI 构建通过，维护/导入图片/人物资料相关 Bus 7/7。新增测试使用独立排他文件句柄验证归档和回收均等待、取消不改变资料、释放后可继续，以及真实引用图片的完整复制、目录遗漏、缺失和同长度损坏拒绝。首次测试中的时间表达式无法由 EF 翻译，改为预先计算参数后通过。日志为 `TestResults/archive-lifecycle-verified.log`、`TestResults/archive-lifecycle-ui.log`。本轮未重复全量测试，没有 schema 变化，未做独立进程压力或实际桌面恢复验证。

周期维护与保留：Core 全量 264/264；WinUI 构建通过，UI/Bus 全量 344 通过、两个相同既有窗口/对话框契约失败；模型快照无差异。新增 Data 测试覆盖 257 条记录分批删除、子表清空后才删任务、近期/运行中/无完成时间/未知状态任务保留、待确认与失败冷却期保留、来源和撤销历史保留、取消及故障注入后整轮回滚；Bus 测试覆盖阶段失败隔离、独立 scope 释放、取消后再次运行、启动即执行及等待阶段取消。日志：`TestResults/retention-core-full.log`、`TestResults/retention-ui-full.log`、`TestResults/retention-model-check.log`。未验证真实桌面一小时周期、长时间运行、大规模锁等待或归档与清理互斥。实际用户数据库、资产和媒体均未操作。

整理与缓存解耦：Core 整理/探测图片相关 20/20；WinUI 构建通过，相关 Bus 12/12。新增三项行为用例覆盖导入预览、自动缓存后的撤销及手动正式图片保护。首轮测试生成不同创建日期导致预览指纹不同，改为固定同一草稿日期；缓存设置改用实际登记/关联服务验证。日志为 `TestResults/cache-independence-verified.log`、`TestResults/cache-independence-ui.log`。本轮未重复全量测试或桌面验证，未改变 schema 或实际用户资料。

统一缓存键：最终 Core 全量 258/258，WinUI 构建通过，UI/Bus 全量 341 通过、两个相同既有窗口/对话框契约失败。新增测试验证各键维度、改路径及跨上下文读取保持稳定、物理事实更新与并发冲突、预览登记后的直接/批量/整理导入接管及默认分段引用、不合法参数不登记文件。首轮发现时间戳精度差异导致重复失效和迁移重建丢失 FTS 触发器，均已修复并由最终全量覆盖；旧迁移测试改为按历史 schema 插入。模型快照无差异。日志：`TestResults/cache-key-core-verified.log`、`TestResults/cache-key-ui-verified.log`、`TestResults/cache-key-model-check.log`。未运行真实 FFmpeg/mpv 解码、跨会话桌面播放或最终规模性能基准；实际用户库及原始文件未操作。

视频缓存生成/发布：缓存专项最终 12/12（`TestResults/video-cache-core-verified.log`），WinUI 构建通过，相关导入/音频/播放器/接口回归 113/113（`TestResults/video-cache-ui.log`）。新增可控生成器测试覆盖两个服务实例之间的清空/容量回收竞争、完整发布、缓存命中、取消、生成失败、空输出和外部路径拒绝；最后增加删除前再次检查生成标记，并重跑全部缓存专项。初次两项失败是测试混用斜杠与标准 Windows 路径，已统一为 GetFullPath。未运行真实 FFmpeg/mpv 解码或跨进程压力测试，也未完成源身份缓存键及旧派生图片 schema 移除。

派生缓存发布：Core 缓存专项 7/7，WinUI 构建通过，相关导入/音频/接口回归 112/112。验证取消保留旧缓存、占用文件保留内容且没有残留临时文件、负缓存转换、命名空间边界，以及发布和清理/容量回收并发执行。Windows 对占用目标返回 UnauthorizedAccessException，测试兼容该错误与 IOException，并继续验证文件保留。日志为 `TestResults/cache-publication-core.log`、`TestResults/cache-publication-ui.log`。本轮未重复全量 Core/UI，未做桌面图片解码或跨进程压力验证，不宣称统一缓存键与全部发布入口已完成。

持久资产回收接入：最终 Core 全量 246/246，WinUI 构建通过，UI/Bus 全量 340 通过、两个相同既有窗口/对话框契约失败。五项回收专项验证七天宽限、引用复核、准备句柄占用、保存后保护、事务失败恢复文件、模拟中断后的恢复/完成删除、64 条批次限制、取消、孤立文件游标、近期及未知文件保留。Bus 导入测试额外验证多图片准备中途失败及成功路径均释放句柄，并通过新维护接口保留当前封面。首次 WinUI 构建缺少 Task 命名空间，已使用完整名称修正；最终日志为 `TestResults/artwork-gc-core-final.log`、`TestResults/artwork-gc-ui-final.log`，专项为 `TestResults/artwork-gc-verified.log`。未做真实断电、进程崩溃、长时间周期运行或桌面视觉验证；模拟中断测试通过人工布置隔离状态验证恢复。所有文件删除仅发生在测试临时目录，未执行用户资料维护。

封面拼图与资产引用状态：最终 Core 全量 241/241，WinUI 构建通过，UI/Bus 全量 340 通过、两个相同既有失败（OwnedWindowContractTests.Secondary_windows_are_owned_by_the_main_window_without_becoming_embedded_controls、UiContainerFoundationContractTests.Dialogs_use_the_shared_dialog_scaffold_without_fixed_minimum_widths）。模型快照无差异。新增测试覆盖资产优先、去重后限制、分类排除、缺图保留、备份目录改变后的相对路径解析，以及跨三类实体共享引用、数据库级联删除、引用替换、事务回滚、重新引用和触发器缺失。初次测试发现 SQLite 不支持 subsec 时间修饰符，已改用兼容的 UTC strftime 表达式；数据库级联测试显式关闭媒体祖先自动加载。最终日志为 `TestResults/artwork-lifecycle-core-full.log`、`TestResults/artwork-lifecycle-ui.log`，专项日志 `TestResults/artwork-lifecycle-verified.log`。未运行桌面视觉检查；七天物理回收、旧派生表移除和完整重建切换仍未完成。

探测/导入正式图片接入：Core 全量 235/235；最后新增整理导入资产预览/提交验证，探测资产专项 3/3，文件与资产专项 13/13。WinUI 构建通过，最终 UI/Bus 全量 340 通过、两个相同既有失败；Bus 导入/整理/接口专项 15/15。覆盖真实本地图片复制、同名作品独立且图片共享、坏图不创建导入条目、重扫保留用户封面和明确清空、两次整理预览令牌稳定、预览不写资产及提交正式关联。接口测试同步确认新增 IsDerived，不向 UI 泄漏准备后的 Data 类型。日志为 `TestResults/probe-artwork-core-full.log`、`TestResults/probe-artwork-final.log`、`TestResults/probe-artwork-verified.log`、`TestResults/probe-artwork-ui-final.log`、`TestResults/probe-artwork-ui-verified.log`。尚未完成旧派生图片表移除、全量拼图查询、统一缓存键或桌面回归。

媒体元数据正式图片切换：Core 全量 232/232，最后补充清空与上一读写版本拒绝启动后，资产/元数据专项 21/21；WinUI 构建通过，全量 UI/Bus 339 通过、两个相同既有失败。首轮合集详情仍读取旧表导致新增失败，已修正并由最终全量覆盖。开发迁移 `20260927071756_MediaArtworkRelationships` 记录媒体导航变化，启动要求此读写版本，模型快照无差异。日志为 `TestResults/media-artwork-core-full.log`、`TestResults/media-artwork-core-verified.log`、`TestResults/media-artwork-ui-final.log`、`TestResults/media-artwork-model-check.log`。未完成探测/导入图片迁移、完整拼图查询、旧表移除或桌面验证；不作为最终发布验收。

人物/公司图片实际读写切换：Core 全量 232/232，WinUI 构建通过，全量 UI/Bus 338 通过、仍为两个相同既有失败；最后增加真实本地图片复制与双实体共享的 Bus 测试，详情/人物资料相关专项通过。验证保存后没有创建 MediaFiles / LinkedImages、详情/候选/关联编辑器读取新资产、清空不回退、共享引用保留、缺图及过期 Revision 不提交部分资料。开发迁移 `20260927070638_CreditArtworkRelationships` 仅记录 EF 导航变化，物理表已由上一迁移建立；启动要求新的读写版本，拒绝旧结构或仍使用旧图片写入的版本。模型与快照无差异。日志为 `TestResults/credit-artwork-core-full.log`、`TestResults/credit-artwork-ui.log`、`TestResults/credit-artwork-ui-verified.log`、`TestResults/credit-artwork-model-check.log`。媒体作品自身图片仍未切换，尚未做桌面图片显示、数据库搬迁后实测和资产宽限期回收。

独立图片资产模型基础：Core 全量 228/228；随后增加登记服务与上一版图片库拒绝自动升级测试，最终资产专项 12/12。WinUI 构建通过，最终 UI/Bus 全量 338 通过、2 个相同既有失败。初次构建发现 Data/Bus 的 MediaArtwork 类型重名，已用 Bus 显式别名修正并由最终构建覆盖。开发迁移新增 `20260927065251_PersistentArtworkAssets`，模型与快照一致，旧版库继续要求明确重建。日志为 `TestResults/artwork-storage-core-full.log`、`TestResults/artwork-storage-verified.log`、`TestResults/artwork-storage-ui-final.log`、`TestResults/artwork-model-check.log`。当前仅证明新结构、数据库约束、登记服务与回滚基础；业务仍使用旧图片路径，未完成生产读写切换、图片尺寸解码、无引用状态维护或资产回收。

派生缓存容量回收：Core 全量 218/218，专项 5/5；WinUI 构建通过，全量 UI/Bus 338 通过、仍为同样两个既有失败。覆盖跨缓存目录最近使用排序、显式访问更新、资产保留、过期负缓存、目录穿越不更新时间、占用文件报告和取消。播放预览改用应用缓存并撤除页面递归删除后，再次 WinUI 构建通过；筛选命中的既有导入缩略图契约测试 1/1，这项测试不覆盖新回收流程。日志为 `TestResults/cache-lru-core-full.log`、`TestResults/cache-lru-core.log`、`TestResults/cache-lru-ui.log`、`TestResults/cache-lru-ui-verified.log`。尚未进行桌面预览生成与长期回收实测，也未宣称完整缓存生命周期完成。

持久图片发布补强：MetadataImageStore 使用有界进程内锁协调不同实例的同内容发布，复用前重新校验 SHA-256；损坏资产通过同目录原子替换修复，有效资产不会替换正在读取的文件。下载和暂存仍在发布锁外，取消或失败清理临时文件。此项不等于 ArtworkAsset 模型完成：独立资产表、各实体图片关联、相对位置和七天无引用回收仍待实施。Metadata 全量 94/94、零警告和错误；覆盖 32 个并发实例、损坏文件修复、源文件不变、取消保留资产和已打开有效资产复用，日志 `TestResults/artwork-publication-metadata.log`。尚未验证跨进程竞争与断电恢复，本轮未重新运行 WinUI 构建。

初始基线：Core 153/153；Metadata 90/90；UI/Bus 323 通过、2 个既有失败。

完成包含关系切换后，Core 全量 197/197；旧结构拒绝升级专项 4/4，覆盖仍含 ParentId 的上一版 schema，验证原关系及迁移历史未变。WinUI 构建通过；本轮 UI/Bus 325 通过、仍为同样的 2 个既有失败。之后修正撤销合集指纹时序，整理 Core 专项 14/14、Bus 专项 11/11，再次 Core 全量通过。日志为 `TestResults/membership-*.log`。

随后完成书籍/MV 横向关系切换及删除端版本更新：Core 全量 203/203；WinUI 构建通过，UI/Bus 326 通过、仍为下列 2 个既有失败。新增关系专项覆盖同名、双向读取、重排 ID、过期版本、目标缺失、类型错误、注入失败回滚、类型转换撤销及删除端保留另一作品；Bus 验证通知仅成功发布、冲突转换及契约边界。日志为 `TestResults/relations-core-verified.log`、`TestResults/relations-ui-verified.log`。数据库保护测试增加仍含 LinkedBookId 的上一版 schema，旧库拒绝启动升级仍保持原值。

版本与分段第一阶段：Core 全量 211/211；WinUI 构建通过，UI/Bus 326 通过、仍为 2 个既有失败。新增测试覆盖单次保存、同名版本独立、明确多分段归组、默认切换/删除替换、直接分段修改递增 Revision、重复位置拒绝以及独立/外层事务失败回滚。EF 检查确认模型与迁移快照无差异。日志为 `TestResults/versions-core-final.log`、`TestResults/versions-ui-verified.log`、`TestResults/versions-model-check.log`；最后的保存点调整由 Core 全量覆盖，UI 构建在该调整之前完成。

- OwnedWindowContractTests.Secondary_windows_are_owned_by_the_main_window_without_becoming_embedded_controls
- UiContainerFoundationContractTests.Dialogs_use_the_shared_dialog_scaffold_without_fixed_minimum_widths

版本身份接入回归：Core 212/212；WinUI 构建通过，UI/Bus 329 通过、2 个相同既有失败。新增行为测试验证同名版本独立、不同标签同 ID 仍归组、默认版本只包含自身分段，以及重新探测保留版本资料和默认选择。日志为 `TestResults/version-identity-core-final.log`、`TestResults/version-identity-ui-final.log`，文件探测专项 11/11 位于 `TestResults/version-probe-regression.log`。剧集季入口同步去除名称推断与跨单集默认设置，现有页面契约回归通过；尚未做桌面交互验证。

默认版本并发契约回归：Core 213/213；WinUI 全量 330 通过、2 个相同既有失败；最后修改后的 WinUI 构建及受影响专项 8/8。测试验证两个相同预期 Revision 只有第一次更改成功、拒绝其他作品版本、详情返回新 Revision、冲突不发布成功通知。日志为 `TestResults/version-revision-core-final.log`、`TestResults/version-revision-ui.log`、`TestResults/version-revision-ui-final.log`。

版本播放状态第一阶段：Core 214/214；WinUI 全量 330 通过、2 个相同既有失败。状态专项 6/6 验证同一文件被多个版本引用时的独立位置、切换分段不复用旧位置、复合外键拒绝跨版本 PartId、状态更新不触发资料 Revision。文件歌词偏好独立测试继续通过。日志为 `TestResults/version-state-core-final.log`、`TestResults/version-state-ui-final.log`、`TestResults/version-state-progress.log`。新增开发迁移为 `20260927055602_VersionPlaybackState`，启动拒绝自动升级此前 schema；模型与迁移无差异。旧开发迁移链的历史文件进度不会猜测成版本进度，正式交付仍需收敛为单一新库基线。

最后修改后的 WinUI 构建通过；歌词偏好专项 3/3，续播投影专项 2/2，明确验证不同分段不回退到旧作品级时间位置。日志为 `TestResults/version-state-ui-verified.log` 与 `TestResults/version-state-projection.log`。新增投影测试是在上述全量 UI 统计之后加入。

移除作品级进度并接入续播分段后：Core 215/215，WinUI 全量 332 通过、2 个相同既有失败。续播专项 7/7 验证第二段保存后重新读取、默认版本身份不变、明确清空后恢复首段及负位置归零；资料更新仍保留独立版本进度。日志为 `TestResults/version-only-core-final.log`、`TestResults/version-only-ui-final.log`、`TestResults/version-only-resume.log`。开发迁移新增 `20260927060726_VersionOnlyPlaybackPosition`，模型与迁移无差异；启动拒绝此前 schema 自动升级。

移除最后一个未使用的作品级位置参数后，WinUI 再次构建通过，详情/续播投影专项 5/5（`TestResults/version-only-ui-verified.log`）。

明确版本读取与队列身份回归：WinUI 构建通过，UI/Bus 全量 334 通过、2 个相同既有失败；Core 文件/状态专项 18/18。新增真实 SQLite Bus 测试验证共享文件在两个同名版本中的独立进度、有序分段、缺失分段保留与跨作品拒绝；纯队列测试验证同路径不同作品/分段不会重新绑定。日志为 `TestResults/explicit-version-ui-verified.log`、`TestResults/explicit-version-core.log`，首次新增接口专项 4/4 位于 `TestResults/explicit-version-playback.log`。开发中一次队列字典类型替换导致编译失败，已修复并由上述最终全量覆盖。

连续分段队列基础回归：WinUI 构建通过，全量 UI/Bus 338 通过、2 个相同既有失败（`TestResults/version-queue-ui-final.log`）。新增纯队列测试覆盖中段续播展开、历史索引映射、已有分段去重、同版本重复出现、同路径分段保留、缺失文件保留、循环首尾和随机候选仅选择版本首项。这里只验证队列算法及编译接入，未驱动原生音视频引擎播放；播放事件身份、队列编辑以及桌面自动续播仍需回归。

再次点击已展开分段保留序列身份的最后修正，经 WinUI 重建和队列/身份/Bus 专项 7/7 验证（`TestResults/version-queue-verified.log`）。

分类词及归档专项 4/4，表达式索引 schema 专项通过。日志位于 `TestResults/database-redesign-*.log`。尚未运行桌面视觉验证。

实际用户数据库、资料目录和原始媒体均未重建或移动，工作区原有未提交修改保留。
