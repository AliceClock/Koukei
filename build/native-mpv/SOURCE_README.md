# 对应源码包：范围与重建

本包保存与二进制构建对应的补丁后源码、依赖与工具链源码、完整 Rust vendor、Opus 模型输入、原生扩展补丁、许可证、构建 recipe、锁文件及逐文件 SHA-256 清单。

删除范围仅限重复的 Cargo registry、Git 元数据、Git 忽略的编译输出、可由保留的 Opus 模型包逐字节重建的未跟踪复制文件、空占位目录、Python 字节码和过时的运行库下载清单。Git 跟踪的源码、文档、测试数据和接口文件不按后缀或大小裁剪。Git 忽略但配置所需的展开后 Meson 子项目（含 Googletest）仍保留，只去掉其重复下载缓存。非 Git 下载包完整保留并按下载哈希展开；忽略目录中的辅助许可证另存于 `supplemental-notices`。LLVM/MinGW 源码也保留，避免把工具链来源转移为额外的下载依赖。Opus 与 FFmpeg 的无 Git 版本文件从原构建导出。

`source-manifest.json` 记录源码文件与相对链接。`original-build-manifest.json`（打包时存在构建清单的情况下）记录最初二进制构建的提交和依赖来源。Cargo registry 不再需要：`sources/subrandr-vendor` 的每个文件及包校验和已与 Cargo.lock 核对，`.cargo/config.toml` 使用相对 vendor 路径。

## 重建

在 Linux 文件系统的空目录解包，不要通过不支持 Unix 符号链接的 Windows 解压器处理源码。采用 `koukei-build/sources.lock.json` 指定的容器 digest，挂载解包目录为 `/source` 后执行：

```bash
python3 /source/koukei-build/rebuild_source.py /source --verify-only
bash /source/koukei-build/rebuild-source.sh
```

重建入口先验证源码清单，再将源码获取/更新/补丁重放改为使用本包中已经打过补丁的快照；编译、链接和安装参数沿用原 recipe。它不会克隆 Git 仓库或下载 Cargo registry。Rust 工具链二进制仍由 rustup 按固定日期安装，需要网络；bootstrap 安装器和通道清单已随包保存并校验。首次获取锁定容器也需要网络。本包不包含完整容器或预编译工具链。

准备步骤修改解包后的 recipe；重复构建应重新解包，不能再次在修改后的目录执行清单验证。若用户有意修改源码，需自行保存修改记录并更新清单，而非跳过失败。修改后产生的 DLL 不会自动继承原发布运行库的验证标记或哈希。

运行库恢复使用 Release 单独附带的 `runtime-release.json`。本源码包不再携带可能过期的下载清单。完整构建日志和 PDB 符号作为 Release 的独立资产保存；它们不是编译源码输入。

## 验证边界

精简不代表字节可复现。关闭网络的 Cargo 图解析、源码文件与许可证核对、从快照重编译的验证结果另见应用仓库的精简报告。复用固定工具链/已编译依赖的 DLL 重编译与全新工具链、全新依赖构建是不同检查，报告必须分别记录。
