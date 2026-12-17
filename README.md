# GitHubGreen

> 绿色便携的 GitHub 访问加速工具 · **Windows 原生 C# 客户端 + Android 客户端** · 多标签界面、托盘/通知常驻、GitHub Release 自动升级

GitHubGreen 把「线路优选、本地智能代理、Git 自动加速、Hosts 管理、镜像下载」集中在一个界面里。Windows 客户端使用 **C# / .NET Framework 4.8 WPF** 原生实现，界面拆分为 4 个清晰标签页（加速 / 优选线路 / 镜像与下载 / 设置与更新），没有二级页面、没有二次确认弹窗，关闭窗口后驻留系统托盘；Android 客户端使用 **Kotlin + DNS-only `VpnService`**，以前台通知保活，保持单页滚动布局。所有桌面配置、备份与下载文件保存在程序旁，删除文件夹即可带走或清理。

<p>
  <img src="docs/screenshots/android.png" alt="GitHubGreen Android 端单页界面" width="330">
</p>

## 支持范围

| 平台 | 实现 | 产物 |
| --- | --- | --- |
| Windows 10+ x64 | C# / .NET Framework 4.8 WPF 原生客户端（`GitHubGreen.Core` 核心库 + `GitHubGreen.App` 界面/托盘） | `GitHubGreen-<版本>-windows-amd64.zip`（单文件绿色版，约 185 KB） |
| Android 10+ | Kotlin 原生应用 + WebView 单页界面 + `VpnService` | `GitHubGreen-<版本>-android.apk`（Release 签名） |

> 当前版本只发布 Windows 桌面端与 Android 端；不再提供 Linux 桌面版及 Linux 构建产物。

## 技术栈

- **Windows 客户端**：**C# + WPF，目标框架 .NET Framework 4.8**（仅支持 Windows 10 及以上；Windows 10 已内置该运行时），核心逻辑位于 `GitHubGreen.Core`（同时支持 `net48`/`net8.0` 编译与测试），App 将 Core 源码链接编译为单个 `GitHubGreen.exe`（约 300 KB，zip 约 185 KB），不使用任何第三方运行时 DLL，也无需额外安装 .NET 运行时。JSON 持久化与 GitHub API 解析使用内置的轻量 JSON 读写器；系统托盘使用 `NotifyIcon`；单实例通过命名 Mutex + EventWaitHandle 激活已有窗口；界面为 4 标签页 WPF + 深绿色主题与内联 Toast，不使用任何浏览器/WebView 运行时。
- **Android 客户端**：**Kotlin + Android SDK + WebView**。加速采用 **DNS-only `VpnService`**（只把虚拟 DNS 地址 `10.111.222.2/32` 路由进 TUN，不转发其他流量），由**前台服务 + 常驻通知**保活；线路测速、镜像检测、下载器均在 Kotlin 中实现，界面是与桌面端同一设计语言的单页 WebView。
- **为什么这样选型？** Windows 端需要本地 HTTP CONNECT 代理、Hosts 提权、Git 配置备份还原、GitHub Release 自更新与托盘常驻，C# + .NET Framework 4.8/WPF 可直接使用系统 API 与异步网络栈，且 Windows 10 及以上自带 4.8 运行时，产物只有约 185 KB；Android 端需要原生 `VpnService`、前台通知、DNS 报文处理与 MediaStore 下载，因此使用原生 Kotlin。两端共享的是设计与功能边界，而不是强行共用一套壳。

## 功能特性

