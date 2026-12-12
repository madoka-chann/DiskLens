<p align="center">
  <img src="docs/images/icon.png" width="100" height="100" alt="DiskLens">
</p>
<h1 align="center">DiskLens</h1>

<p align="center">
  See what occupies your Windows drives, what you can rebuild and what remains after cleanup.
</p>

<p align="center">
  <a href="README.md">简体中文</a> · <b>English</b>
</p>

<p align="center">
  <a href="https://github.com/madoka-chann/DiskLens/releases/latest"><img alt="Latest release" src="https://img.shields.io/github/v/release/madoka-chann/DiskLens?color=2864DD"></a>
  <img alt="Windows 10 or 11 x64" src="https://img.shields.io/badge/Windows-10%20%2F%2011%20x64-0078D4">
  <a href="LICENSE"><img alt="MIT" src="https://img.shields.io/badge/license-MIT-16836F"></a>
</p>

<p align="center">
  <a href="https://github.com/madoka-chann/DiskLens/releases/download/v0.1.0/DiskLens-0.1.0-Windows-x64.zip"><b>Download for Windows x64</b></a> ·
  <a href="docs/guide.md">Guide (中文)</a> ·
  <a href="docs/features.md">Feature comparison (中文)</a>
</p>

A dependency folder and a directory of unedited footage might each take 12 GiB. DiskLens groups them by purpose and explains the consequences of each cleanup action. Expand a project to see when it was last active, which paths are selected and how to rebuild the dependencies.

![Overview of drive space, categories and selected items](docs/images/overview-en.png)

## Quick start

1. Download the **Windows x64 ZIP** from [Releases](https://github.com/madoka-chann/DiskLens/releases/latest). Extract it into a writable folder and keep both executables together. The package includes the .NET runtime.
2. Launch `DiskLens.exe --en`. Choose a drive or directory and click **Start scan** if there is no usable local index. To explore the interface first, run `DiskLens.exe --demo --en --dark`.
3. Review individual paths, selected operations and recovery instructions. Open the selection at the bottom of the window to check items across categories.
4. Confirm the plan. When the operation finishes, click **Done** to view the remaining items. The journal includes outcomes and rebuild instructions where available.

> Keep an independent backup. Direct deletion, uninstallers and browser erasure can be irreversible. Files in the Recycle Bin or staging area still occupy disk space.

## How the index works

- Each location keeps its own progress and selection. Repeated clicks leave the active page intact. The app retains up to three recent locations, subject to a memory limit.
- Cleanup checks the approved targets, then updates the existing index from actual outcomes. A cancelled operation keeps the changes already completed.
- Local file events and available NTFS journal records identify individual changes. When events are lost, the app keeps the index and warns that some changes could not be verified.
- Press **F5** or click the refresh icon for a full scan. Switching drives, attaching a device and finishing cleanup do not initiate full scans.

## What you can review

| Category | Examples | Action |
| --- | --- | --- |
| Projects | `node_modules`, virtual environments, Rust and .NET output | Check the project and Git status, remove selected artifacts and record a rebuild hint |
| Rendered media | Numbered frame sequences and nearby exports | Compare exports with ffprobe when available and review recovery options |
| Developer caches | npm, uv, pip, NuGet, Docker | Use the package manager or remove designated cache paths |
| Local models | Ollama, Hugging Face, ModelScope, LM Studio | Account for shared layers and review each model individually |
| Large files | Images, installers, archives and videos | Move selected files to the Recycle Bin where supported |
| Applications | Installed programs, portable apps, associated data | Clear caches, launch an uninstaller or follow app-specific guidance |
| Browsers | Chromium and Firefox profiles | Clear selected categories after closing the browser. Removing download history preserves downloaded files |

| Project details | Review before cleanup |
| :---: | :---: |
| ![Projects](docs/images/projects-en.png) | ![Review](docs/images/review-en.png) |
| **Applications** | **Space over time** |
| ![Applications](docs/images/apps-en.png) | ![Timeline](docs/images/timeline-en.png) |

## Reading the disk map

Click a rectangle to explore a directory. Area represents allocated space. NTFS hard links share storage, so removing one path may free nothing. Protected paths, snapshots and concurrent writes also affect the final number.

![Disk map in dark mode](docs/images/map.png)

<sub>All screenshots use the built-in demo with fictional names and sizes.</sub>

## Requirements and privacy

The portable build targets Windows 10 and 11 x64. Binaries are unsigned. Compare `Get-FileHash` output against the SHA-256 checksums on the release page.

Indexes, reports, settings and the journal are local to `%LOCALAPPDATA%\DiskLens\State`. The app does not upload your disk inventory. Update checks contact GitHub and are opt-in. Third-party tools and uninstallers follow their own network settings. The window stays in the tray by default. Right-click the tray icon to quit.

## Command line

In PowerShell, replace the example path with an existing directory. The first command explicitly indexes that location. The others read the report, preview cleanup and display the journal.

```powershell
$env:SMD_LANG = "en"
.\smd.exe things "D:\Projects" --rescan
.\smd.exe things "D:\Projects" --json
.\smd.exe reclaim "D:\Projects"
.\smd.exe journal
```

The commands `reclaim`, `hibernate` and `uninstall` require `--yes` to make changes. Use the latest report for the same path before selecting item numbers.

## Build and test

Use PowerShell 7 and the .NET 10 SDK on Windows x64. The desktop UI uses Avalonia, [TKCode.Arc](https://github.com/AIDotNet/TKCode.Arc) and Lucide. The app and CLI share the same C# core.

```powershell
dotnet build DiskLens.slnx -c Release
dotnet run --project Desktop -- --demo --en
.\build.ps1 -Test -Publish
```

The tests use isolated fixtures and require an interactive desktop for UI checks. Install Git, ffmpeg and ffprobe to exercise the corresponding features. The optional `-RecycleTest` sends one generated fixture to the Recycle Bin. Portable builds and checksums appear in `bin/release`.

## Feedback and credits

[Report an issue](https://github.com/madoka-chann/DiskLens/issues) with your app version, Windows version, file system and reproduction steps. Remove personal paths and private data first.

DiskLens is an independent Windows implementation inspired by [Kada Liao’s SuckMyDisk](https://github.com/kadaliao/suck-my-disk/tree/v0.10.2). See the [MIT license](LICENSE), [upstream notice](LICENSE-upstream.txt) and [third-party notices](licenses/).
