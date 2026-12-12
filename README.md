# JM Download

在 Windows 和 Android 上检索作品、管理下载和离线阅读。两端共用 C# 下载引擎，手机可独立运行，不需要连接电脑。

[已发布版本](https://github.com/yxxawa/jmDownload/releases) · [Android 构建与排错](mobile/README.md) · [开发说明](docs/DEVELOPMENT.md) · [更新记录](docs/CHANGELOG.md)

## 下载安装

| 设备 | 下载 | 说明 |
| --- | --- | --- |
| Windows 11 / 10，Intel 或 AMD 电脑 | [1.1.6 x64](https://github.com/yxxawa/jmDownload/releases/download/20261212/JMDownload-win-x64.exe) | 自包含单文件，需 WebView2 Runtime |
| Windows on ARM | [1.1.6 ARM64](https://github.com/yxxawa/jmDownload/releases/download/20261212/JMDownload-win-arm64.exe) | 交叉构建，需 WebView2 Runtime |
| Android ARM64，体验下载修复 | [1.3.7 预览版](https://github.com/yxxawa/jmDownload/actions/runs/48977789649) | 登录 GitHub，下载 Artifacts 中的 `JMDownload-android-arm64-preview`，解压后安装 APK |
| Android ARM64，原正式版 | [1.3.6 APK](https://github.com/yxxawa/jmDownload/releases/download/20261201/JMDownload-android-arm64.apk) | 保留原包名和签名，未包含本次下载修复 |

**Android 1.3.7 预览版与正式版可并存，数据相互独立。请保留原应用。** 预览包由 GitHub Actions 限时提供。过期后可按[手机端说明](mobile/README.md)自行构建。下文的下载与导出步骤适用于 1.3.7。

Windows 11 x64 上已通过发布包自检、隔离环境窗口启动和离线下载测试。Android 已在 Android 15 x86_64 模拟器验证离线下载和文件导出。两个平台的 ARM64 包均未做实机验证，在线内容源可用性未验证。

## Android 上下载

1. 点底部 **下载 → 新建任务**，粘贴作品 ID 或链接。也可以从首页把作品加入清单。
2. 选择 **图片、ZIP 或 PDF**，确认保存位置，点 **开始下载**。按作品分目录默认开启。图片下载完整后可在 **书架 → 本地作品** 阅读。
3. 默认保存到**应用专属目录**，不需要授予所有文件访问权限。要保留到手机的公共文件夹，点 **下载 → 导出全部**，或从已完成的任务导出所在文件夹。导出不会删除原件。**卸载或清除应用数据前请先导出。**

未完成的任务可以从队列重新加入清单。若看到“目录无法写入”，请先在清单的 **保存位置** 切换回应用专属目录；若目录可写但仍然失败，查看 **活动记录** 区分网络、内容源与文件错误。

## 实际界面

以下为 Android 15 模拟器中运行的 APK 截图。桌面图为 Windows 上由本地 C# 服务加载、在 Edge 中渲染的工作区，不含 WPF 窗框。使用空队列展示操作入口，没有填入虚构的封面、排行榜或下载进度。

<p align="center">
  <img src="docs/screenshots/android-queue.png" width="31%" alt="Android 下载管理和默认保存位置" />
  <img src="docs/screenshots/android-batch.png" width="31%" alt="键盘展开时仍可看到批量输入与确认按钮" />
  <img src="docs/screenshots/android-settings.png" width="31%" alt="Android 深色模式与下载设置" />
</p>

![Windows 下载工作区](docs/screenshots/windows-queue.png)

## 其他功能

- **检索**：关键词、作品 ID、排行和标签，支持排序与时间筛选。
- **下载**：队列排序、停止、单项取消、图片格式转换、合并或分章 PDF。未提交的清单和历史记录保存在本机；不自动恢复被系统终止的运行中任务。
- **阅读**：竖向滚动、单页与双页，章节目录、续读、收藏、书签、缓存及明暗主题。

## 从源码运行

在 Windows 的 PowerShell 中，从仓库根目录执行。Windows 项目目标为 `net10.0-windows`，需要 WebView2 Runtime。Android 项目使用 .NET 10 Android 工作负载、JDK 和 Android SDK，详见[手机端说明](mobile/README.md)。

```powershell
# 运行 Windows GUI
dotnet run --project .\DesktopShell.csproj -c Release -p:SmokeTest=false

# 构建 Windows 自包含单文件，输出 release/win-x64/DesktopShell.exe
./scripts/publish.ps1 -RuntimeIdentifier win-x64

# 构建独立包名的 Android ARM64 预览包，输出 mobile/android/dist/
./mobile/android/tools/build-apk.ps1
```

Windows ARM64 使用 `-RuntimeIdentifier win-arm64`。`SmokeTest=true` 是验证入口，会自行退出，不是 GUI。发布自检、离线下载回归与界面测试见[开发说明](docs/DEVELOPMENT.md)。

## 仓库导航

| 位置 | 用途 |
| --- | --- |
| `desktop/`、`frontend/` | Windows WPF 外壳与桌面 WebView2 界面 |
| `mobile/android/`、`mobile/frontend/` | Android 外壳、后台任务、文件导出与手机界面 |
| `NativeBackend/` | 本地 API、队列、阅读、缓存和文件处理 |
| `shared/` | 两端共用的界面状态、下载表单、批量操作和品牌图 |
| `tests/`、`scripts/` | 回归用例、构建及发布检查 |
| `docs/` | [架构](docs/ARCHITECTURE.md)、运行截图、[发布清单](docs/RELEASE_CHECKLIST.md)与[第三方声明](docs/THIRD_PARTY_NOTICES.txt) |

## 本地数据与使用范围

Windows 默认将下载写入程序旁的 `JMDownLoad`，设置、书架和缓存位于 `%LOCALAPPDATA%\JMComicDesktop`。本地服务只监听 `127.0.0.1` 的随机端口。请勿提交下载内容、个人设置、访问令牌、签名文件或用户数据。

本项目是独立第三方工具，不托管漫画内容，与内容平台无隶属关系。请只下载有权保存的内容，并遵守相关条款。仓库目前没有附带 `LICENSE`，请勿据此假定获得再分发许可。贡献前请阅读[贡献指南](CONTRIBUTING.md)。