| 模块 | 说明 |
| --- | --- |
| 界面布局 | Windows 使用 4 个标签页：**加速**（一键操作与三个通道）、**优选线路**（完整线路表）、**镜像与下载**（镜像解析/下载任务）、**设置与更新**（端口、自定义镜像、更新、目录与退出）；顶部状态栏与托盘始终可用，无二级页面或二次确认弹窗。Android 保持单页滚动界面。 |
| 线路优选 | GitHub520 快照 + AliDNS / DNSPod / Cloudflare / Google DoH + 本机 DNS + 已知节点；逐个进行 **TLS 握手（含证书/主机名校验）+ 真实 HTTPS GET** 验证；记录主 IP 与最多 8 个备用 IP；结果自动持久化。 |
| 本地智能代理（Windows） | 仅监听 `127.0.0.1:17890`；HTTPS 走 `CONNECT`，端到端加密，不装证书、不中间人解密；连接前 HTTPS 预检，失败自动切换备用 IP，再回退系统 DNS；失败 IP 冷却 30 秒，可用 IP 缓存 90 秒；提供只加速 GitHub 的 PAC。 |
| 一键加速（Windows） | 测速 → 启动代理 → 配置 Git。不修改 Hosts 与系统代理；停止或退出时自动还原 Git 配置。 |
| Git 自动加速 | 为 8 个 GitHub 相关域名写入 Git 全局 `http.<url>.proxy`，修改前备份原值（含多值配置），可一键还原。 |
| Hosts 加速（Windows 可选） | 只替换 `# GitHubGreen Start/End` 区块，外部记录逐字节保留；修改前自动备份（保留最近 30 份），卡片内下拉选择并恢复；写入系统 Hosts 时自动通过 UAC 重新启动自身提权，只在该辅助进程内改 hosts 并回传状态。 |
| 镜像下载 | 内置 `gh-proxy.org`、`gh-proxy.com`、`ghproxy.vip`、`ghproxy.net`、`ghfast.top` + 最多 8 个自定义镜像；拉取真实 ZIP 文件头检测可用性；粘贴链接生成加速地址；内置下载器自动选最快可用镜像、失败回退直连，支持取消/重试/打开/移除。 |
| Windows 持久性（托盘） | 关闭窗口仅隐藏到系统托盘，加速与下载继续运行；左键单击托盘图标打开主界面，右键菜单可「启动/停止加速」「退出 GitHubGreen」。 |
| Windows 自动更新 | 从公开仓库 `jiangood/GitHubGreen` 的最新 GitHub Release 读取 Windows 更新包，下载 `SHA256SUMS.txt` 校验 SHA-256，解压并替换当前 exe，提示立即重启生效。 |
| Android DNS 加速 | 免 Root。基于 `VpnService` 的 DNS-only 方案：GitHub 域名由本地返回优选 IP，其他域名转发到当前网络 DNS（并带公共 DNS 回退），**普通流量不经过 VPN**。A/AAAA/HTTPS 查询分别处理，IPv4 优先。 |
| Android 持久性 | VPN 服务运行在前台并显示常驻通知；按 Home 或返回键后服务与 DNS 加速继续运行，通知可随时回到控制台或停止。`START_STICKY` 提高被系统回收后的恢复概率。 |
| Android 其他功能 | 单页界面内完成线路测速、镜像转换、系统下载（保存到「下载/GitHubGreen」）、下载任务管理（取消/重试/打开/移除）、自定义镜像；检测「私人 DNS」并给出跳转关闭入口；**应用内更新**（后台检查 GitHub Release、应用内下载 APK、进度显示、SHA-256 校验、调起系统安装器覆盖升级）。 |
| 绿色便携（Windows） | 单文件 `GitHubGreen.exe`（约 300 KB），仅支持 Windows 10 及以上，依赖系统内置的 .NET Framework 4.8，无需额外安装运行时；默认数据目录为程序旁 `GitHubGreen-data/`，不可写时回退到 `%LOCALAPPDATA%\GitHubGreen`。Android 使用系统标准安装与 MediaStore 下载目录。 |
| 本地安全 | 代理只监听 `127.0.0.1`；镜像转换拒绝携带账号/Token 的链接；Hosts 提权仅接受带严格校验的标记区块；下载文件名做 Windows 保留名/非法字符清理；更新前强制校验 SHA-256。 |

## 自动升级（GitHub Release 产物）

