# 验证记录（2.1.1）

环境：Debian 12 容器（x86_64），.NET SDK `8.0.404`（`/root/tools/dotnet/dotnet`），JDK 21（`/opt/java`），Android SDK platform 36 / build-tools 35.0.0（`/root/android-sdk`），Node.js 22，git 2.39.5。当前容器没有 Windows 桌面会话，因此 WPF 运行时界面、托盘鼠标交互和 UAC 弹窗不在本机执行；由 GitHub Actions 的 `windows-latest` 任务负责真实 Windows 环境下的 `net8.0` + `net48` 单元测试与 WPF 编译。

## 1. 2.1.1 界面调整（4 个标签页 + 紧凑默认窗口）

Windows WPF 客户端从长单页改为 4 个标签页；2.1.1 进一步将默认窗口收窄为 **980×680**（最小 880×580），顶部栏/Tab 内容边距收紧，Hero 右侧指标区改为 380px，标签页内容超出时在标签页内部滚动，不再默认占据大块屏幕：

1. **加速**：Hero 一键操作与「本地智能代理 / Git 自动加速 / Hosts 加速」三通道卡片；
2. **优选线路**：完整线路表（IP、来源、延迟、状态）；
3. **镜像与下载**：镜像链接解析、镜像状态与下载任务左右并排；
4. **设置与更新**：代理端口、自动加速、自定义镜像、检查/安装更新、目录与退出。

顶部版本/加速状态栏与底部状态提示固定可见；TabItem 使用自定义胶囊样式（选中 `#123B2B` + `#2A6B4E` 边框 + `#86EFAC` 文字，悬停微亮），仍保持深绿色主题、内联 Toast、无二级页面、无确认弹窗。Android 端保持原有单页 WebView 界面，仅同步版本号。

2.0.2 的体积优化保持不变：Windows 客户端目标 `.NET Framework 4.8`（仅支持 Windows 10 及以上，系统已内置运行时），单文件 `GitHubGreen.exe` 约 302 KiB、zip 约 187 KiB，无第三方运行时 DLL；JSON 使用内置轻量读写器。

## 2. 本地测试与构建（2.1.1）

命令：`./scripts/test.sh`（Linux 执行 net8.0 测试 + net48 WPF 编译 + Android JS 检查）

```text
==> dotnet test (Core 单元测试, net8.0)
Passed!  - Failed:     0, Passed:    41, Skipped:     0, Total:    41
==> dotnet build (WPF 客户端 net48)
GitHubGreen.App -> windows/src/GitHubGreen.App/bin/Release/net48/GitHubGreen.exe
Build succeeded. 0 Warning(s) 0 Error(s)
==> Android WebView JS syntax
全部检查通过。
```

- XAML 编译通过（4 TabItem、自定义 TabControl/TabItem 模板及所有绑定/事件处理器名称均已校验）；本地无 Windows 桌面会话，无法在当前容器截图/点击标签页，真实 Windows 编译与 `net8.0` + `net48` 单元测试由 CI Windows Runner 执行。
- `./scripts/build.sh` 生成：

```text
dist/GitHubGreen-2.1.1-windows-amd64/GitHubGreen.exe         309,248 bytes (~302 KiB)
dist/GitHubGreen-2.1.1-windows-amd64/GitHubGreen.exe.config  169 bytes
dist/GitHubGreen-2.1.1-windows-amd64.zip                     190,543 bytes (~186 KiB)
dist/GitHubGreen-2.1.1-android.apk                           2,273,294 bytes (2.2 MiB)
```

```text
db4d19a02d45398b9a9feec3726d3d8c97cf9dda01153bd634c44843de7469dd  GitHubGreen-2.1.1-windows-amd64.zip
af6630eef78f72f9dc608b6bfb4d92ee6e841bb1fa337b2ae5ce6e5166e86dfe  GitHubGreen-2.1.1-android.apk
```

- Android `aapt2`：`versionCode='20011' versionName='2.1.1'`；`apksigner verify` 通过；仓库内置签名证书 `CN=GitHubGreen`。

## 3. GitHub Actions 与 Release 记录

### 2.1.1（紧凑窗口）

- 待推送并打标签 `v2.1.1` 后补充 CI/Release run 编号与 Release 附件校验值。

### 2.1.0（4 标签页界面）

- 提交 `b14d285`，CI run [`49970498483`](https://github.com/jiangood/GitHubGreen/actions/runs/49970498483) 成功（Windows Runner net8.0 + net48 测试与 Linux 打包均通过）；Release run [`49970954270`](https://github.com/jiangood/GitHubGreen/actions/runs/49970954270) 成功；页面：<https://github.com/jiangood/GitHubGreen/releases/tag/v2.1.0>。
- Release 附件包含 Windows zip、Android APK、`SHA256SUMS.txt`，无 Linux 产物。

## 4. 历史 Release 记录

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

## 5. Android 与未在本容器执行的项目

- Android DNS-only `VpnService` 核心代码自 1.2.0 起未改动；此前 Android 16 (API 36) x86_64 模拟器实测覆盖：仅 `10.111.222.2/32` 路由进 TUN、GitHub 域名返回优选 IP（如 `20.27.177.113`）、其他域名经上游 DNS 转发、按 Home 后前台通知保活、关闭加速后 VPN 网络与路由移除、镜像下载落盘。2.0.0 只把 `Engine.VERSION` 改为读取已安装 APK 的 `versionName`，2.0.2 仅同步版本号；APK 版本元数据与签名已重新验证，未重跑模拟器 UI 点击回归。
- 未在本容器执行：Windows 桌面上的 WPF 窗口显示/DPI、托盘鼠标交互、UAC 写入 Hosts 的提权弹窗，以及从 GitHub Release 实际下载并替换运行中 `GitHubGreen.exe` 的交互。核心下载/校验/替换/清理逻辑已由本地 HTTP + 真实 zip 单元测试覆盖，`net48` 运行时单元测试由 Windows Runner 执行。
