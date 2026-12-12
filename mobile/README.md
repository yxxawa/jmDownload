# Android 客户端

目标框架 `net10.0-android`，最低 API 24。应用在手机上运行自己的本地后端，不需要电脑端提供下载服务。使用方式与截图见[项目首页](../README.md)。

## 下载与导出

- **免授权目录**：默认使用应用专属的 `files/JMDownload`。首次启动不申请存储权限；有任务时才启动前台服务。在 Android 13 及以上首次从界面发起下载时询问通知权限。拒绝通知不会清空清单或阻止写入。
- **导出副本**：等待队列结束，在下载页点「导出全部」或从已完成的任务导出所在目录。在系统文件选择器中选一个可写的文件夹。保持应用运行，等待结果提示。导出保留文件夹层级，不包括索引和暂存目录。关闭按作品分目录时，多个作品可能共用同一个导出目录。
- **直接写入公共目录**：「我的 → 保存位置 → 更改位置」可选公共目录或输入完整路径。此模式才需要文件访问权限。授权后返回原页面确认，不会自动提交任务。不希望授权就使用默认位置和系统导出。
- **从旧版升级**：使用原包名和原签名升级时，旧版只读的系统默认路径、以及缺少权限时的旧公共默认路径会改为应用专属目录。已授权的公共默认路径和其他自定义路径保留。不会搬动或删除已有文件。
- **数据寿命**：卸载或清除应用会删除应用专属文件。导出后请在文件管理器中核对副本。已保存的清单不等于断点续传；系统终止进程后，需从历史记录重新添加任务。

## 本地构建

建议使用 .NET 10 SDK、Android 工作负载、JDK 17 或 21、Android SDK Platform 36 与 Build Tools 36.0.0。在仓库根目录运行：

```powershell
dotnet workload install android
./mobile/android/tools/build-apk.ps1
```

脚本优先使用 `JAVA_HOME`、`ANDROID_HOME` / `ANDROID_SDK_ROOT`，也会检查 Windows 用户目录下的 Android SDK 和 `C:\jm-mobile-toolchain`。可通过 `-Toolchain` 指定含 `jdk-21/` 与 `sdk/` 的目录。常规构建不依赖 Node 或 Python，不重新生成美术或后端文件。

| 用途 | 参数 | 包名 |
| --- | --- | --- |
| 日常 ARM64 手机 | 默认，或 `-Architecture arm64` | `com.jmd.mobile.preview` |
| x86_64 模拟器 | `-Architecture x64` | `com.jmd.mobile.preview` |
| 兼容包 | `-Architecture universal` | `com.jmd.mobile.preview` |
| 隔离离线测试 | `-Architecture x64 -DownloadCheck` | `com.jmd.mobile.check` |
| 正式签名 | `-Official` | `com.jmd.mobile` |

默认输出 `mobile/android/dist/JMDownload-android-arm64-preview.apk`，可通过 `-OutputDirectory` 改写。预览版使用本地调试签名，和原应用可并存，但不共享数据。**不要为了安装预览版卸载原应用。** 默认清理本工程的 `bin/`、`obj/` 后构建；仅同一架构、同一构建类型重复构建时考虑 `-Incremental`。

`Android preview` 工作流可手动触发，也会在相关 Pull Request 上编译 ARM64 预览版和 x64 离线测试包。只上传预览包，不接触正式签名，不发布 Release。编译测试包不等于运行模拟器测试。

### 下载回归（不访问内容站点）

使用独立的 x86_64 模拟器。将下方设备序列号改为 `adb devices` 列出的目标。测试包只用于验证，不是日常使用的客户端。

```powershell
./mobile/android/tools/build-apk.ps1 -Architecture x64 -DownloadCheck
$serial = 'emulator-5554'
adb -s $serial install -r mobile/android/dist/JMDownload-android-x64-check.apk
adb -s $serial shell monkey -p com.jmd.mobile.check -c android.intent.category.LAUNCHER 1
adb -s $serial logcat -s JmDownload
```

检查**本次启动之后**的 `ANDROID_CHECK PASS` / `FAIL`。用例通过隔离的本地数据和内存图片替代外部服务，实际走配置迁移、HTTP 下载接口、队列、Android 位图处理与磁盘输出，验证不可写路径、两张图片、ZIP 和 PDF。图片和压缩包内的每一页均逐像素比对，覆盖分段还原、跨缓冲区复制和页面顺序。也可在该测试包中手动添加 `220981`，测试通知拒绝与系统文件夹导出。测试成功不表示外部站点、所有设备或所有 Android 版本都可用。

### 正式构建

维护者须通过安全的构建环境提供 `JM_KEYSTORE`、`JM_KEY_ALIAS`、`JM_STORE_PASS` 和 `JM_KEY_PASS`，再执行 `./mobile/android/tools/build-apk.ps1 -Official`。仅原签名可以覆盖原正式版；脚本不会自动生成或替换发布密钥。不要在仓库、命令行记录或日志中保存密钥和口令。

共享资源见 [`../shared/`](../shared/)，品牌资源维护见[品牌说明](branding/README.md)。
