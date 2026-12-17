# GitHubGreen

> 绿色便携的 GitHub 访问加速工具 · Windows / Linux / Android · 单界面、免安装、无运行时依赖

GitHubGreen 把「线路优选、本地智能代理、Git 自动加速、Hosts 管理、镜像下载」集中在一个简洁的单页界面里，没有标签页、没有二级页面。桌面端默认常驻系统托盘，Android 端以 DNS 方式加速并由前台通知保活；所有核心数据保存在程序旁，删除文件夹即可带走或清理。

![GitHubGreen 桌面端单页界面](docs/screenshots/desktop.png)

<p>
  <img src="docs/screenshots/android.png" alt="GitHubGreen Android 端" width="330">
  &nbsp;&nbsp;
  <img src="docs/screenshots/desktop-mobile.png" alt="桌面端在窄屏下的单页布局" width="230">
</p>

## 技术栈与跨平台说明

- **Windows / Linux 桌面端**：单一 **Go** 代码库（标准库 + 纯 Go 的 `godbus/dbus/v5`，已随仓库 vendor），把 **HTML/CSS/JavaScript** 控制台通过 `go:embed` 内嵌进可执行文件。Linux 为静态单文件，Windows 为单个 PE 可执行文件（图标与版本资源内嵌）。系统托盘：Windows 用纯 Go 调用 Win32 `Shell_NotifyIconW`；Linux 用纯 Go 实现 D-Bus `StatusNotifierItem` + `com.canonical.dbusmenu`，不依赖 GTK/Qt。
- **Android 端**：原生 **Kotlin + Android SDK + WebView**。加速采用 **DNS-only `VpnService`**（只把虚拟 DNS 地址 `10.111.222.2/32` 路由进 TUN，不转发其他流量），由**前台服务 + 常驻通知**保活；线路测速、镜像检测、下载器均在 Kotlin 中实现，界面是与桌面端同一设计语言的单页 WebView。
- **为什么没有用 Tauri？** 桌面端用 Go + 系统 WebView 已经能做到更轻的单文件、零运行时依赖（Linux 静态链接、无需 WebKitGTK，Windows 无需 WebView2 安装器）；Tauri 会引入 Rust 工具链与平台 WebView 运行时依赖。Android 端真正需要的是原生 `VpnService`、前台通知保活、DNS 报文处理与 MediaStore 下载，这些无法靠 Tauri 的 WebView 壳替代，因此选择了原生 Kotlin。三端共享的是设计与 Web 界面思路，而不是强行共用同一套壳。

## 功能特性

