<p align="center">
  <img src="docs/images/icon.png" width="100" height="100" alt="DiskLens">
</p>
<h1 align="center">磁盘透视 · DiskLens</h1>

<p align="center">
  在 Windows 上看清空间被谁占用、哪些文件可以重建，以及清理后还剩什么。
</p>

<p align="center">
  <b>简体中文</b> · <a href="README.en.md">English</a>
</p>

<p align="center">
  <a href="https://github.com/madoka-chann/DiskLens/releases/latest"><img alt="最新版本" src="https://img.shields.io/github/v/release/madoka-chann/DiskLens?color=2864DD"></a>
  <img alt="Windows 10 or 11 x64" src="https://img.shields.io/badge/Windows-10%20%2F%2011%20x64-0078D4">
  <a href="LICENSE"><img alt="MIT" src="https://img.shields.io/badge/license-MIT-16836F"></a>
</p>

<p align="center">
  <a href="https://github.com/madoka-chann/DiskLens/releases/download/v0.1.0/DiskLens-0.1.0-Windows-x64.zip"><b>下载 Windows 便携版</b></a> ·
  <a href="docs/guide.md">使用指南</a> ·
  <a href="docs/features.md">功能对照</a>
</p>

一年前的项目里有 12 GiB 的 `node_modules`，另一边是 12 GiB 还没备份的素材。该先清哪一个？DiskLens 把项目依赖、渲染帧、本地模型和个人文件分开列出。展开一个项目，就能看到上次活动的依据、准备处理的路径，以及可以用来重建依赖的命令。

![磁盘透视概览，显示可用空间、磁盘分类、所选项目和预计释放空间](docs/images/overview.png)

## 快速开始

