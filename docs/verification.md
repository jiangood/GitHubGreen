# 验证记录（2.0.1）

环境：Debian 12 容器（x86_64），.NET SDK `8.0.404`（`/root/tools/dotnet/dotnet`），JDK 21（`/opt/java`），Android SDK platform 36 / build-tools 35.0.0（`/root/android-sdk`），Node.js 22，git 2.39.5。当前容器没有 Windows 桌面会话，因此 WPF 运行时界面、托盘鼠标交互和 UAC 弹窗不在本机执行；由 GitHub Actions 的 `windows-latest` 任务负责真实 Windows 环境编译与测试，跨平台发布在本机与 CI 均验证。

## 1. C# 单元测试、WPF 编译与 JS 语法

命令：`./scripts/test.sh`

```text
==> dotnet test (Core 单元测试)
Passed!  - Failed:     0, Passed:    40, Skipped:     0, Total:    40, Duration: ~0.8 s
==> dotnet build (WPF 客户端 + Core)
GitHubGreen.Core -> windows/src/GitHubGreen.Core/bin/Release/net8.0/GitHubGreen.Core.dll
GitHubGreen.App -> windows/src/GitHubGreen.App/bin/Release/net8.0-windows/win-x64/GitHubGreen.dll
Build succeeded. 0 Warning(s) 0 Error(s)
==> Android WebView JS syntax
全部检查通过。
```

单元测试（xUnit，40 项）覆盖：

- `HostsService`：标记区块生成与校验、非法 IP/域名/字段拒绝、BOM 与 CRLF 保持、幂等更新、移除标记区块保持用户内容逐字节一致、自动备份与 `--apply-hosts` 辅助写入、备份恢复。
- `MirrorLogic` / `DownloadManager`：模板规范化、拒绝非法 scheme/账号 Token/空白、内置镜像缓存保留、自定义去重、GitHub 与普通链接候选、直连兜底、推荐可用镜像、文件名清理与 Windows 保留名（`CON` 等）、下载去重 `name (1).ext`、失败后可重试、取消后清理 `.part`、失败状态与本地 HTTP 下载。
- `ProxyServer`：非法端口拒绝、PAC 自动分流内容、CONNECT 隧道数据双向转发、流量统计与停止。
- `UpdateService`：版本比较、`SHA256SUMS.txt` 解析、从 Release 资产列表选择 `GitHubGreen-*-windows-amd64.zip` 与校验和 URL；使用本地 HTTP 服务器提供的真实 zip + `SHA256SUMS.txt` 验证「下载 → SHA-256 校验 → 解压 → 替换运行中 exe → 清理旧文件」；校验和不匹配时中止且不触碰现有 exe；无可用更新时拒绝安装。
- `GitService` / `AppCore`：8 个 GitHub 域名键、设置校验（端口范围/自定义镜像格式）、设置持久化与重载、代理启停、非法下载链接与带凭据链接拒绝。

此外用 `-p:Version=2.0.0-beta.1` 单独编译 WPF 与 Core 通过，验证预发布版本号可正确注入 `InformationalVersion`，`AssemblyVersion`/`FileVersion` 保持合法数值。2.0.1 将本地代理的 HTTPS 预检从 `SocketsHttpHandler` 改为直接 `TcpClient` + `SslStream`（证书/主机名校验、4.2 秒超时及备用 IP 逻辑不变），并重新运行全部单元测试与构建。

## 2. Windows C# 单文件发布与本地发行包

命令：`./scripts/build.sh`（全量构建 Windows zip + Android APK + `SHA256SUMS.txt`）

```text
dist/GitHubGreen-2.0.1-windows-amd64/GitHubGreen.exe  64M  (66,531,458 bytes)
dist/GitHubGreen-2.0.1-windows-amd64.zip               59M
dist/GitHubGreen-2.0.1-android.apk                     2.2M
```

产物检查：

- `file dist/GitHubGreen-2.0.1-windows-amd64/GitHubGreen.exe` → `PE32+ executable (GUI) x86-64, for MS Windows, 10 sections`；`objdump -p` 显示 `Subsystem Windows GUI`。
- 运行时间版本元数据为 `2.0.1`（`AssemblyFileVersion 2.0.1.0`，`AssemblyInformationalVersion 2.0.1`）。
- `unzip -l dist/GitHubGreen-2.0.1-windows-amd64.zip` 包含 `GitHubGreen.exe`、`README.md`、`LICENSE`、`VERSION`、`使用说明.txt`。
- `(cd dist && sha256sum -c SHA256SUMS.txt)` 两项均为 `OK`。本地构建校验值（每次构建可能因时间戳不同而变化，GitHub Release 实际附件校验值见文末）：

```text
7320d0615f139993d0202f3172c07c47d284b7f340042a27d9bd03b8ede6d14a  GitHubGreen-2.0.1-windows-amd64.zip
2d81061d9a65e62f8d9ce1292261b528b70455d2d15696cda600a40b1657c073  GitHubGreen-2.0.1-android.apk
```

## 3. Android 端

构建命令：`JAVA_HOME=/opt/java ANDROID_HOME=/root/android-sdk ./scripts/build-android.sh`（由 `build.sh` 调用）。

```text
==> 构建 Android APK（versionName=2.0.1, versionCode=20001, SDK=/root/android-sdk）
BUILD SUCCESSFUL
Android APK: dist/GitHubGreen-2.0.1-android.apk (2.2M)
```

