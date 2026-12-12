# 磁盘透视 · DiskLens

[下载 Windows x64 版](https://github.com/madoka-chann/DiskLens/releases/download/v2.0.2/DiskLens-2.0.2-Windows-x64.zip) · [使用指南](docs/guide.md) · [功能对照](docs/features.md) · [English](#english)

找出哪一个项目、模型、应用或视频工程占满了磁盘。DiskLens 把磁盘占用、清理依据和恢复办法放在一起，执行前可以逐个核对。

![磁盘透视浅色概览，使用演示数据](docs/images/overview.png)

## 开始使用

1. 下载 [Release](https://github.com/madoka-chann/DiskLens/releases/latest) 中的 Windows x64 压缩包，解压到一个可写的本地目录。
2. 打开 `DiskLens.exe`。程序默认使用中文，首次扫描系统盘，可在右上角选择盘符或文件夹。
3. 展开分类，核对路径、时间、操作方式和恢复提示。点击“已选”可以跨分类取消选择。
4. 想先试界面，可以运行 `DiskLens.exe --demo`。演示模式使用虚构文件，不会执行清理。

**扫描不会删除文件。** 主界面会勾选部分建议项，确认窗口默认禁止执行。可重建的产物可能被直接删除。大文件走回收站，浏览器记录清除后无法撤销。请保留重要数据的独立备份。

Windows 10/11 x64，发布包自带 .NET 运行环境。实机验证环境为 Windows 11 x64、NTFS。无需安装 Python、Node.js 或数据库服务。Git、ffprobe 等外部工具只影响对应功能。

## 能做什么

- 按实际分配的磁盘空间统计，显示共享硬链接、跳过的目录和系统占用。支持多盘、文件夹、NTFS 增量索引、搜索和 CSV。
- 结合锁文件和活跃时间，找出项目依赖、虚拟环境及构建产物。识别渲染帧序列并核对导出视频。
- 查看包管理器缓存、模型仓库、浏览器资料、应用及关联数据。游戏和 AI 工作区优先给出管理指引。
- 在方块图中逐级进入目录，查看文件预览。时间线对比相邻两次按日保存的记录。
- 桌面和命令行共用检查与执行逻辑。支持清理预演、占用检查、逐项日志、缓存暂存与还原。

| 项目和依赖 | 每日变化 |
| --- | --- |
| ![项目](docs/images/projects.png) | ![时间线](docs/images/timeline.png) |

![英文深色磁盘方块图](docs/images/map.png)

以上截图全部来自演示模式。

## 命令行

在解压目录打开 PowerShell。以下指令只分析或预演。

```powershell
.\smd.exe things -v
.\smd.exe things "D:\Projects" --json --no-activity --no-browsers
.\smd.exe reclaim "D:\Projects"
.\smd.exe apps
.\smd.exe journal
```

`reclaim`、`hibernate` 和 `uninstall` 只有明确指定 `--yes` 才会执行。编号来自同一范围的最近一次报告，默认有效期为一小时。更多示例见[命令行用法](docs/guide.md#命令行)。

## 从源码构建

需要 Windows x64、.NET 10 SDK 和 PowerShell 7。首次还原从 NuGet 下载锁定的依赖。图形界面使用 Avalonia 12.2.1、[TKCode.Arc 1.3.3](https://github.com/AIDotNet/TKCode.Arc) 和 Lucide 图标。

```powershell
dotnet build DiskLens.slnx -c Release
dotnet run --project Desktop -- --demo
.\build.ps1 -Test -Publish
```

`-Test` 运行隔离文件测试和中英文界面测试，需要登录到交互桌面。安装 Git、ffmpeg、ffprobe 可运行全部相关用例。`-RecycleTest` 还会将一个新建的小测试文件送入系统回收站。测试不清空回收站。`-Publish` 在 `bin/release` 输出两个自包含可执行文件、便携包和 SHA-256 校验值。该命令只构建本地文件。

| 目录 | 内容 |
| --- | --- |
| `Core` | 磁盘索引、识别、清理计划、执行检查和日志 |
| `Desktop` | Avalonia 桌面应用、托盘、图表、更新检查和演示数据 |
| `Cli` | smd 命令行 |
| `Tests` | 合成文件、数据库、Git 仓库和命令行的集成测试 |

## English

DiskLens is a Windows disk analyzer and cleanup planner with an English and Simplified Chinese desktop UI. Download the [portable release](https://github.com/madoka-chann/DiskLens/releases/latest), extract it, and launch `DiskLens.exe --en`. Add `--demo` to explore synthetic data. The scan is read-only with respect to your files. Review suggested entries carefully before confirming. Rebuildable artifacts can be removed permanently. Personal items use the Recycle Bin where supported. Browser erasure cannot be undone. The CLI defaults to a dry run.

## 来源与许可

本项目是面向 Windows 的独立实现。功能参考 [Kada Liao 的 SuckMyDisk v0.10.2](https://github.com/kadaliao/suck-my-disk/tree/v0.10.2)。Windows 与 macOS 的系统机制不同，具体边界见[功能对照](docs/features.md)。

采用 [MIT 许可证](LICENSE)。保留[原项目许可声明](LICENSE-upstream.txt)及[第三方许可](licenses/)。