| 模块 | 说明 |
| --- | --- |
| 单页界面 | 所有功能在一个页面：一键加速、三个加速通道、优选线路、镜像解析/下载、下载任务、设置与退出。没有侧边栏、标签页或二级页面，也没有二次确认弹窗。 |
| 线路优选 | GitHub520 快照 + AliDNS / DNSPod / Cloudflare / Google DoH + 本机 DNS + 已知节点；逐个进行 **TLS 握手（含证书/主机名校验）+ 真实 HTTPS GET** 验证；记录主 IP 与最多 8 个备用 IP；结果自动持久化。 |
| 本地智能代理（桌面） | 仅监听 `127.0.0.1:17890`；HTTPS 走 `CONNECT`，端到端加密，不装证书、不中间人解密；连接前 HTTPS 预检，失败自动切换备用 IP，再回退系统 DNS；失败 IP 冷却 30 秒，可用 IP 缓存 90 秒；提供只加速 GitHub 的 PAC。 |
| 一键加速（桌面） | 测速 → 启动代理 → 配置 Git。不修改 Hosts 与系统代理；停止或退出时自动还原 Git 配置。 |
| Git 自动加速 | 为 8 个 GitHub 相关域名写入 Git 全局 `http.<url>.proxy`，修改前备份原值（含多值配置），可一键还原。 |
| Hosts 加速（桌面） | 可选写入系统 Hosts；只替换 `# GitHubGreen Start/End` 区块；修改前自动备份（保留最近 30 份），卡片内下拉选择并恢复；Windows 走 UAC，Linux 走 `pkexec` / `sudo -n` 或 CLI。 |
| 镜像下载 | 内置 `gh-proxy.org`、`gh-proxy.com`、`ghproxy.vip`、`ghproxy.net`、`ghfast.top` + 最多 8 个自定义镜像；拉取真实 ZIP 文件头检测可用性；粘贴链接生成加速地址；内置下载器自动选最快可用镜像、失败回退直连，支持取消/重试。 |
| 桌面持久性（托盘） | Windows / Linux 默认启用系统托盘：关闭浏览器标签不会停止服务；托盘菜单可「打开控制台」「启动/停止加速」「退出 GitHubGreen」。`--no-tray` 可禁用。 |
| Android DNS 加速 | 免 Root。基于 `VpnService` 的 DNS-only 方案：GitHub 域名由本地返回优选 IP，其他域名转发到当前网络 DNS（并带公共 DNS 回退），**普通流量不经过 VPN**。A/AAAA/HTTPS 查询分别处理，IPv4 优先。 |
| Android 持久性 | VPN 服务运行在前台并显示常驻通知（`GitHubGreen 正在加速`）；按 Home 或返回键后服务与 DNS 加速继续运行，通知可随时回到控制台或停止。`START_STICKY` 提高被系统回收后的恢复概率。 |
| Android 其他功能 | 单页界面内完成线路测速、镜像转换、系统下载（保存到「下载/GitHubGreen」）、下载任务管理（取消/重试/打开/移除）、自定义镜像；检测「私人 DNS」并给出跳转关闭入口。 |
| 绿色便携 | 桌面端单文件、无运行时依赖；默认数据目录为程序旁 `GitHubGreen-data/`，不可写时回退用户配置目录。Android 使用系统标准安装与 MediaStore 下载目录。 |
| 本地安全 | 控制台与代理只监听 `127.0.0.1`；校验 Host 头；修改类 API 要求 `X-GitHubGreen: 1` 头防 CSRF；无 CORS；CSP 禁止内联脚本；镜像转换拒绝携带账号/Token 的链接。 |

## 自动升级（GitHub Release 产物）

- **桌面端（Windows / Linux）**：启动时自动检查，也可在页面底部设置区点「检查更新」。检查通过 GitHub API 读取公开仓库 `jiangood/GitHubGreen` 的最新 Release；若有新版本，按钮变为「下载并安装」：下载对应平台的 Release 资产（`GitHubGreen-<版本>-<os>-<arch>.tar.gz|zip`），使用 Release 附件 `SHA256SUMS.txt` 校验 SHA-256，解压并替换当前可执行文件。安装完成后出现「立即重启」，自动以新版本重新启动。
- **Android 端**：应用启动时后台检查最新 Release，发现更高版本且存在 `-android.apk` 资产时，顶部显示「发现新版本 vX」提示与「下载更新」按钮；点击通过浏览器下载 GitHub Release 中的签名 APK，直接覆盖安装即可保留数据与设置（使用同一签名密钥）。
- 更新源固定为 GitHub Release 资产，不依赖任何额外的更新服务器或本地上传。

## 获取与运行

构建产物位于 `dist/`：

| 文件 | 说明 |
| --- | --- |
| `dist/GitHubGreen-1.2.0-linux-amd64.tar.gz` | Linux x64 绿色版（静态单文件，含托盘） |
| `dist/GitHubGreen-1.2.0-windows-amd64.zip` | Windows 10/11 x64 绿色版（含无窗口版 `GitHubGreen-Desktop.exe` 与控制台/CLI 版 `GitHubGreen.exe`，含托盘） |
| `dist/GitHubGreen-1.2.0-android.apk` | Android 10+ APK（自签名 release 构建，约 2.2 MB） |
| `dist/SHA256SUMS.txt` | 上述产物的 SHA-256 校验值 |

### Windows