- **Windows 端**：「设置与更新」标签页点击「检查更新」，或点击「下载并安装」。检查通过 GitHub API 读取 `jiangood/GitHubGreen` 的最新 Release；若有更高版本：下载 `GitHubGreen-<版本>-windows-amd64.zip`，从 Release 附件 `SHA256SUMS.txt` 取对应 SHA-256 并校验，随后重命名正在运行的 exe 为 `.old-*`，解压新 exe 到原位置，点击「立即重启」后替换生效；下次启动自动清理 `.old-*`。更新失败不会破坏当前正在运行的程序。
- **Android 端（应用内更新）**：应用启动时后台检查最新 Release；发现更高版本且存在 `-android.apk` 资产时，主界面显示更新提示。点击「下载更新」后**在应用内直接下载**官方 APK（优先 API/镜像、失败回退直连），显示进度与速度；下载完成后用 Release 附件 `SHA256SUMS.txt` 校验 SHA-256，校验通过后按钮变为「立即安装」，点击即调起系统安装界面完成覆盖升级（首次会引导允许「安装未知应用」；同签名密钥升级保留线路、设置与数据，无需跳转浏览器）。
- 更新源固定为 GitHub Release 资产，不依赖任何额外的更新服务器或本地上传。

## 获取与运行

构建产物位于 `dist/`：

| 文件 | 说明 |
| --- | --- |
| `dist/GitHubGreen-2.2.0-windows-amd64.zip` | Windows 10+ x64 绿色版（约 185 KB；C# WPF 单文件 `GitHubGreen.exe`，含托盘） |
| `dist/GitHubGreen-2.2.0-android.apk` | Android 10+ APK（自签名 release 构建，约 2.2 MB） |
| `dist/SHA256SUMS.txt` | 上述产物的 SHA-256 校验值 |

Release 页面：<https://github.com/jiangood/GitHubGreen/releases>

### Windows

1. 解压 `GitHubGreen-2.2.0-windows-amd64.zip` 到任意可写目录。
2. 双击 **`GitHubGreen.exe`**。主界面打开，同时任务栏通知区域出现 **GitHubGreen 托盘图标**。
3. 点击 **一键加速**。之后关闭窗口不会停止程序——它会隐藏到系统托盘，本地代理与 Git 配置继续生效。
4. 左键单击托盘图标可重新打开主界面；右键菜单可直接「启动加速 / 停止加速」或「退出 GitHubGreen」。
5. 退出：托盘菜单「退出 GitHubGreen」，或「设置与更新」标签页的「退出程序」。程序会停止本地代理、还原 Git 配置、保存状态并移除托盘图标。

> 未签名个人工具首次运行可能触发 SmartScreen 提示，确认来源后可选择「更多信息 → 仍要运行」。若异常退出后 Git 仍指向旧代理，重新打开程序，在「Git 自动加速」卡片点击「还原 Git 配置」即可。

### Android

1. 将 `GitHubGreen-2.2.0-android.apk` 传到手机，允许「安装未知来源应用」后安装（要求 Android 10 及以上，arm64/arm/x86 通用）。
2. 首次打开会请求通知权限——请允许，以便前台服务通知常驻（Android 13+ 若拒绝，服务仍可运行，但通知栏可能不显示）。
3. 点击 **开启 DNS 加速**：
   - 若尚未测速，会先自动测速（约 15–25 秒），随后弹出系统 VPN 授权对话框；
   - 授权框说明「允许监控网络流量」是所有 VPN 服务的系统标准提示；本应用只建立一条指向虚拟 DNS 地址的路由，不转发其他流量；
   - 点击 **确定/OK** 后，状态栏出现钥匙/VPN 标记和常驻通知「GitHubGreen 正在加速」。
