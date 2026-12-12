# Smart HDR Manager 中文汉化版（非官方）

由豆包创作

> **Unofficial Simplified-Chinese localization of [Smart HDR Manager](https://github.com/VantaCode420/SmartHdrManager).**
> 界面与日志全部中文，功能与原版一致。本仓库**不是**官方版本。

![界面预览](images/preview.png)

## 这是什么

[Smart HDR Manager](https://github.com/VantaCode420/SmartHdrManager) 是一款 Windows 上的 HDR 自动化小工具：运行游戏 / 播放视频 / 用创作软件时自动开 HDR，结束后切回 SDR；还能按显示器记住色彩配置、给游戏建「以 HDR 启动」的快捷方式、从托盘一键覆盖 HDR 状态。

本仓库是它的 **v3.0.1 简体中文汉化版**，只改界面文案与字体，不改功能逻辑。

- 开发语言：C# / .NET 10 / WinForms
- 平台：Windows 10 1809+ / Windows 11（64 位）
- 许可：MIT（见 [LICENSE.txt](LICENSE.txt)）

## 下载

到 [Releases](../../releases) 页面下载 `SmartHdrManager.exe`，双击即可运行。

- **免安装、免装 .NET 运行时**：自包含单文件，约 47 MB
- 首次运行会请求管理员权限（切换 HDR 必需）
- 关闭窗口只是收到托盘，右键托盘图标可以退出

## 汉化范围

**已汉化**

- 四个页面：游戏、程序、设置、日志
- 托盘右键菜单、状态提示、全部对话框与按钮
- 设置项标题、说明文字、下拉选项、悬浮提示
- 后台日志（日志页与 `log.txt`）中的提示、警告、错误

**未汉化（有意保留）**

- 程序名 `Smart HDR Manager`
- 第三方品牌与产品名：Steam、Epic、OBS Studio、RTX Video HDR、RenoDX、DaVinci Resolve 等
- 游戏库扫描依赖的进程名、注册表键、文件名匹配规则
- 项目自带的英文文档：[README.upstream.md](README.upstream.md)、[CHANGELOG.md](CHANGELOG.md)

## 与官方版的差异

1. **全部界面与日志文案改为简体中文。**
2. **字体优先使用 Microsoft YaHei UI**（找不到时回退 Segoe UI Variable / Segoe UI），标题与分组字号略微调小以适配中文；日志面板也从等宽英文字体换成中文字体。
3. **配置兼容**：`config.json` 里的内部键值仍是英文（如 `Smart` / `Always` / `Off` / `Update`、`HDR content: correction off.`），界面显示为对应中文。**从英文版升级过来不会丢失设置，也可以随时切回英文版。**

## 已知问题

**内置的「检查更新」会下载官方英文版并替换当前 exe。** 想一直用中文版，请不要点「立即更新」；或先把更新源改到自己的仓库：

```csharp
// Updater.cs 第 42–43 行
public const string ReleasesPage = "https://github.com/<你的用户名>/<仓库名>/releases";
private const string LatestApi = "https://api.github.com/repos/<你的用户名>/<仓库名>/releases/latest";
```

## 从源码构建

需要 [.NET SDK 10](https://dotnet.microsoft.com/download) 或更高版本：

```powershell
dotnet build -c Release

# 打包成和 Release 里一样的免安装单文件
dotnet publish -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
  -p:EnableCompressionInSingleFile=true -o publish
```

## 与上游同步

```powershell
git remote add upstream https://github.com/VantaCode420/SmartHdrManager.git
git fetch upstream
git merge upstream/main   # 解决文案冲突后再编译
```

中文文案主要集中在 `MainForm.cs`、`Engine.cs`、`Tray.cs`、`Program.cs`、`Updater.cs`、`Launcher.cs`、`Theme.cs`。

## 致谢与许可

- 原始项目：[VantaCode420/SmartHdrManager](https://github.com/VantaCode420/SmartHdrManager)，作者 **VantaCode420**，MIT 许可
- 界面与日志汉化、中文字体适配、打包发布：**豆包（Doubao）**
- 本项目仅为非官方汉化，**与原作者的立场、支持渠道无关**；功能问题请先对照官方仓库与官方文档
- 按 MIT 许可，本仓库继续沿用 [LICENSE.txt](LICENSE.txt)（版权归原作者），修改部分同样以 MIT 发布
- 上游英文说明见 [README.upstream.md](README.upstream.md)

---

# English

Power By DouBao

**Unofficial Simplified-Chinese localization of [Smart HDR Manager](https://github.com/VantaCode420/SmartHdrManager) v3.0.1.**

This is **not** an official release. Only UI strings, log messages and font selection were changed; the application logic is untouched.

## What it does

Smart HDR Manager automates HDR on Windows: it turns HDR on while a game, video or creative app is running and switches back to SDR afterwards, remembers per-monitor colour profiles, creates "launch with HDR" shortcuts, and offers manual HDR overrides from the tray.

## Download

Grab `SmartHdrManager.exe` from [Releases](../../releases). Self-contained single file (~47 MB), no .NET runtime required. Windows 10 1809+ / Windows 11, 64-bit. Administrator rights are requested because switching HDR requires them.

## What was localized

- All four pages (Games, Apps, Settings, Log), the tray menu, every dialog, button, tooltip and drop-down option
- Log messages, warnings and errors shown in the Log page and in `log.txt`
- Font prioritized to **Microsoft YaHei UI**, with slightly reduced heading sizes; the log panel uses a Chinese-capable font as well

**Left in English on purpose:** the product name, third-party brand names (Steam, Epic, OBS Studio, RTX Video HDR, RenoDX, …), process names / registry keys / file patterns used by the game scanner, and the upstream documentation.

## Compatibility

Internal `config.json` values keep their English identifiers (`Smart`, `Always`, `Off`, `Update`, `HDR content: correction off.`, …) and are only displayed in Chinese. Settings therefore survive switching between this build and the upstream English build in either direction.

## Known issue

The built-in **"Check for updates"** downloads the upstream English release and replaces this executable. Either skip that button or repoint `ReleasesPage` / `LatestApi` in `Updater.cs` (lines 42–43) to your own repository.

## Build from source

Requires the .NET SDK 10 or newer:

```powershell
dotnet build -c Release
dotnet publish -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
  -p:EnableCompressionInSingleFile=true -o publish
```

## Credits & license

Original project by **VantaCode420** — [VantaCode420/SmartHdrManager](https://github.com/VantaCode420/SmartHdrManager), MIT licensed. UI and log localization, Chinese font tuning and packaging by **Doubao**. This repository is an unofficial localization, unaffiliated with the author. [LICENSE.txt](LICENSE.txt) is kept unchanged (copyright remains with the original author); the localization changes are released under the same MIT terms. For functional issues, please check the upstream repository and documentation first.
