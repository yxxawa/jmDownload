# 开发说明

## 构建入口

桌面程序入口由 `desktop/App.xaml` / `desktop/App.xaml.cs` 提供，正常构建应得到 `WinExe`。根目录项目文件将 `SmokeTest` 默认设为 `false`；`scripts/build.ps1` 与 `scripts/publish.ps1` 也会显式传入 `-p:SmokeTest=false`。

`tests/NativeBackendSmoke.cs` 是独立的开发诊断入口。只有显式传入 `-p:SmokeTest=true` 时，项目才会将输出类型和启动对象切换到 `DesktopShell.NativeBackendSmoke`。它用于本地 API、下载相关流程和图片/ZIP/PDF 文件处理的烟雾验证，完成后会退出，不是桌面 GUI。

建议的日常命令：

```powershell
./scripts/build.ps1 -Configuration Release
./scripts/publish.ps1 -RuntimeIdentifier win-x64
./scripts/selfcheck.ps1 -ExecutablePath ./release/win-x64/DesktopShell.exe
```

Android 构建、签名、模拟器和离线下载测试见 [Android 开发说明](../mobile/README.md)。

## 资源与前端

`shared/WebAssets.props` 将公共脚本、样式与插画以 `frontend/shared/` 前缀嵌入两端。修改公共资源后需要重新构建。桌面端 `frontend/**` 通过 MSBuild `EmbeddedResource` 作为 `frontend/<相对路径>` 嵌入程序集。开发时服务端优先从项目目录提供前端文件；单文件发布找不到源文件时会读取嵌入资源。因此添加、重命名或删除前端资源时，需要同时检查脚本引用和发布包自检。

## 本地服务安全边界

`NativeBackendServer` 在随机可用端口上仅绑定 `127.0.0.1`，每次启动生成随机会话令牌。HTTP API 默认需要 Bearer 令牌；浏览器图片元素使用查询参数令牌的例外只用于本机封面和阅读图片。不要将监听地址改为 `0.0.0.0`，不要把本地令牌写入前端源码、日志、截图或 issue。

## 持久化数据

默认用户数据根目录为 `%LOCALAPPDATA%\JMComicDesktop`。阅读状态存放于 `reader\state.json`，图片缓存、配置及节点缓存由各自服务管理。自动化测试应传入临时隔离目录，不应读取或覆盖开发者的真实用户数据。

## 自检边界

发布自检入口：

```powershell
DesktopShell.exe --selfcheck <report.json>
```

自检应只验证内嵌静态文件、阅读器初始化和本地鉴权等；它不代表上游搜索/下载服务此刻可用，也不替代 Windows 桌面上的人工启动检查。在线阅读/下载功能验证可能产生上游请求，运行前应确认访问权限和站点条款。

## 更新已有 Windows Release

手动触发 `Windows build` 工作流并填写已有的 `release_tag`，例如：

```powershell
gh workflow run windows-build.yml --repo yxxawa/jmDownload --ref main -f release_tag=20261021
```

留空时仅构建 Actions 产物。填写标签时，工作流要求对应 Release 已存在，待 x64／ARM64 构建及 x64 自检全部成功，再替换同名 Windows EXE、向前推进原标签，并使用 `docs/releases/<tag>.md` 更新说明。目标提交必须包含原标签的历史；工作流不会创建 Release。安卓附件不参与这一步。

## 下载完整性与界面持久化回归

在 Windows 上运行离线用例（测试数据写入临时目录，不访问内容站点）：

```powershell
dotnet run --project DesktopShell.csproj -c Release -p:SmokeTest=true -- --download-regression
# 可选：已安装 Python Playwright 与 Edge 时，复核两套前端跨端口重启
python scripts/check-ui-restart.py
# Node 内置测试运行器，无第三方依赖
node --test tests/download-form.test.mjs
# 可选：安装 Node Playwright 与 Edge 后检查批量交互
npm install --prefix .ui-test playwright
node scripts/check-collections.mjs
```

- 图片完成清单包含作品 ID、章节与相对页路径。旧清单仅在标题和章节 ID 对应时兼容；缺页会补下。归档反向转换在任务自己的暂存目录中完成，不覆盖同名的用户目录。
- 新 ZIP / PDF 按作品及导出模式记录文件名与 SHA-256；共享目录中仅有同名的旧归档不能证明归属，不会冒充当前作品。按 ID 分目录保存的旧归档可按章节元数据核验后导入。
- 原生客户端将待下载清单、最近搜索、下载历史和界面偏好保存在应用数据目录的 `ui-state.json`，不包含令牌。旧浏览器来源仍可访问的数据可迁移；已不可访问的旧端口数据不会自动找回。