4. 之后系统 DNS 中解析 GitHub 相关域名会返回优选 IP；其他域名正常转发到当前网络 DNS。可以回到桌面或切换到浏览器，通知与加速继续运行。
5. 关闭加速：回到应用点击 **关闭 DNS 加速**，或在通知中停止服务（不同系统版本操作略有差异）。关闭后系统 DNS 立即恢复。

**Android 端重要提示**

- **必须关闭「私人 DNS」**：设置 → 网络和互联网 → 私人 DNS → 选择「关闭」。页面检测到私人 DNS 开启时会显示黄色提示和「去关闭」按钮。私人 DNS（DoT）会绕过本应用的 DNS 拦截。
- **浏览器安全 DNS（DoH）**：Chrome 等浏览器若启用「使用安全 DNS」，会绕过系统 DNS，请关闭或改回「使用当前服务提供商」。
- 本应用基于 DNS 优化线路，不代理普通 TCP 流量、不修改系统代理、不需要 Root；隐藏的 IP 直连或硬编码 DNS 的应用不受影响。
- 下载任务在应用进程内运行，保存到系统「下载/GitHubGreen」；任务记录不跨进程持久化，文件本身会保留。下载完成可点「打开」交给系统处理。
- 该 APK 使用仓库内自签名密钥（`android/keystore/githubgreen.jks`，口令 `githubgreen`）签名，仅用于演示与个人使用，上架应用商店需替换为你自己的发布密钥。
- 应用内更新首次安装时，Android 会要求允许 GitHubGreen「安装未知应用」，按提示在系统设置中打开开关后返回即可继续；更新包会校验 SHA-256，系统还会校验签名一致后才覆盖安装。

## 使用指南（标签页界面）

Windows 端把功能拆成 4 个标签页，顶部状态栏（版本/加速状态）与底部提示固定可见：

1. **加速**：一键加速/停止/重新测速，以及「本地智能代理」「Git 自动加速」「Hosts 加速」三个通道卡片。
2. **优选线路**：完整的域名线路表（IP、来源、延迟、状态与失败原因）。
3. **镜像与下载**：左侧镜像链接解析、镜像状态与自定义提示，右侧下载任务与进度，左右并排。
4. **设置与更新**：代理端口、自动加速、自定义镜像、检查/安装更新、数据/下载目录与退出程序。

Android 端保持单页滚动界面。

### 一键加速（Windows）

点击「一键加速」依次完成：线路优选 → 启动本地智能代理 → 配置 Git。它**不修改** Hosts、不修改系统代理、不需要管理员权限。

- **Git**：直接 `git clone https://github.com/owner/repo.git` 即可自动走本地代理。
- **curl 等工具**：`curl -x http://127.0.0.1:17890 https://github.com/...`（以界面显示的端口为准，默认 `17890`）。
- **浏览器**：把 HTTP 代理设为 `127.0.0.1:17890`，或更推荐使用仅对 GitHub 生效的 PAC 地址 `http://127.0.0.1:17890/pac`（点击「本地智能代理」卡片中的「PAC 地址」即可复制）。本地代理不会自动修改系统代理，以免影响其他网络流量与已有代理软件。
- **停止加速**：停止代理并还原 Git 配置；Hosts 区块是独立开关，需要单独点「移除」。
- **退出程序**：「设置与更新」标签页的「退出程序」或托盘菜单；正常退出同样会停止代理并还原 Git。

### Hosts 加速（Windows 可选）

适合希望浏览器直接访问 GitHub 的场景。先测速（或一键加速会自动测速），然后在「Hosts 加速」卡片：

1. 点「写入 Hosts」。当前进程无权限时：Windows 会弹出 UAC 授权，确认后由同一个 exe 以管理员权限运行 `--apply-hosts` 辅助模式完成写入。
2. 只替换 `# GitHubGreen Start` 到 `# GitHubGreen End` 之间的内容，外部记录逐字节保留，行尾风格与 UTF-8 BOM 保持一致。
3. 每次写入、移除、恢复前都会自动备份到 `GitHubGreen-data/backups/`（保留最近 30 份）。卡片内出现「备份下拉框 + 恢复」：选择任意备份点「恢复」，恢复前还会再备份当前文件。
4. 点「移除」只删除 GitHubGreen 标记区块。Hosts 方式会受系统 DNS 缓存、浏览器安全 DNS、VPN/代理软件影响；IP 过期后重新测速并「更新 Hosts」即可。