1. 解压 `GitHubGreen-1.2.0-windows-amd64.zip` 到任意可写目录。
2. 双击 **`GitHubGreen-Desktop.exe`**（无控制台窗口，推荐）或 `GitHubGreen.exe`（带控制台，可当 CLI 使用）。
3. 浏览器会自动打开 `http://127.0.0.1:17891`，同时任务栏通知区域出现 **GitHubGreen 托盘图标**（绿色 G）。若浏览器没有自动打开，手动访问该地址即可。
4. 点击 **一键加速**。之后关闭浏览器标签或窗口都不会停止服务——程序继续驻留托盘，加速不中断。
5. 需要再次打开界面时，单击或右键托盘图标 →「打开控制台」；也可在托盘菜单中直接「启动加速 / 停止加速」。
6. 退出：托盘菜单「退出 GitHubGreen」，或界面底部设置区的「退出程序」。程序会停止本地代理、还原 Git 配置并移除托盘图标。

> 提示：`GitHubGreen.exe` 的旧式控制台窗口若被直接点右上角关闭，Windows 可能来不及执行清理；请优先使用托盘菜单或界面「退出程序」。若异常退出后 Git 仍指向旧代理，重新打开程序，在「Git 自动加速」卡片点击「还原 Git 配置」即可。
> 未签名个人工具首次运行可能触发 SmartScreen 提示，确认来源后选择「更多信息 → 仍要运行」。

### Linux

```bash
tar -xzf GitHubGreen-1.2.0-linux-amd64.tar.gz
cd GitHubGreen-1.2.0-linux-amd64
./github-green
```

- 浏览器可用时自动打开控制台；无桌面环境使用 `./github-green --no-open`。
- 托盘使用标准 D-Bus `StatusNotifierItem` 协议：KDE 等原生支持；GNOME 需安装 AppIndicator/KStatusNotifierItem 扩展（许多发行版默认已带）。找不到托盘宿主时程序不会退出，只是没有托盘图标，会在终端提示可用「退出程序」或 `Ctrl+C` 结束。
- 控制台默认端口 `17891`（被占用自动顺延）；本地代理默认 `17890`（可在页面设置区修改，热切换）。
- 托盘菜单：打开控制台 / 启动或停止加速 / 退出 GitHubGreen。关闭浏览器后进程继续在托盘中运行。

### Android

1. 将 `GitHubGreen-1.2.0-android.apk` 传到手机，允许「安装未知来源应用」后安装（要求 Android 10 及以上，arm64/arm/x86 通用）。
2. 首次打开会请求通知权限——请允许，以便前台服务通知常驻（Android 13+ 若拒绝，服务仍可运行，但通知栏可能不显示）。
3. 点击 **开启 DNS 加速**：
   - 若尚未测速，会先自动测速（约 15–25 秒），随后弹出系统 VPN 授权对话框；
   - 授权框说明「允许监控网络流量」是所有 VPN 服务的系统标准提示；本应用只建立一条指向虚拟 DNS 地址的路由，不转发其他流量；
   - 点击 **确定/OK** 后，状态栏出现钥匙/ VPN 标记和常驻通知「GitHubGreen 正在加速」。
4. 之后系统 DNS 中解析 GitHub 相关域名会返回优选 IP；其他域名正常转发到当前网络 DNS。可以回到桌面或切换到浏览器，通知与加速继续运行。
5. 关闭加速：回到应用点击 **关闭 DNS 加速**，或在通知中停止服务（不同系统版本操作略有差异）。关闭后系统 DNS 立即恢复。

**Android 端重要提示**

- **必须关闭「私人 DNS」**：设置 → 网络和互联网 → 私人 DNS → 选择「关闭」。页面检测到私人 DNS 开启时会显示黄色提示和「去关闭」按钮。私人 DNS（DoT）会绕过本应用的 DNS 拦截。
- **浏览器安全 DNS（DoH）**：Chrome 等浏览器若启用「使用安全 DNS」，会绕过系统 DNS，请关闭或改回「使用当前服务提供商」。
- 本应用基于 DNS 优化线路，不代理普通 TCP 流量、不修改系统代理、不需要 Root；隐藏的 IP 直连或硬编码 DNS 的应用不受影响。
- 下载任务在应用进程内运行，保存到系统「下载/GitHubGreen」；任务记录不跨进程持久化，文件本身会保留。下载完成可点「打开」交给系统处理。
- 该 APK 使用仓库内自签名密钥（`android/keystore/githubgreen.jks`，口令 `githubgreen`）签名，仅用于演示与个人使用，上架应用商店需替换为你自己的发布密钥。