1. 从 [Releases](https://github.com/madoka-chann/DiskLens/releases/latest) 下载 **Windows x64 ZIP**，解压到可写目录。保留同目录中的 `DiskLens.exe` 和 `smd.exe`。
2. 打开 `DiskLens.exe`，选择盘符或文件夹。第一次使用时点击 **开始扫描**。想先看看界面，可以运行 `.\DiskLens.exe --demo`，所有操作都在虚构数据上模拟。
3. 在「项目」「大文件」等分类中展开条目。点底部「已选」检查跨分类清单，取消不准备处理的内容。
4. 打开 **核对并清理**，逐项确认路径、操作方式和恢复提示。清理结束后点「完成」查看更新后的概览。可在「操作日志」查找执行结果和重建命令。

> **清理前请保留独立备份。** 开发产物可能直接删除，浏览器记录清除后无法撤销。移入回收站或暂存区的文件仍会占用磁盘空间。

## 扫描一次，后续按变化更新

- **切换磁盘**　重复点击当前盘会保留页面和进度。最近查看的磁盘或文件夹最多缓存 3 个，每个范围独立保存勾选项。
- **清理结束**　按实际完成的操作扣除文件，重新计算剩余项目和硬链接占用。跳过、失败或取消的项目不会按全部成功计算。
- **实时变化**　在支持的本地卷上，文件通知和 NTFS 变更日志提供更新线索。程序只查询有记录的路径，遇到监听溢出、日志缺失或内容无法确认时保留已有结果并提示。
- **手动重扫**　需要完整核对时按 **F5**，或点击右上角的刷新按钮。清理完成、切盘和插入移动硬盘都不会自行启动全盘扫描。

## 可以检查哪些内容

| 分类 | 常见内容 | 清理时会发生什么 |
| --- | --- | --- |
| 项目 | `node_modules`、`.venv`、`target`、`obj` | 检查项目标记和 Git 状态，删除选中的可重建产物，在日志中保留重建提示 |
| 作品 | 连续编号的渲染帧、导出视频 | 用 ffprobe 辅助匹配成片。只在符合条件时提供直接删除选项，其他情况需手动核对 |
| 开发缓存 | npm、uv、pip、NuGet、Docker | 调用对应工具或处理指定的缓存目录。清理工具的实际释放量可能与估算不同 |
| 模型 | Ollama、Hugging Face、ModelScope、LM Studio | 分析共享模型层，按来源调用工具、删除仓库或移入回收站。默认不选中 |
| 大文件 | 安装包、映像、压缩包、视频 | 核对文件后移入系统回收站。无法确认回收条件时跳过 |
| 应用与数据 | 已安装的应用、便携软件、聊天软件数据 | 可以只清缓存。卸载按应用类型使用系统卸载器或回收站，部分内容仅给出应用内管理建议 |
| 浏览器 | Edge、Chrome、Firefox 等的历史、下载列表、Cookie 和缓存 | 退出浏览器后按所选类别处理。清除下载记录会保留已下载的文件 |

| 项目依赖与恢复命令 | 清理前核对路径 |
| :---: | :---: |
| ![项目](docs/images/projects.png) | ![核对清理计划](docs/images/review.png) |
| **应用与关联数据** | **按日查看空间变化** |
| ![应用](docs/images/apps.png) | ![时间线](docs/images/timeline.png) |

## 看懂空间数字

方块图中各个矩形的面积代表磁盘分配空间，点击目录可以逐层查看。NTFS 硬链接共享文件内容，删除其中一个路径未必能释放空间。概览会把预计直接释放量与回收站、暂存区分开计算。权限不足、系统保留空间、卷影副本和其他程序同时写盘都可能影响最终数字。

![按类别着色的全盘方块图](docs/images/disk-map.png)

<sub>截图均来自 0.1.0 演示模式，项目名、文件和容量均为模拟数据。</sub>

## 使用要求与隐私

- 适用于 Windows 10 / 11 x64。便携版包含 .NET 运行时，普通扫描无需管理员权限。发布文件未做代码签名，可用 `Get-FileHash` 对照发布页的 `SHA256SUMS.txt`。
- 本机索引、报告、偏好和操作日志在 `%LOCALAPPDATA%\DiskLens\State`。项目活跃度可选择参考本地会话与终端记录，默认沉睡门槛为 30 天。
- 程序不会上传磁盘清单。自动检查更新默认关闭，手动检查或开启自动检查时会访问 GitHub。外部工具和卸载器遵循各自的网络设置。
- 默认关闭窗口后会留在托盘。右击托盘图标可完全退出。支持简体中文、英文和浅色、深色主题。

## 命令行

在解压目录打开 PowerShell。以下命令会手动建立一次索引、读取结果、预演清理，最后查看日志。

```powershell
.\smd.exe things "D:\Projects" --rescan
.\smd.exe things "D:\Projects" --json
.\smd.exe reclaim "D:\Projects"
.\smd.exe journal
```

把示例路径换成本机目录。`reclaim`、`hibernate`、`uninstall` 默认只预演，确认后加 `--yes` 才会执行。使用编号前请以同一路径最新的报告为准。详见[命令行使用指南](docs/guide.md#命令行)。

## 从源码构建

需要 Windows x64、PowerShell 7 和 .NET 10 SDK。桌面界面采用 Avalonia、[TKCode.Arc](https://github.com/AIDotNet/TKCode.Arc) 和 Lucide 图标。桌面程序与命令行共用 C# 索引和执行模块。

```powershell
dotnet build DiskLens.slnx -c Release
dotnet run --project Desktop -- --demo
.\build.ps1 -Test -Publish
```

`-Test` 在隔离目录运行文件、数据库、命令行和中英文界面测试，需要可用的交互桌面。安装 Git、ffmpeg、ffprobe 后可运行相关用例。`-RecycleTest` 还会将一个专门生成的测试文件送入回收站。`-Publish` 将自包含程序、便携包和 SHA-256 校验值写到 `bin/release`。

## 文档与反馈

- [完整使用指南](docs/guide.md) · [与原项目的功能对照及限制](docs/features.md)
- [提交问题](https://github.com/madoka-chann/DiskLens/issues)时欢迎附上应用版本、Windows 版本、文件系统和复现步骤。请遮盖私人路径、浏览器记录与项目名称。

## 致谢与许可

DiskLens 是面向 Windows 的独立实现，功能和使用流程参考 [Kada Liao 的 SuckMyDisk](https://github.com/kadaliao/suck-my-disk/tree/v0.10.2)。感谢原项目提供的设计思路。

[MIT 许可证](LICENSE) · [原项目许可声明](LICENSE-upstream.txt) · [第三方许可](licenses/)