### 镜像下载

在「镜像下载」卡片粘贴链接（Release / Archive / Raw / Gist），点「解析」生成各镜像通道并按当前健康检测标记推荐；点「下载」则交给内置下载器：

- 自动选择延迟最低的可用镜像，失败时按顺序尝试下一个并最终回退直连；
- 自动重名避让（`name (1).ext`），显示进度/速度/通道，可取消、重试、打开、移除记录；
- Windows 保存到 `<数据目录>/downloads/`；Android 保存到系统「下载/GitHubGreen」；
- 「镜像状态」区域以紧凑标签展示每个镜像的检测结果；支持最多 8 个自定义镜像，每行一个，`{url}` 代表原始链接，省略时自动在末尾补 `/{url}`，保存后自动重新测速并验证镜像。

> 公共镜像仅用于公开资源，不要通过镜像访问私有仓库或携带 Token、Cookie。下载可执行文件后请核对官方哈希。

### 设置

同一页面底部：
- **代理端口**（Windows）：1024–65535；保存后若代理正在运行会立即热切换，Git 配置同步更新。Android 没有本地代理端口设置。
- **启动时自动加速**（Windows）：下次打开后自动测速、启动代理并配置 Git。
- **自定义镜像**：见上。
- **更新与路径**：检查更新、下载并安装、立即重启；显示数据目录与下载目录，可打开目录或退出程序。
- **退出**：Windows 请使用托盘菜单或「退出程序」，不要通过任务管理器强杀，以免丢失 Git 还原清理。

## 构建、测试与发布

### 目录结构

```text
windows/
├── Directory.Build.props                 # 版本号从根 VERSION 读取
├── src/
│   ├── GitHubGreen.Core/                 # 核心逻辑（net8.0;net48，扫描/代理/Hosts/Git/下载/更新）
│   └── GitHubGreen.App/                  # WPF 多标签客户端 + 托盘（net48，链接 Core 源码编译为单 exe）
└── tests/GitHubGreen.Core.Tests/         # xUnit 单元测试（net8.0;net48）
android/                                  # Kotlin + Android SDK 项目
scripts/
├── build.sh                              # Windows zip + Android APK + SHA256SUMS.txt
├── build-windows.sh                      # 发布 C# WPF 单文件 exe 并打包 zip
├── build-android.sh                      # 构建并签名 Release APK
└── test.sh                               # Core 单元测试 + WPF 编译
.github/workflows/
├── ci.yml                                # Windows 测试 + Ubuntu 发行包构建
└── release.yml                           # 标签/手动触发构建并发布 GitHub Release
docs/verification.md                      # 验证记录
VERSION                                   # 当前版本号（三端共享）
```

### 本地构建与测试

工具链均从 `PATH` 或环境变量获取，不依赖任何本机固定路径：

- `.NET 8 SDK`（仅作为编译 net48 WPF 的构建工具，开发使用 `8.0.404`；目标机器无需安装）
- `zip`（或 `python3`）与 `sha256sum`
- Android APK 可选：JDK 17+、Android SDK（platform 36、build-tools 35+）与网络或已缓存 Gradle 依赖

```bash
./scripts/test.sh                                # Core 单元测试 + WPF 编译 + Android JS 语法检查
./scripts/build.sh                               # 构建 Windows zip + Android APK + 校验和
VERSION=2.0.2 ./scripts/build.sh                 # 临时覆盖版本号（构建前同步写入 VERSION）
SKIP_ANDROID=1 ./scripts/build.sh                # 只构建 Windows 包
DOTNET=/path/to/dotnet ANDROID_HOME=/path/to/sdk ./scripts/build.sh
```