## 使用指南（单页界面）

整个界面从上到下依次是：**一键操作与状态 → 加速通道 → 优选线路 + 镜像下载/下载任务 → 设置**。没有菜单跳转，所有按钮都在同一页。

### 一键加速

桌面端点击「一键加速」依次完成：线路优选 → 启动本地智能代理 → 配置 Git。它**不修改** Hosts、不修改系统代理、不需要管理员权限。

- **Git**：直接 `git clone https://github.com/owner/repo.git` 即可自动走本地代理。
- **curl 等工具**：`curl -x http://127.0.0.1:17890 https://github.com/...`。
- **浏览器**：把 HTTP 代理设为 `127.0.0.1:17890`，或更推荐使用仅对 GitHub 生效的 PAC 地址 `http://127.0.0.1:17890/pac`（点击「本地智能代理」卡片中的「PAC 地址」即可复制）。本地代理不会自动修改系统代理，以免影响其他网络流量与已有代理软件。
- **停止加速**：停止代理并还原 Git 配置；Hosts 区块是独立开关，需要单独点「移除」。
- **退出程序**：桌面底部设置区的「退出程序」或托盘菜单；正常退出同样会停止代理并还原 Git。Linux 终端按 `Ctrl+C` 也可以。

### Hosts 加速（桌面可选）

适合希望浏览器直接访问 GitHub 的场景。先测速（或一键加速会自动测速），然后在「Hosts 加速」卡片：

1. 点「写入 Hosts」。当前用户无权限时：Windows 会弹 UAC；Linux 有 `pkexec` 时弹图形授权，否则会提示在终端执行 `sudo ./github-green hosts apply`。
2. 只替换 `# GitHubGreen Start` 到 `# GitHubGreen End` 之间的内容，外部记录逐字节保留，行尾风格保持一致。
3. 每次写入、移除、恢复前都会自动备份到 `GitHubGreen-data/backups/`（保留最近 30 份）。卡片内出现「备份下拉框 + 恢复」：选择任意备份点「恢复」，恢复前还会再备份当前文件。
4. 点「移除」只删除 GitHubGreen 标记区块。Hosts 方式会受系统 DNS 缓存、浏览器安全 DNS、VPN/代理软件影响；IP 过期后重新测速并「更新 Hosts」即可。

### 镜像下载

在「镜像下载」卡片粘贴链接（Release / Archive / Raw / Gist），点「解析」生成各镜像通道并按当前健康检测标记推荐；点「下载」则交给内置下载器：

- 自动选择延迟最低的可用镜像，失败时按顺序尝试下一个并最终回退直连；
- 自动重名避让（`name (1).ext`），显示进度/速度/通道，可取消、重试、移除记录（不删除已下载文件）；
- 桌面保存到 `<数据目录>/downloads/`；Android 保存到系统「下载/GitHubGreen」；
- 「镜像状态」区域以紧凑标签展示每个镜像的检测结果；支持最多 8 个自定义镜像，每行一个，`{url}` 代表原始链接，省略时自动在末尾补 `/{url}`，保存后自动重新测速检测。

> 公共镜像仅用于公开资源，不要通过镜像访问私有仓库或携带 Token、Cookie。下载可执行文件后请核对官方哈希。

### 设置

同一页面底部：
- **代理端口**（桌面）：1024–65535；保存后若代理正在运行会立即热切换，Git 配置同步更新。Android 没有本地代理端口设置。
- **启动时自动加速**（桌面）：下次打开后自动测速、启动代理并配置 Git。
- **自定义镜像**：见上。
- **路径与退出**（桌面）：显示数据目录、下载目录，可打开目录或退出程序。

## 命令行 CLI（桌面）

```text
github-green [web] [--no-open] [--no-tray] [--port 17891] [--data-dir DIR]
github-green scan [--json] [--data-dir DIR]
github-green hosts status|apply|remove|restore NAME|list [--data-dir DIR]
github-green download [--mirror auto|direct|ID] [--out DIR] [--data-dir DIR] <url>
github-green version
```

