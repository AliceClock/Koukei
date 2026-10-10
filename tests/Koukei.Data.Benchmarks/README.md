# SQLite 规模基准

在仓库根目录运行：

```powershell
dotnet run --project tests/Koukei.Data.Benchmarks -c Release -- .benchmark/database
```

每次在输出目录下建立独立且唯一的子目录；不能指定已有数据库作为目标，不删除旧测试结果。数据包含 10 万媒体、1 万人物、100 万参与关系，以及中英文、重音字符和同名记录。生成库与报告默认被 Git 忽略。

每项先预热一次，再运行 20 次，记录最近秩 P95、P50、返回数量、每次最多 SQL 数量、托管分配和进程工作集。基准包括 60 条首页、6 万条后的游标页、trigram 与中文短搜索、人物候选和 12 条相似媒体。`results.json` 保存硬件、运行时及目标达成状态；添加 `--assert` 可在超标时返回退出码 2。

这是当前中间 schema 的合成读基准。未包含真实文件、图片解码、冷启动、网络、竞争写入或锁等待，不能代替完整功能与性能验收。结构变更后应重新运行；仅在相同硬件、数据与缓存条件下比较结果。

## 独立进程图片保存中断验收

```powershell
dotnet run --project tests/Koukei.Data.Benchmarks -c Release --no-restore -- --validate-artwork-interruption .benchmark/artwork-processes
```

每次建立独立库和资产目录，只终止本命令创建的子进程。在图片发布、MetadataStore 保存 SQL 完成但事务尚未提交时终止，验证重开后的原资料/资产引用、七天宽限、孤立文件回收、原请求重试及 schema/完整性/外键检查。不会读取用户库，不删除旧结果或原始媒体。图片夹具使用原子重命名发布，数据库准备、注册、保存与回收使用生产服务；不覆盖提供方下载、图片解码、备份切换、真实断电或规模压力。

## 独立进程归档与原路径重建中断验收

```powershell
dotnet run --project tests/Koukei.Data.Benchmarks -c Release --no-restore -- --validate-rebuild-interruption .benchmark/rebuild-processes
```

每次为快照完成、完整归档发布、原路径原子替换之前/之后四个阶段各建立独立库和子进程。通过 `Koukei.DatabaseArchive` 诊断监听器停在生产边界，终止子进程后验证原库或全新库可以初始化、归档可恢复原媒体身份及图片、外部媒体哨兵保持，以及恢复库完整性/外键正常。快照阶段的半成品不会被当成完整归档，并可另建完整归档。`results.json` 保存各阶段结果。它不测试操作系统原子替换调用内部、真实断电、设置路径切换或规模压力；不会对用户数据库执行归档或替换。