- Windows 版本号由 `VERSION` 文件驱动：`scripts/build-windows.sh` 通过 `-p:Version=...` 注入 MSBuild，`GitHubGreen.Core` 在运行时读取 `AssemblyInformationalVersion`（显示版本与自动更新比较均使用该值）。
- Android `versionName` 从根 `VERSION` 或 `-PversionName` 注入，`versionCode` 按 `major*10000 + minor*100 + patch` 计算（也可用环境变量 `VERSION_CODE` 覆盖）；运行时版本从已安装 APK 的 `versionName` 读取。

### CI 与 Release 工作流

- **`.github/workflows/ci.yml`**
  - `windows` 任务：`windows-latest` 上执行 `./scripts/test.sh`（真实 Windows 环境编译 WPF，并分别运行 Core 的 `net8.0` 与 `net48` 单元测试）。
  - `package` 任务：`ubuntu-latest` 上安装 Android SDK/Gradle 缓存，执行 `./scripts/build.sh` 生成 Windows zip、Android APK 与 `SHA256SUMS.txt`，校验校验和后上传产物。
- **`.github/workflows/release.yml`**
  - 推送 `v*` 标签触发，或 Actions → Release → Run workflow 手动填写版本号触发。
  - 工作流先把版本号写入 `VERSION`，再运行 `./scripts/test.sh` 与 `./scripts/build.sh`，验证 `sha256sum -c SHA256SUMS.txt`，最后用 `softprops/action-gh-release@v2` 与 `GITHUB_TOKEN` 创建 GitHub Release，上传 Windows zip、Android APK 与 `SHA256SUMS.txt`（不再产生任何 Linux 产物）。
  - Windows C# 客户端不依赖外部更新服务器，直接读取该 Release 的 zip 资产和 `SHA256SUMS.txt` 完成自更新；因此发布资产命名必须保持 `GitHubGreen-<版本>-windows-amd64.zip` 与 `GitHubGreen-<版本>-android.apk`。
- **Android 签名密钥**：仓库内置演示密钥 `android/keystore/githubgreen.jks` + `keystore.properties`，零配置即可签名；CI 若配置 Secrets `ANDROID_KEYSTORE_BASE64`、`ANDROID_KEYSTORE_PASSWORD`、`ANDROID_KEYSTORE_ALIAS`、`ANDROID_KEY_PASSWORD`，会使用 Secrets 覆盖签名密钥与属性。
- Windows 可执行文件目前未做 Authenticode 代码签名；Release 发布使用仓库自带 `GITHUB_TOKEN`，不需要额外 PAT。

## 数据目录（Windows 绿色便携）

默认在程序所在目录创建 `GitHubGreen-data/`；不可写时回退 `%LOCALAPPDATA%\GitHubGreen`，也可用启动参数 `--data-dir DIR` 指定。

```text
GitHubGreen-data/
├── state.json                 # 设置、最近测速、镜像状态、下载任务记录
├── git-proxy-backup.json      # Git 代理原值（还原后删除）
├── hosts-pending.txt / hosts-elevate-status.json  # UAC 提权写入 Hosts 的临时文件
├── updates/                   # 自动更新下载的临时更新包（校验安装后删除）
├── backups/hosts-*.bak        # Hosts 自动备份（最多 30 份）
└── downloads/                 # 内置下载器目录
```

Android 端：线路与镜像结果保存在应用私有 SharedPreferences（不跨应用可见）；下载文件通过 MediaStore 写入公共「下载/GitHubGreen」，无需存储权限。

## 工作原理