- `--no-tray`：不创建托盘图标（无桌面环境、脚本或测试时使用）。
- `--no-open`：不自动打开浏览器。
- `hosts apply/remove` 通常需要管理员权限；Linux 下使用 `sudo ./github-green hosts apply`。
- `scan --json` 输出 `domains`（含 `ip`、`fallbackIps`、`latencyMs`、`source`、`ok`、`tlsOnly`、`attempts`、`error`）等字段。

## 数据目录（桌面绿色便携）

默认在程序所在目录创建 `GitHubGreen-data/`；不可写时回退用户配置目录（Linux `~/.config/GitHubGreen`，Windows `%AppData%\GitHubGreen`），也可 `--data-dir` 指定。

```text
GitHubGreen-data/
├── state.json                 # 设置、最近测速、镜像状态、下载任务记录
├── git-proxy-backup.json      # Git 代理原值（还原后删除）
├── hosts-pending.txt / hosts-elevate-status.json  # 提权写入 Hosts 的临时文件
├── backups/hosts-*.bak        # Hosts 自动备份（最多 30 份）
├── downloads/                 # 桌面内置下载器目录
└── logs/app.log               # 日志（超过 2 MB 启动时轮转）
```

Android 端：线路与镜像结果保存在应用私有 SharedPreferences（不跨应用可见）；下载文件通过 MediaStore 写入公共「下载/GitHubGreen」，无需存储权限。

## 工作原理

```text
桌面本地代理（可选）:
  Git / curl / 浏览器 ─→ 127.0.0.1:17890 CONNECT ─→ 预检通过的优选 IP:443 ─→ GitHub
                        失败 → 备用 IP → … → 系统 DNS 回退

Hosts（桌面可选）:        github.com ──hosts──→ 优选 IP
镜像下载:                 镜像前缀（自动测速/回退） ─→ 文件；失败回退直连

Android DNS-only VPN:
  系统 DNS 查询 ─→ TUN 10.111.222.2:53
    ├─ GitHub 域名 A 查询     → 直接返回优选 IP（TTL 30s）
    ├─ GitHub 域名 AAAA/HTTPS → 空 NOERROR（IPv4 优先，避免走 AAAA）
    └─ 其他域名               → 通过受保护的 UDP Socket 转发到当前网络 DNS/公共 DNS
  其他 TCP/UDP 流量不经过 VPN
```

1. **候选收集**：并发获取 GitHub520 快照、AliDNS/DNSPod/Cloudflare/Google DoH、本机 DNS 与已知 GitHub 节点；所有来源一视同仁，必须通过后续验证。
2. **TLS + HTTPS 双重验证**：先做 TCP + TLS 握手并校验证书与主机名；再对最快的若干候选发起真实 HTTPS 请求，淘汰「TLS 能握手但 HTTPS 被阻断/挂起」的 IP。若整个域名没有候选通过 HTTPS 探测但存在 TLS 可用候选，则标记为「仅 TLS」保留；本地代理仍会在真正连接前重新预检并自动切换，Hosts/Android DNS 会显示黄色「仅 TLS」提示。
3. **备用 IP 与故障切换**：桌面代理对每个域名保存最多 8 个备用候选（已验证优先、TLS 可用其次、其余候选兜底），连接前预检（4.2 秒上限），成功缓存 90 秒，失败冷却 30 秒；整轮失败时清除冷却并回退系统 DNS，避免卡死在不可用线路。
4. **本地代理无中间人**：只替换「连接到哪个 IP」，不改写 TLS 内容，因此无需安装证书，也看不到 HTTPS 明文。
5. **Android DNS-only VPN**：只添加 `addRoute("10.111.222.2", 32)`，普通流量不进入 TUN，因此不需要 tun2socks。应用通过 `addDisallowedApplication(packageName)` 让自身的上游 DNS 转发与下载请求绕过 VPN，并用 `protect(socket)` 发送上游查询。

## 安全边界与已知限制

