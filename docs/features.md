# 功能对照和适用边界

按 [SuckMyDisk v0.10.2 使用指南](https://github.com/kadaliao/suck-my-disk/blob/v0.10.2/docs/user-guide.zh-CN.md) 的工作流程整理。DiskLens 是独立的 Windows 实现。界面采用 Avalonia 和 TKCode.Arc。当前构建目标为 Windows x64，文件枚举、回收、注册表、缩略图、浏览器数据库和占用检查依赖 Windows。

| 工作流程 | Windows 实现和限制 |
| --- | --- |
| 概览和列表 | 可用空间、分类容量条、预选估算、待决定事项、分组三态勾选、搜索排序、恢复说明、跨分类选择、清单确认和逐项结果 |
| 项目 | 识别 Git、Node、Python、Rust、Go、Swift、Maven、Gradle、Ruby、Flutter、CMake 和 .NET 工程标记。检查依赖、构建产物、锁文件和 Git 跟踪情况。默认沉睡门槛 30 天，近 7 天的产物不预选。Python 环境要求 pyvenv.cfg |
| 作品 | 300 张以上且合计至少 50 MB 的连续编号图片。核对序号、同类比例、抽样尺寸和相机信息。借助 ffprobe 核对附近导出视频的帧数、画幅和时间。无匹配或目录混杂时只提供手动回收选项 |
| 开发缓存 | uv 精简、清空与共享虚拟环境组合，npm、npx、pnpm、Bun、Yarn、pip、Cargo、Puppeteer、Playwright、本机 Docker 构建缓存和悬空镜像。Windows 侧另有 NuGet、Gradle、DirectX、Visual Studio 与 Android 模拟器。自定义目录、链接或无法核实的工具会限制操作 |
| 模型 | Ollama 按模型及共享层计量，Hugging Face 与 ModelScope 按仓库识别，LM Studio 走回收站。权重默认不勾选。无法确认的本地模型目录提供管理指引 |
| 大文件 | 安装包和映像从 20 MB 起，其余类别从 100 MB 起。按类型最多列出 50 项。另有全部大文件视图、Windows Shell 缩略图、下载来源主机和访问时间。系统访问时间可能滞后或由后台程序更新 |
| 应用 | 读取 Windows 卸载注册信息、部分便携目录和 Microsoft Store 应用本地数据。使用原生 MSI 或可识别的交互卸载器，其他应用跳转系统设置。已安装程序不保证可从回收站还原。仅在能够确定关联关系时提供应用缓存清理 |
| 应用数据 | 1 GB 以上的数据目录可显示管理提示，涵盖微信、浏览器、飞书、Notion、Docker 和手机备份。应用使用时间参考可读取的 Windows Prefetch。缺少证据不推定为长期未使用 |
| 浏览器 | Chrome 系列、Edge、Chromium、Brave、Vivaldi、Arc、Opera、Yandex、Comet、Dia，以及 Firefox、Zen、LibreWolf、Waterfox、Floorp 的已知配置目录。按实际数据库和资料目录列出历史、下载、Cookie、自动填充、标签页和缓存。Firefox 浏览和下载历史合并。记录按数据库事务处理，多个数据库之间无法整体回滚。同步服务可能重新带回记录 |
| 执行 | 只核验已选范围内的标识、时间、大小、Git、重解析点、文件占用和程序身份。根据实际清理结果更新目录树与清单，保留未完成的内容。运行中的应用可跳过、重试或经确认退出。命令行默认预演，GUI 默认要求核对。独立旧缓存暂存区支持重启后还原 |
| 方块图 | 面积表示分配空间。支持目录下钻、面包屑、资源管理器定位、预览、关联清单项和多路径提示。极小项合并展示，目录列表可展开全部 |
| 其他磁盘 | 切换卷、检测挂载和移除、按卷保存报告，外接盘重点分析项目与帧序列。USB、SD 等外接卷不跟踪实时变更。无法确认系统回收站的位置不会执行回收 |
| 增量和历史 | NTFS 文件 ID 硬链接去重、可用时使用 USN 日志补齐变更，运行期间由 FileSystemWatcher 合并事件。只按变更路径更新已有索引。日志不可用或变更遗漏时提示手动核对，禁止自动回退到完整扫描。一天一份快照、堆叠柱状图、折线、前后对比和新增/消失状态 |
| 系统 | 显示回收站、系统保留、分页和休眠文件。权限允许时统计卷影副本。无法直接测量所有文件系统共享块、压缩和快照的实际释放量 |
| 托盘和更新 | 托盘查看可用空间、打开窗口、刷新、退出。可选 GitHub 发布检查、校验和退出时更新。保留现有程序备份 |
| 命令行 | things、reclaim、hibernate、wake、apps、uninstall、journal、top、scan、bench，支持 JSON、自定义工作目录和语言 |

## 平台差异

- APFS 克隆、FSEvents、Time Machine、Spotlight、Quick Look、Finder 和 Mac 权限助手依赖 Apple 平台。Windows 版本采用上表中的 NTFS、卷影副本、Shell 和系统卸载流程，不安装提权服务。
- Windows 构建不操作 Safari、Xcode、iOS 模拟器、macOS Homebrew、OrbStack 或 Apple 专有媒体库。Windows 开发缓存和虚拟设备按其自身目录结构识别。
- 更换界面框架不代表已经支持其他操作系统。macOS 和 Linux 需要各自的扫描、执行、权限和分发实现。
- 可回收量是估算，尤其是扫描范围以外的硬链接、虚拟磁盘和第三方工具缓存。请按最终结果复核。文件内容和备份完整性始终需要由用户确认。

## 验证范围

自动化测试使用隔离目录内生成的文件、SQLite 数据库、Git 仓库和视频样例，覆盖暂存与恢复、硬链接、锁定、事务回滚、过期计划拒绝、命令行和界面流程。真实卷只做扫描验证。未在用户实际应用、浏览器资料和个人媒体上执行破坏性测试。硬件热插拔、每一种第三方卸载器和跨版本自动升级需在相应环境继续验证。