```text
Windows 本地代理（可选）:
  Git / curl / 浏览器 ─→ 127.0.0.1:17890 CONNECT ─→ 预检通过的优选 IP:443 ─→ GitHub
                         失败 → 备用 IP → … → 系统 DNS 回退

Windows Hosts（可选）:     github.com ──hosts──→ 优选 IP
Windows 自动更新:          GitHub Release latest → Windows zip + SHA256SUMS.txt → 校验 → 替换 exe → 重启

Android DNS-only VPN:
  系统 DNS 查询 ─→ TUN 10.111.222.2:53
    ├─ GitHub 域名 A 查询     → 直接返回优选 IP（TTL 30s）
    ├─ GitHub 域名 AAAA/HTTPS → 空 NOERROR（IPv4 优先，避免走 AAAA）
    └─ 其他域名               → 通过受保护的 UDP Socket 转发到当前网络 DNS/公共 DNS
  其他 TCP/UDP 流量不经过 VPN
```

1. **候选收集**：并发获取 GitHub520 快照、AliDNS/DNSPod/Cloudflare/Google DoH、本机 DNS 与已知 GitHub 节点；所有来源一视同仁，必须通过后续验证。
2. **TLS + HTTPS 双重验证**：先做 TCP + TLS 握手并校验证书与主机名；再对最快的若干候选发起真实 HTTPS 请求，淘汰「TLS 能握手但 HTTPS 被阻断/挂起」的 IP。若整个域名没有候选通过 HTTPS 探测但存在 TLS 可用候选，则标记为「仅 TLS」保留；Windows 本地代理仍会在真正连接前重新预检并自动切换，Android DNS 会显示黄色「仅 TLS」提示。
3. **备用 IP 与故障切换**：Windows 代理对每个域名保存最多 8 个备用候选（已验证优先、TLS 可用其次、其余候选兜底），连接前预检（约 4 秒上限），成功缓存 90 秒，失败冷却 30 秒；整轮失败时清除冷却并回退系统 DNS，避免卡死在不可用线路。
4. **本地代理无中间人**：只替换「连接到哪个 IP」，不改写 TLS 内容，因此无需安装证书，也看不到 HTTPS 明文。
5. **Android DNS-only VPN**：只添加 `addRoute("10.111.222.2", 32)`，普通流量不进入 TUN，因此不需要 tun2socks。应用通过 `addDisallowedApplication(packageName)` 让自身的上游 DNS 转发与下载请求绕过 VPN，并用 `protect(socket)` 发送上游查询。

## 安全边界与已知限制

- 本工具不提供远程代理服务器、VPN 节点或“翻墙”能力，只做本机线路优选、连接调度、Hosts/DNS 调度与镜像下载管理；若网络完全禁止访问相关资源则无法绕过。
- Windows 代理只监听 `127.0.0.1`；不会自动修改系统代理。浏览器要享受代理加速需手动配置代理/PAC，或使用 Hosts。
- Hosts 写入需要管理员权限；通过自身 UAC 提权辅助进程完成，只改动 `# GitHubGreen Start/End` 标记区块。
- Hosts 加速受系统 DNS 缓存、浏览器安全 DNS（DoH）、VPN/代理软件影响；Android 必须关闭私人 DNS。
- 公共镜像可用性受第三方状态影响；下载失败会自动回退直连，重试按钮可重新发起。
- Windows 更新包未签 Authenticode；更新只校验 Release 附件 `SHA256SUMS.txt` 中的 SHA-256，无法防御 GitHub 账号或 Release 本身被攻破的情况。
- Windows 客户端目标为 .NET Framework 4.8（仅支持 Windows 10 及以上，Windows 10 已内置 .NET Framework 4.8，无需兼容更旧系统）。单文件 `GitHubGreen.exe` 约 300 KB，zip 约 185 KB，运行时没有第三方 DLL。
- 当前自动化验证覆盖 Core 的 `net8.0` 与 `net48` 单元测试（`net48` 在 GitHub Windows Runner 上执行）、跨平台 WPF 编译与打包检查、Android 构建与模拟器验证；真实 Windows 桌面 UI、托盘鼠标交互与 UAC 弹窗需在 Windows 上人工/CI 运行（见 `docs/verification.md`）。