- 本工具不提供远程代理服务器、VPN 节点或“翻墙”能力，只做本机线路优选、连接调度、Hosts/DNS 调度与镜像下载管理；若网络完全禁止访问相关资源则无法绕过。
- 桌面端只监听 `127.0.0.1`；不会自动修改系统代理。浏览器要享受代理加速需手动配置代理/PAC，或使用 Hosts。
- Git 自动加速只影响 Git 全局 HTTPS 代理项，不影响 SSH（`git@github.com:...`）。
- Hosts 需要管理员权限；Linux 无图形授权时只会尝试 `pkexec`/免密 `sudo -n`，不会在网页中索要密码。
- 仅处理 IPv4；IPv6-only 环境效果受限。
- 公共镜像可用性与内容由第三方决定；工具只校验状态码与 ZIP 文件头，不能保证内容未被篡改。
- **Android**：仅加速使用系统 DNS 的应用；私人 DNS（DoT）与浏览器安全 DNS（DoH）会绕过；不代理 TCP/UDP，不修改系统代理；部分应用硬编码 DNS 或直连 IP 时无效。上游 DNS 转发依赖当前网络允许访问所捕获的 DNS 服务器或公共 DNS，失败时非 GitHub 域名可能解析失败（此时可关闭加速恢复；或设备网络本身限制了外部 DNS）。
- **托盘**：Linux 需要桌面环境实现 StatusNotifierWatcher（KDE 原生、GNOME 需扩展）；无宿主时程序继续运行在终端且无托盘图标。Windows 托盘使用 Win32 API，已交叉编译但未在当前 Linux 环境实机运行。
- **测试范围**：自动化运行测试在 Linux（桌面端）与 Android 16 x86_64 模拟器（Android 端）完成；Windows 版本为交叉编译并进行 PE/资源/子系统结构检查，未在真实 Windows 桌面执行 UI 与 UAC 流程。
- 未签名的桌面/Android 个人构建首次运行可能触发系统安全提示，请确认来源。

## 构建与测试

本地构建不依赖任何固定机器路径：所需工具全部从 `PATH` 或标准环境变量获取。

- 通用：Go 1.22+（开发使用 1.23.4）、`tar`、`zip`、`sha256sum`、Node.js（仅 JS 语法检查，运行时不需要）。
- Android（可选）：JDK 17+（`JAVA_HOME` 或在 `PATH` 中）、Android SDK（platform 36、build-tools 35+）。SDK 路径通过 `ANDROID_HOME` / `ANDROID_SDK_ROOT` 提供，脚本会自动生成被 `.gitignore` 忽略的 `android/local.properties`；也可自行写入 `sdk.dir`。首次构建需要 Gradle 依赖缓存或网络。
- Windows 版本资源：检测到 `x86_64-w64-mingw32-windres` 时按当前版本号重新生成 `.syso`，否则使用仓库中已提交的资源文件。
- Go 依赖仅 `github.com/godbus/dbus/v5` 与其 `x/sys`，已放在 `vendor/`，可离线构建。

```bash
export JAVA_HOME=/path/to/jdk17
export ANDROID_HOME=/path/to/android-sdk       # 或 ANDROID_SDK_ROOT
./scripts/test.sh
./scripts/build.sh                             # 可用 VERSION=1.2.0 覆盖版本号；SKIP_ANDROID=1 跳过 APK
./scripts/build-android.sh
```

## GitHub Actions 自动发布与签名密钥

仓库内置两个工作流：

- **`.github/workflows/ci.yml`**：推送到 `main`、Pull Request 或手动触发时，运行 `scripts/test.sh`、构建桌面包与 Android release APK，并上传构建产物（保留 7 天）。
- **`.github/workflows/release.yml`**：推送 `v*` 标签或手动触发（Actions → Release → Run workflow，填写版本号）时，在干净的 `ubuntu-latest` 环境中同步版本号、重新生成 Windows 资源、构建 Linux/Windows/Android 三个产物及 `SHA256SUMS.txt`，自动创建 GitHub Release 并上传附件（含自动生成的 Release Notes）。

发布新版本只需：

