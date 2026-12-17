# 验证记录（2.0.2）

环境：Debian 12 容器（x86_64），.NET SDK `8.0.404`（`/root/tools/dotnet/dotnet`），JDK 21（`/opt/java`），Android SDK platform 36 / build-tools 35.0.0（`/root/android-sdk`），Node.js 22，git 2.39.5。当前容器没有 Windows 桌面会话，因此 WPF 运行时界面、托盘鼠标交互和 UAC 弹窗不在本机执行；由 GitHub Actions 的 `windows-latest` 任务负责真实 Windows 环境下的 `net8.0` + `net48` 单元测试与 WPF 编译。

## 1. 2.0.2 体积优化说明

2.0.1 的 Windows 客户端使用 `.NET 8` 自包含单文件（约 64 MB exe / 59 MB zip，体积来自打包完整的 .NET 运行时与 WPF 原生库）。2.0.2 改为：

- Windows 客户端仅支持 **Windows 10 及以上**，目标框架改为 **`.NET Framework 4.8`**（Windows 10 已内置），`GitHubGreen.App` 将 `GitHubGreen.Core` 源码链接编译为单个 `GitHubGreen.exe`，运行时不需要额外安装 .NET 运行时，也不携带任何第三方 DLL。
- 移除 `System.Text.Json` 依赖，改用内置的轻量 JSON 解析/序列化实现（保持 camelCase 状态文件格式与原有 API 字段解析）。
- 新增 `net48` 兼容层（`HttpClientHandler`、TLS 认证、TCP 连接/监听取消、文件替换、进程参数、时间戳等条件分支）。
- 体积对比：`GitHubGreen-2.0.1-windows-amd64.zip` 60,928,185 字节（约 59 MB） → `GitHubGreen-2.0.2-windows-amd64.zip` 189,529 字节（约 185 KiB）。

## 2. 本地测试与构建

命令：`./scripts/test.sh`（Linux 上执行 net8.0 测试 + net48 WPF 编译 + Android JS 检查）

```text
==> dotnet test (Core 单元测试, net8.0)
Passed!  - Failed:     0, Passed:    41, Skipped:     0, Total:    41
==> dotnet build (WPF 客户端 net48)
GitHubGreen.App -> windows/src/GitHubGreen.App/bin/Release/net48/GitHubGreen.exe
Build succeeded. 0 Warning(s) 0 Error(s)
==> Android WebView JS syntax
全部检查通过。
```

- 新增 JSON 单元测试（Unicode 转义、camelCase、嵌套数组、反序列化）与既有 40 项测试全部通过；测试项目同时支持 `net8.0;net48`，本地验证 `dotnet build windows/tests/... -c Release -f net48` 通过（0 警告），`net48` 测试在 Windows Runner 上执行。
- `./scripts/build.sh` 生成：

```text
dist/GitHubGreen-2.0.2-windows-amd64/GitHubGreen.exe         307,712 bytes (301 KiB)
dist/GitHubGreen-2.0.2-windows-amd64/GitHubGreen.exe.config  169 bytes
dist/GitHubGreen-2.0.2-windows-amd64.zip                     189,529 bytes (186 KiB)
dist/GitHubGreen-2.0.2-android.apk                           2,273,294 bytes (2.2 MiB)
```

- Windows exe：`PE32 executable (GUI) Intel 80386 Mono/.Net assembly`（AnyCPU），`objdump` 显示 `Subsystem Windows GUI`；运行时间版本元数据为 `2.0.2`（`AssemblyFileVersion 2.0.2.0`，`AssemblyInformationalVersion 2.0.2`）。
- 压缩包包含 `GitHubGreen.exe`、`GitHubGreen.exe.config`、`README.md`、`LICENSE`、`VERSION`、`使用说明.txt`；`unzip -t` 通过。
- Android：`aapt2` 显示 `versionCode='20002' versionName='2.0.2'`，`apksigner verify` 通过（仓库内置签名证书 `CN=GitHubGreen`）。
- 本地构建校验值（每次构建可能因时间戳变化）：

```text
49f79415d31218c7e06350773f31a330c6b0791005767bff26ceb3acdfbbee0f  GitHubGreen-2.0.2-windows-amd64.zip
50402009db7837d9e1466764d9794d9d006d16a541a186b00957749dd1739d0c  GitHubGreen-2.0.2-android.apk
```

## 3. GitHub Actions 与 Release 记录

### 2.0.2（体积优化版）