- `aapt2 dump badging`：`package name='com.githubgreen.app' versionCode='20001' versionName='2.0.1'`，`compileSdkVersion=36`、`targetSdkVersion=34`、`minSdkVersion=29`。
- `apksigner verify --print-certs` 通过，签名证书 `CN=GitHubGreen, OU=Portable, O=GitHubGreen, L=Local, ST=Local, C=CN`（SHA-256 `50bce4b3…b657a`）。
- Android 核心 DNS-only `VpnService` 代码未在 2.0.0 改动；此前在 Android 16 (API 36) x86_64 模拟器上实测：仅 `10.111.222.2/32` 进入 TUN、GitHub 域名解析返回优选 IP（如 `20.27.177.113`）、其他域名正常转发、按 Home 3 秒后前台服务与 DNS 加速仍存活、关闭加速后 VPN 网络与路由完全移除。2.0.0 只修正 `Engine.VERSION` 从已安装 APK 读取 `versionName`（修复更新比较），2.0.1 仅同步版本号；两次构建后均验证了 APK 版本元数据与签名；未重新执行模拟器 UI 点击回归。

## 4. GitHub Actions 与 Release 实际运行（2026-12-17）

- 提交 `1fc8f60`（`release: v2.0.0 C# WPF Windows client, remove Linux desktop build`）推送到 `main`，并打标签 `v2.0.0`。
- **CI（main）**：run [`49957247381`](https://github.com/jiangood/GitHubGreen/actions/runs/49957247381) 成功。
  - `windows-latest`：`Windows C# tests & build` 通过（`./scripts/test.sh` 在真实 Windows Runner 上运行 Core 单元测试、编译 WPF 客户端）。
  - `ubuntu-latest`：`Windows package + Android release build` 通过（约 1 分 11 秒），构建 Windows zip + Android APK + `SHA256SUMS.txt`、`sha256sum -c` 校验并上传产物。
- **Release（v2.0.0）**：run [`49957265941`](https://github.com/jiangood/GitHubGreen/actions/runs/49957265941) 成功（约 1 分 37 秒），依次完成版本号解析、.NET 8 / JDK 17 / Android SDK 36 准备、Android 签名密钥配置（使用仓库内置演示密钥）、C# 测试、Windows/Android 构建、校验和验证与 GitHub Release 发布。
- 页面：<https://github.com/jiangood/GitHubGreen/releases/tag/v2.0.0>，附件与 `SHA256SUMS.txt`（从 Release 下载得到）：

```text
a8eea631033e511389539118335c00dcb7e891a39c03f82007c5afebb1321e5c  GitHubGreen-2.0.0-windows-amd64.zip  (60,928,576 bytes)
9148dd19b9debc8fce949ef35212209ce894662153943997dd537f93c9a8d22c  GitHubGreen-2.0.0-android.apk         (2,273,294 bytes)
```

- Release 只包含上述 2 个平台产物 + `SHA256SUMS.txt`，没有 Linux 产物；`/releases/latest` 的版本号与资产命名（`GitHubGreen-<版本>-windows-amd64.zip` / `GitHubGreen-<版本>-android.apk`）与 Windows/Android 客户端自动更新查找规则一致。
- 本地以干净环境变量验证发布脚本不依赖固定路径：`DOTNET`、`JAVA_HOME`、`ANDROID_HOME` 均由环境提供；`VERSION` 文件同时驱动 Windows MSBuild 版本与 Android `versionName`/`versionCode`。

### v2.0.1 发布（代理预检修复）

- 提交 `3fb8f26`（`fix: validate proxy preflight with raw TLS and release v2.0.1`）推送到 `main` 并打标签 `v2.0.1`。
- **CI（main）**：run [`49959697999`](https://github.com/jiangood/GitHubGreen/actions/runs/49959697999) 成功（`windows-latest` C# 测试/WPF 编译 + `ubuntu-latest` 打包均通过）。
- **Release（v2.0.1）**：run [`49959698475`](https://github.com/jiangood/GitHubGreen/actions/runs/49959698475) 成功；页面：<https://github.com/jiangood/GitHubGreen/releases/tag/v2.0.1>。
- Release 附件（只包含 Windows zip、Android APK、SHA256SUMS.txt）：

```text
746767c7aa30a4cf3a019eaf2d957b68a69a4c9c204b2232e0ee2945476ea687  GitHubGreen-2.0.1-windows-amd64.zip  (60,928,185 bytes)
311f5b2f928457421d619037cfad82016297628f766e6db5d9e4e18c55a1c770  GitHubGreen-2.0.1-android.apk         (2,273,294 bytes)
```

- `/releases/latest` 指向 `v2.0.1`；资产命名与 Windows/Android 自动更新规则一致，不含任何 Linux 产物。

## 5. 未在本容器执行的项目

- WPF 窗口在 Windows 桌面的实际显示、DPI 缩放、托盘左键/右键菜单、关闭窗口隐藏到托盘。
- Hosts 写入触发 UAC 后在真实 Windows 管理员进程中完成读写与状态回传（逻辑已由 `--apply-hosts` 辅助函数单元测试覆盖，UAC 启动路径需 Windows 实机验证）。
- Windows 上从 GitHub Release 实际下载并替换正在运行的 `GitHubGreen.exe` 并点击「立即重启」的完整交互（核心下载/校验/替换/清理逻辑已通过本地 HTTP + 真实 zip 单元测试）。