```bash
# 首次关联远端（仓库已包含 main 分支与 v1.2.0 标签）
git remote add origin https://github.com/<owner>/<repo>.git
git push -u origin main
git push origin v1.2.0        # 触发 Release 工作流；之后每个新版本打新标签即可

# 也可以不打标签：GitHub → Actions → Release → Run workflow，填写版本号
```

> 若远端仓库已有提交，请先 `git pull --rebase origin main` 再推送。推送到 `main` 会自动触发 CI 工作流。

工作流会完成版本同步：标签（去掉前缀 `v`）写入 `VERSION`；Go 使用 `-ldflags -X main.version=...`；Android `versionName` 同步为该版本，`versionCode` 按 `major*10000 + minor*100 + patch` 计算（也可用环境变量 `VERSION_CODE` 覆盖）；Windows 版本资源由 MinGW `windres` 按新版本重新生成。

**签名密钥集成方式：**

- Android 演示签名密钥已随仓库集成：`android/keystore/githubgreen.jks` 与 `android/keystore/keystore.properties`（自签名，口令 `githubgreen`，别名 `githubgreen`），因此**无需任何本地配置或 GitHub Secrets 即可在 CI 中产出可安装的签名 APK**。
- 正式发布建议改为 GitHub Secrets 托管，工作流会自动优先使用它们：
  - `ANDROID_KEYSTORE_BASE64`：keystore 文件的 Base64（`base64 -w0 your-release.jks`）；
  - `ANDROID_KEYSTORE_PASSWORD`：store 密码；
  - `ANDROID_KEYSTORE_ALIAS`：key 别名；
  - `ANDROID_KEY_PASSWORD`：key 密码。
  配置后 Release 工作流会将其解码覆盖到 `android/keystore/githubgreen.jks` 并重写 `keystore.properties`；未配置时回退使用仓库内置演示密钥。可用 `gh` 设置：
  ```bash
  gh secret set ANDROID_KEYSTORE_BASE64 < <(base64 -w0 your-release.jks)
  gh secret set ANDROID_KEYSTORE_PASSWORD
  gh secret set ANDROID_KEYSTORE_ALIAS
  gh secret set ANDROID_KEY_PASSWORD
  ```
  公开仓库长期使用时，建议从版本库移除演示密钥并只保留 Secrets（同时删除 `keystore.properties` 中的口令）。
- Windows 可执行文件目前未做 Authenticode 代码签名；release 工作流使用自带 `GITHUB_TOKEN` 发布 Release，不需要额外 PAT。
- 工作流中使用的 Action：`actions/checkout@v4`、`actions/setup-go@v5`、`actions/setup-java@v4`、`actions/cache@v4`、`actions/upload-artifact@v4`、`softprops/action-gh-release@v2`。Android SDK 直接使用 GitHub 托管 Runner 预装版本并通过 `sdkmanager` 安装 `platforms;android-36`、`build-tools;35.0.0`（避免依赖第三方 setup-android Action 与固定本地路径）。

本地端到端测试（真实网络，依赖 curl、jq、git、unzip）：`BIN=./github-green ./scripts/e2e.sh`。

`scripts/test.sh` 中的 `dbus-run-session -- go test -run TestLinuxTrayDBus` 会启动私有会话总线与模拟 `StatusNotifierWatcher`，验证托盘服务名注册、SNI 属性、菜单布局/动态标签及菜单事件回调。

`scripts/e2e.sh` 覆盖：控制台启动、CSRF/Host 校验、一键加速（真实测速+代理+Git）、PAC、通过代理访问 API/Raw、`git clone` 自动走代理、Hosts 写入/移除/备份恢复逐字节比对、链接转换与凭据拒绝、内置下载器 ZIP 校验、端口热切换、停止加速还原 Git、SIGTERM 优雅退出、CLI `scan/hosts/download`。

Android 端已在 Android 16 模拟器实测：安装 release APK、测速 12/12、VPN 授权、前台服务与常驻通知、`github.com` 解析到优选 IP、非 GitHub 域名正常转发、按 Home 后通知保活且 DNS 加速持续、应用内下载并写入「下载/GitHubGreen」。

### 项目结构