- 提交 `ef5f1e9`（`feat: slim Windows client to .NET Framework 4.8 (~185KB) and release v2.0.2`）推送到 `main` 并打标签 `v2.0.2`。
- **CI（main）**：run [`49968490439`](https://github.com/jiangood/GitHubGreen/actions/runs/49968490439) 成功。
  - `windows-latest`：`Core tests, WPF compile` 通过；日志确认 Windows Runner 上 **`net8.0` 41 项通过 + `net48` 41 项通过**（`Passed! Failed: 0, Passed: 41, Total: 41` × 2），证明 `.NET Framework 4.8` 下的自定义 JSON、下载器、代理、更新器、Hosts 与配置持久化逻辑在真实 Windows 上运行正常。
  - `ubuntu-latest`：`Windows package + Android release build` 通过（约 1 分 0 秒），校验和验证通过并上传产物。
- **Release（v2.0.2）**：run [`49968863961`](https://github.com/jiangood/GitHubGreen/actions/runs/49968863961) 成功（约 1 分 34 秒）；页面：<https://github.com/jiangood/GitHubGreen/releases/tag/v2.0.2>。
- Release 附件只有 Windows zip（**189,349 bytes ≈ 185 KiB**）、Android APK、`SHA256SUMS.txt`：

```text
c819846400d46e0edcdb134a68caca19f97463a5c980dcda965babd922ec01bb  GitHubGreen-2.0.2-windows-amd64.zip  (189,349 bytes)
82d57f24770d3bc10015125b75ff56127db64a2708544593a3bbbb7e6d7c9248  GitHubGreen-2.0.2-android.apk         (2,273,294 bytes)
```

- 已从 Release 下载 `GitHubGreen-2.0.2-windows-amd64.zip` 到本地并校验一致：`/root/workspace/downloads/v2.0.2/GitHubGreen-2.0.2-windows-amd64.zip`（188 KB）；`/releases/latest` 指向 `v2.0.2`，无 Linux 产物。
- `/releases/latest` 的资产命名仍为 `GitHubGreen-<版本>-windows-amd64.zip` / `GitHubGreen-<版本>-android.apk`，Windows/Android 自动更新查找规则无需改动；Windows 更新包中的主程序仍为单文件 `GitHubGreen.exe`，替换逻辑与单元测试保持兼容。

### 2.0.1（代理预检修复）

- 提交 `3fb8f26`，CI run [`49959697999`](https://github.com/jiangood/GitHubGreen/actions/runs/49959697999) 成功；Release run [`49959698475`](https://github.com/jiangood/GitHubGreen/actions/runs/49959698475) 成功。
- 页面：<https://github.com/jiangood/GitHubGreen/releases/tag/v2.0.1>；Release 附件只包含 Windows zip、Android APK、`SHA256SUMS.txt`：
  - `746767c7aa30a4cf3a019eaf2d957b68a69a4c9c204b2232e0ee2945476ea687` `GitHubGreen-2.0.1-windows-amd64.zip`（60,928,185 bytes）
  - `311f5b2f928457421d619037cfad82016297628f766e6db5d9e4e18c55a1c770` `GitHubGreen-2.0.1-android.apk`（2,273,294 bytes）
- 2.0.1 修复：本地代理 HTTPS 预检从 `SocketsHttpHandler` 改为直接 `TcpClient` + `SslStream`，避免真实网络下预检误判超时后直接回退系统 DNS。

### 2.0.0（C# 重写首次发布）

- 提交 `1fc8f60`，CI run [`49957247381`](https://github.com/jiangood/GitHubGreen/actions/runs/49957247381) 成功；Release run [`49957265941`](https://github.com/jiangood/GitHubGreen/actions/runs/49957265941) 成功。
- 页面：<https://github.com/jiangood/GitHubGreen/releases/tag/v2.0.0>；附件 Windows zip（60,928,576 bytes，`a8eea631…321e5c`）与 Android APK（2,273,294 bytes，`9148dd19…c9a8d22c`）。

## 4. Android 与未在本容器执行的项目

- Android DNS-only `VpnService` 核心代码自 1.2.0 起未改动；此前 Android 16 (API 36) x86_64 模拟器实测覆盖：仅 `10.111.222.2/32` 路由进 TUN、GitHub 域名返回优选 IP（如 `20.27.177.113`）、其他域名经上游 DNS 转发、按 Home 后前台通知保活、关闭加速后 VPN 网络与路由移除、镜像下载落盘。2.0.0 只把 `Engine.VERSION` 改为读取已安装 APK 的 `versionName`，2.0.2 仅同步版本号；APK 版本元数据与签名已重新验证，未重跑模拟器 UI 点击回归。
- 未在本容器执行：Windows 桌面上的 WPF 窗口显示/DPI、托盘鼠标交互、UAC 写入 Hosts 的提权弹窗，以及从 GitHub Release 实际下载并替换运行中 `GitHubGreen.exe` 的交互。核心下载/校验/替换/清理逻辑已由本地 HTTP + 真实 zip 单元测试覆盖，`net48` 运行时单元测试由 Windows Runner 执行。