```text
.
├── main.go / app*.go           # 桌面入口、CLI、一键加速、Hosts 与提权
├── scanner.go / proxy.go       # 线路验证、本地代理、预检与故障切换
├── mirrors.go / download.go    # 镜像检测/转换与下载器
├── gitcfg.go / hosts.go        # Git 配置备份还原与 Hosts 管理
├── server.go / web/            # 本地 API 与内嵌单页控制台
├── tray*.go                    # Windows Win32 托盘与 Linux D-Bus 托盘
├── platform_*.go               # 平台差异（浏览器、提权等）
├── android/                    # 原生 Kotlin Android 工程（VpnService、单页 WebView）
│   └── app/src/main/
│       ├── java/com/githubgreen/app/   # Engine / Scanner / Downloads / DNS / VpnService / MainActivity
│       ├── assets/www/                 # Android 单页界面
│       └── res/                        # 图标、主题、通知图标
├── assets/                     # 桌面图标与 Windows 资源脚本
├── vendor/                     # Go 依赖（godbus/dbus/v5）
├── .github/workflows/          # ci.yml（测试/构建）与 release.yml（打标签自动发布 Release）
├── android/keystore/           # 演示签名密钥（可被 GitHub Secrets 覆盖）
├── scripts/                    # build.sh / build-android.sh / test.sh / e2e.sh / gen-windows-resource.sh
├── docs/screenshots/           # 桌面、窄屏与 Android 截图
└── dist/                       # 本地构建产物与 SHA256SUMS（CI 中自动生成并上传 Release）
```

## 常见问题

**Q：桌面端点了一键加速，浏览器打开 GitHub 仍然慢？**
浏览器流量默认不走本地代理。请把浏览器 HTTP 代理设为 `127.0.0.1:17890`，或使用 PAC `http://127.0.0.1:17890/pac`，或写入 Hosts。Hosts 与浏览器安全 DNS 冲突时，请关闭安全 DNS 或改用代理/PAC。

**Q：关闭浏览器后加速会停吗？**
不会。桌面端由托盘进程保持服务与代理运行；Android 端由前台服务通知保活。只有点击「退出程序」/托盘「退出 GitHubGreen」、Android 关闭加速或系统强制停止后才会停止。

**Q：Linux 上没看到托盘图标？**
确认桌面环境提供 StatusNotifierWatcher（KDE 原生支持；GNOME 安装 AppIndicator/KStatusNotifierItem 扩展）。没有托盘宿主时程序仍会在终端运行并提供控制台，可正常用界面退出或 `Ctrl+C`；也可以用 `--no-tray` 明确禁用托盘。

**Q：Android 开启后浏览器仍打不开 GitHub？**
先确认页面没有黄色「私人 DNS 已开启」提示；然后在浏览器设置中关闭「安全 DNS / DoH」。可用 `adb shell ping github.com` 或系统工具查看解析结果是否变成页面上的优选 IP。关闭加速后系统 DNS 立即恢复。

**Q：Android 能否既加速网页又加速 git/其他 TCP 应用？**
当前 Android 版只做 DNS 层优选（免 Root、最省电、权限最小），不接管 TCP；Git 在手机上通常通过 Termux 使用，可继续走系统 DNS 受益，或使用桌面端的本地代理方案。

**Q：为什么线路显示「仅 TLS」？**
测速时该域名没有候选通过 HTTPS 探测，但存在 TLS 握手成功的节点。桌面代理会在真正连接前重新预检并自动切换，Hosts/Android DNS 下则可能不如「可用」稳定，可稍后重新测速。

**Q：退出后数据在哪里 / 如何完全卸载？**
桌面：程序旁 `GitHubGreen-data/`（页面底部会显示实际路径）；先移除 Hosts 区块（如写入过）、停止加速并退出，再删除程序目录即可。Android：在系统设置中卸载应用；已下载到「下载/GitHubGreen」的文件不会自动删除。

完整版本记录见 [CHANGELOG.md](CHANGELOG.md)。

## 许可证

[MIT License](LICENSE)

GitHubGreen 与 GitHub, Inc. 无关联。GitHub 是其各自权利人的商标。
