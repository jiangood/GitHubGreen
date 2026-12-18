# GitHubGreen

> 绿色便携的 GitHub 访问加速工具 · **Windows 原生 C# 客户端（仅 Hosts 模式）+ Android 客户端**

GitHubGreen 把「线路优选、Hosts 管理」集中在一个界面里。Windows 客户端使用 **C# / .NET Framework 4.8 Windows Forms** 原生实现，采用深绿色自绘主题与左侧导航（一键加速 / 设置与更新），以圆角卡片展示状态、指标与线路列表；没有二级页面、没有确认弹窗、不驻留托盘，关闭窗口即退出程序；加速只支持 **Hosts 模式**，不启动本地代理、不修改 Git 配置。Android 客户端使用 **Kotlin + DNS-only `VpnService`**，以前台通知保活，保持同设计语言的单页滚动布局。所有桌面状态与备份保存在程序旁，删除文件夹即可带走或清理。

<p>
  <img src="docs/screenshots/android.png" alt="GitHubGreen Android 端单页界面" width="330">
</p>

## 支持范围

| 平台 | 实现 | 产物 |
| --- | --- | --- |
| Windows 10+ x64 | C# / .NET Framework 4.8 Windows Forms 原生客户端（`GitHubGreen.Core` 核心库 + `GitHubGreen.App` 界面） | `GitHubGreen-<版本>-windows-amd64.zip`（单文件绿色版，约 200 KB） |
| Android 10+ | Kotlin 原生应用 + 原生 View 单页界面 + `VpnService` | `GitHubGreen-<版本>-android.apk`（Release 签名） |

> 当前版本只发布 Windows 桌面端与 Android 端；不再提供 Linux 桌面版及 Linux 构建产物。

## 技术栈

- **Windows 客户端**：**C# + Windows Forms，目标框架 .NET Framework 4.8**（仅支持 Windows 10 及以上；Windows 10 已内置该运行时），核心逻辑位于 `GitHubGreen.Core`（同时支持 `net48`/`net8.0` 编译与测试），App 将 Core 源码链接编译为单个带版本号的 exe（如 `GitHubGreen-2.7.0.exe`，约 200 KB，zip 约 120 KB），不使用任何第三方运行时 DLL，也无需额外安装 .NET 运行时。JSON 持久化与 GitHub API 解析使用内置的轻量 JSON 读写器；单实例按版本隔离（命名 Mutex + EventWaitHandle），同版本重复启动会激活已有窗口，不同版本 exe 可并存由用户自行选择；界面使用自绘圆角卡片、胶囊按钮、矢量图标、深色下拉与自绘线路列表，不依赖系统主题控件、托盘、浏览器或 WebView 运行时。
- **Android 客户端**：**Kotlin + Android SDK 原生 View**（不使用 WebView、无第三方依赖）。加速采用 **DNS-only `VpnService`**（只把虚拟 DNS 地址 `10.111.222.2/32` 路由进 TUN，不转发其他流量），由**前台服务 + 常驻通知**保活；线路测速、镜像检测、下载器均在 Kotlin 中实现，界面由原生框架视图与自绘控件构建，保持与桌面端同一设计语言的单页滚动布局。
- **为什么这样选型？** Windows 端只需要 Hosts 写入与 UAC 提权、线路优选和简单更新提示，C# + .NET Framework 4.8 WinForms 可直接使用系统 API 与异步网络栈，且 Windows 10 及以上自带 4.8 运行时，产物很小；Android 端需要原生 `VpnService`、前台通知、DNS 报文处理与 MediaStore 下载，因此使用原生 Kotlin。两端共享的是设计与功能边界，而不是强行共用一套壳。

## 功能特性

| 模块 | 说明 |
| --- | --- |
| 界面布局 | Windows 使用左侧导航 + 右侧卡片：**一键加速**（状态与主/次操作、三项指标、「Hosts 详情与备份」「优选线路」卡片）、**设置与更新**（软件更新、数据与程序）；深绿色主题、自绘圆角卡片/胶囊按钮/矢量图标/带延迟条与状态徽章的线路列表/细滚动条，默认窗口 940×720（最小 800×600）。Android 使用原生 Kotlin 视图保持单页滚动界面（圆角卡片、胶囊按钮、矢量图标、延迟条与状态徽章）。 |
| 线路优选 | GitHub520 快照 + AliDNS / DNSPod / Cloudflare / Google DoH + 本机 DNS + 已知节点；逐个进行 **TLS 握手（含证书/主机名校验）+ 真实 HTTPS GET** 验证；记录主 IP 与最多 8 个备用 IP；结果自动持久化。 |
| Hosts 加速（Windows，唯一加速模式） | 只替换 `# GitHubGreen Start/End` 区块，外部记录逐字节保留；修改前自动备份（保留最近 30 份），卡片内下拉选择并恢复；写入系统 Hosts 时自动通过 UAC 重新启动自身提权，只在该辅助进程内改 hosts 并回传状态。 |
| 一键加速（Windows） | 单一主按钮按状态切换：「一键加速」（线路优选 → 写入系统 Hosts）/「停止加速」（移除标记区块）；次要按钮为「仅测速」或「更新 Hosts」。不启动本地代理、不修改 Git 配置、不修改系统代理、不安装证书。 |
| Windows 关闭行为 | 不驻留系统托盘；关闭窗口或点击「退出程序」即退出进程，已写入的 Hosts 标记区块保持原状，可手动移除或再次打开程序停止加速。再次启动 exe 时会唤起已有实例窗口。 |
| Windows 更新 | 从公开仓库 `jiangood/GitHubGreen` 的最新 GitHub Release 读取 Windows 更新包下载地址，界面显示链接，支持「下载到当前目录」（流式下载 zip 到 exe 所在目录）或「打开下载页」用默认浏览器打开；不自动解压、替换或重启，由用户解压后自行选择启动带版本号的新 exe。 |
| Android DNS 加速 | 免 Root。基于 `VpnService` 的 DNS-only 方案：GitHub 域名由本地返回优选 IP，其他域名转发到当前网络 DNS（并带公共 DNS 回退），**普通流量不经过 VPN**。A/AAAA/HTTPS 查询分别处理，IPv4 优先。 |
| Android 持久性 | VPN 服务运行在前台并显示常驻通知；按 Home 或返回键后服务与 DNS 加速继续运行，通知可随时回到控制台或停止。`START_STICKY` 提高被系统回收后的恢复概率。 |
| Android 其他功能 | 单页界面内完成线路测速、镜像转换、系统下载（保存到「下载/GitHubGreen」）、下载任务管理（取消/重试/打开/移除）、自定义镜像；检测「私人 DNS」并给出跳转关闭入口；**自动升级**（启动/回到前台自动检查 GitHub Release、自动在应用内下载 APK、进度显示、SHA-256 校验、校验通过后自动调起系统安装器覆盖升级，缺少安装权限时自动引导授权后继续）。 |
| 绿色便携（Windows） | 单文件 `GitHubGreen-<版本>.exe`（约 200 KB），仅支持 Windows 10 及以上，依赖系统内置的 .NET Framework 4.8，无需额外安装运行时；默认数据目录为程序旁 `GitHubGreen-data/`（同目录多版本共享状态与 Hosts 备份），不可写时回退到 `%LOCALAPPDATA%\GitHubGreen`。Android 使用系统标准安装与 MediaStore 下载目录。 |
| 本地安全 | Windows 加速只修改标明 `# GitHubGreen Start/End` 的 Hosts 区块，提权仅接受带严格校验的标记区块，修改前自动备份；Windows 更新只从官方 Release 资产下载 zip 到当前目录或打开浏览器，不自动解压、不替换 exe、不执行任何更新文件。 |

## 更新方式（GitHub Release 产物）

- **Windows 端（下载地址 / 下载到当前目录）**：在「设置与更新」页点击「检查更新」。检查通过 GitHub API 读取 `jiangood/GitHubGreen` 的最新 Release；若有更高版本，界面显示 Windows zip 下载地址、下载进度，并提供「下载到当前目录」与「打开下载页」按钮：
  - **下载到当前目录**：在应用内把 `GitHubGreen-<版本>-windows-amd64.zip` 流式下载到当前 exe 所在目录（先写入 `.part` 临时文件，完成后落到目标文件），显示进度条与百分比，不自动解压、不替换 exe、不重启。压缩包内文件直接位于 zip 根目录（无嵌套文件夹），在程序目录解压后新版 exe 与旧版 exe 同级并存。
  - **打开下载页**：用默认浏览器打开 Release 资产地址，由用户自行下载。
  - 每个发布 exe 的文件名都带版本号（如 `GitHubGreen-2.7.0.exe`）；发布 zip 采用根目录平铺结构，解压到当前程序目录后新版 exe 直接与旧版 exe 同级并存，由用户自行选择启动哪个版本。单实例按版本隔离，不同版本可同时运行。如需校验可对照 Release 附件 `SHA256SUMS.txt`。
- **Android 端（自动升级）**：应用启动时及回到前台（6 小时内节流）后台检查最新 Release；发现更高版本且存在 `-android.apk` 资产时，主界面显示更新提示并**自动在应用内下载**官方 APK（优先 API/镜像、失败回退直连），显示进度与速度；下载完成后用 Release 附件 `SHA256SUMS.txt` 校验 SHA-256，校验通过后**自动调起系统安装界面**完成覆盖升级（首次会引导允许「安装未知应用」，返回后自动继续安装；同签名密钥升级保留线路、设置与数据，无需跳转浏览器）。下载/校验/安装失败时界面保留「重试更新」「立即安装」按钮作为手动兜底。
- 更新源固定为 GitHub Release 资产，不依赖任何额外的更新服务器或本地上传。

## 获取与运行

构建产物位于 `dist/`：

| 文件 | 说明 |
| --- | --- |
| `dist/GitHubGreen-2.7.0-windows-amd64.zip` | Windows 10+ x64 绿色版（根目录平铺 zip，含 `GitHubGreen-2.7.0.exe`，仅 Hosts 模式） |
| `dist/GitHubGreen-2.7.0-android.apk` | Android 10+ APK（自签名 release 构建，约 2.2 MB） |
| `dist/SHA256SUMS.txt` | 上述产物的 SHA-256 校验值 |

Release 页面：<https://github.com/jiangood/GitHubGreen/releases>

### Windows

1. 解压 `GitHubGreen-2.7.0-windows-amd64.zip` 到任意可写目录（压缩包内文件直接位于根目录，解压后 `GitHubGreen-2.7.0.exe` 位于该目录）。
2. 双击 **`GitHubGreen-2.7.0.exe`** 打开主界面（不驻留托盘）。
3. 在左侧「一键加速」页点击主按钮 **一键加速**：自动优选线路并写入系统 Hosts（非管理员时会弹出 UAC 授权）。开启后主按钮变为 **停止加速**，次要按钮变为 **更新 Hosts**。
4. 停止加速：点击「停止加速」，仅移除 GitHubGreen 标记区块。
5. 退出：直接关闭窗口，或点击左侧「设置与更新」页的「退出程序」；已写入的 Hosts 标记区块保持原状。

> 未签名个人工具首次运行可能触发 SmartScreen 提示，确认来源后可选择「更多信息 → 仍要运行」。

### Android

1. 将 `GitHubGreen-2.7.0-android.apk` 传到手机，允许「安装未知来源应用」后安装（要求 Android 10 及以上，arm64/arm/x86 通用）。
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
- 自动升级首次安装时，Android 会要求允许 GitHubGreen「安装未知应用」：应用会自动跳转到授权页，打开开关后返回即可继续自动安装；更新包会校验 SHA-256，系统还会校验签名一致后才覆盖安装。

## 使用指南（Windows 界面）

Windows 端使用左侧导航（一键加速 / 设置与更新），右侧为可滚动卡片内容，底部状态栏显示操作反馈；界面为深绿色自绘主题，支持键盘 Tab 导航与可见焦点态：

1. **一键加速**：顶部卡片展示当前状态、主/次操作与三项指标（可用线路、Hosts 状态、最近测速）；下方「Hosts 详情与备份」卡片提供 Hosts 路径、复制路径、备份恢复与安全说明，「优选线路」卡片以列表展示域名、来源、IP、延迟与状态。
2. **设置与更新**：软件更新卡片展示版本状态、更新说明、下载地址与下载进度，支持「检查更新」「下载到当前目录」「打开下载页」；数据与程序卡片显示数据目录，并可打开目录或退出程序。

### 一键加速（Windows，Hosts 模式）

点击「一键加速」依次完成：线路优选 → 写入系统 Hosts。它**不启动本地代理、不修改 Git、不修改系统代理**。

- 写入系统 Hosts 时会通过 UAC 重新启动自身辅助模式（`--apply-hosts`）完成，仅替换 `# GitHubGreen Start` 到 `# GitHubGreen End` 之间的内容，外部记录逐字节保留，行尾风格与 UTF-8 BOM 保持一致。
- 每次写入、移除、恢复前都会自动备份到 `GitHubGreen-data/backups/`（保留最近 30 份）。卡片内出现「恢复备份」下拉框：选择任意备份点「恢复」，恢复前还会再备份当前文件。
- 点「移除」或「停止加速」只删除 GitHubGreen 标记区块。Hosts 方式会受系统 DNS 缓存、浏览器安全 DNS、VPN/代理软件影响；IP 过期后重新测速并点「更新 Hosts」即可。

### 更新与目录

- **检查更新**：通过 GitHub API 读取最新 Release；发现新版本时显示 Windows zip 下载地址，可点击「下载到当前目录」直接保存 zip 到 exe 所在目录，或点击「打开下载页」用默认浏览器打开。下载完成后由用户手动解压，并自行选择启动文件名带版本号的新 exe；程序不自动解压、不替换旧 exe、不重启。
- **数据目录**：显示程序旁 `GitHubGreen-data/` 路径，可一键在资源管理器中打开。
- **退出**：直接关闭窗口或点击「退出程序」按钮即可退出；程序不驻留系统托盘。

## 构建、测试与发布

### 目录结构

```text
windows/
├── Directory.Build.props                 # 版本号从根 VERSION 读取
├── src/
│   ├── GitHubGreen.Core/                 # 核心逻辑（net8.0;net48，扫描/Hosts/更新）
│   └── GitHubGreen.App/                  # WinForms 自绘主题客户端（net48，链接 Core 源码编译为单 exe）
└── tests/GitHubGreen.Core.Tests/         # xUnit 单元测试（net8.0;net48）
android/                                  # Kotlin + Android SDK 项目
scripts/
├── build.sh                              # Windows zip + Android APK + SHA256SUMS.txt
├── build-windows.sh                      # 发布 C# WinForms 单文件 exe 并打包 zip
├── build-android.sh                      # 构建并签名 Release APK
└── test.sh                               # Core 单元测试 + WinForms 编译
.github/workflows/
├── ci.yml                                # Windows 测试 + Ubuntu 发行包构建
└── release.yml                           # 标签/手动触发构建并发布 GitHub Release
docs/verification.md                      # 验证记录
VERSION                                   # 当前版本号（三端共享）
```

### 本地构建与测试

工具链均从 `PATH` 或环境变量获取，不依赖任何本机固定路径：

- `.NET 8 SDK`（仅作为编译 net48 WinForms 的构建工具，开发使用 `8.0.404`；目标机器无需安装）
- `zip`（或 `python3`）与 `sha256sum`
- Android APK 可选：JDK 17+、Android SDK（platform 36、build-tools 35+）与网络或已缓存 Gradle 依赖

```bash
./scripts/test.sh                                # Core 单元测试 + WinForms 编译
./scripts/build.sh                               # 构建 Windows zip + Android APK + 校验和
VERSION=2.7.0 ./scripts/build.sh                 # 临时覆盖版本号（构建前同步写入 VERSION）
SKIP_ANDROID=1 ./scripts/build.sh                # 只构建 Windows 包
DOTNET=/path/to/dotnet ANDROID_HOME=/path/to/sdk ./scripts/build.sh
```

- Windows 版本号由 `VERSION` 文件驱动：`scripts/build-windows.sh` 通过 `-p:Version=...` 注入 MSBuild，并在发布后把 exe 与 config 重命名为 `GitHubGreen-<版本>.exe` / `GitHubGreen-<版本>.exe.config`；`GitHubGreen.Core` 在运行时读取 `AssemblyInformationalVersion`（显示版本与更新比较均使用该值）。
- Android `versionName` 从根 `VERSION` 或 `-PversionName` 注入，`versionCode` 按 `major*10000 + minor*100 + patch` 计算（也可用环境变量 `VERSION_CODE` 覆盖）；运行时版本从已安装 APK 的 `versionName` 读取。

### CI 与 Release 工作流

- **`.github/workflows/ci.yml`**
  - `windows` 任务：`windows-latest` 上执行 `./scripts/test.sh`（真实 Windows 环境编译 WinForms，并分别运行 Core 的 `net8.0` 与 `net48` 单元测试），随后运行 `--ui-smoke` WinForms UI 冒烟测试（校验窗体/导航/控件边界并生成主界面与设置页截图），上传报告与截图 artifact。
  - `package` 任务：`ubuntu-latest` 上安装 Android SDK/Gradle 缓存，执行 `./scripts/build.sh` 生成 Windows zip、Android APK 与 `SHA256SUMS.txt`，校验校验和后上传产物。
- **`.github/workflows/release.yml`**
  - 推送 `v*` 标签触发，或 Actions → Release → Run workflow 手动填写版本号触发。
  - 工作流先把版本号写入 `VERSION`，再运行 `./scripts/test.sh` 与 `./scripts/build.sh`，验证 `sha256sum -c SHA256SUMS.txt`，最后用 `softprops/action-gh-release@v2` 与 `GITHUB_TOKEN` 创建 GitHub Release，上传 Windows zip、Android APK 与 `SHA256SUMS.txt`（不再产生任何 Linux 产物）。
  - Windows C# 客户端不依赖外部更新服务器，读取该 Release 的 zip 资产下载地址用于显示、直接下载到当前目录或打开浏览器；发布资产命名必须保持 `GitHubGreen-<版本>-windows-amd64.zip`（zip 根目录直接包含 `GitHubGreen-<版本>.exe`，解压后与旧版 exe 同级）与 `GitHubGreen-<版本>-android.apk`。
- **Android 签名密钥**：仓库内置演示密钥 `android/keystore/githubgreen.jks` + `keystore.properties`，零配置即可签名；CI 若配置 Secrets `ANDROID_KEYSTORE_BASE64`、`ANDROID_KEYSTORE_PASSWORD`、`ANDROID_KEYSTORE_ALIAS`、`ANDROID_KEY_PASSWORD`，会使用 Secrets 覆盖签名密钥与属性。
- Windows 可执行文件目前未做 Authenticode 代码签名；Release 发布使用仓库自带 `GITHUB_TOKEN`，不需要额外 PAT。

## 数据目录（Windows 绿色便携）

默认在程序所在目录创建 `GitHubGreen-data/`；不可写时回退 `%LOCALAPPDATA%\GitHubGreen`，也可用启动参数 `--data-dir DIR` 指定。

```text
GitHubGreen-data/
├── state.json                 # 最近测速结果与 Hosts 应用时间
├── hosts-pending.txt / hosts-elevate-status.json  # UAC 提权写入 Hosts 的临时文件
└── backups/hosts-*.bak        # Hosts 自动备份（最多 30 份）
```

Android 端：线路与镜像结果保存在应用私有 SharedPreferences（不跨应用可见）；下载文件通过 MediaStore 写入公共「下载/GitHubGreen」，无需存储权限。

## 工作原理

```text
Windows Hosts 加速（唯一模式）:
  优选测速（TLS + HTTPS 验证） → 写入系统 Hosts 标记区块 → 浏览器/系统应用直接解析到优选 IP
  停止加速 → 仅移除 # GitHubGreen Start/End 标记区块

Windows 更新:
  GitHub Release latest → 读取 Windows zip 下载地址
  → [下载到当前目录] 流式下载 zip 到 exe 所在目录（.part → 目标文件）
  → 或 [打开下载页] 默认浏览器打开
  → 根目录平铺 zip：用户在程序目录解压后新 exe 与旧 exe 同级，自行选择启动（不自动解压、不替换、不重启）

Android DNS-only VPN:
  系统 DNS 查询 ─→ TUN 10.111.222.2:53
    ├─ GitHub 域名 A 查询     → 直接返回优选 IP（TTL 30s）
    ├─ GitHub 域名 AAAA/HTTPS → 空 NOERROR（IPv4 优先，避免走 AAAA）
    └─ 其他域名               → 通过受保护的 UDP Socket 转发到当前网络 DNS/公共 DNS
  其他 TCP/UDP 流量不经过 VPN
```

1. **候选收集**：并发获取 GitHub520 快照、AliDNS/DNSPod/Cloudflare/Google DoH、本机 DNS 与已知 GitHub 节点；所有来源一视同仁，必须通过后续验证。
2. **TLS + HTTPS 双重验证**：先做 TCP + TLS 握手并校验证书与主机名；再对最快的若干候选发起真实 HTTPS 请求，淘汰「TLS 能握手但 HTTPS 被阻断/挂起」的 IP。若整个域名没有候选通过 HTTPS 探测但存在 TLS 可用候选，则标记为「仅 TLS」保留。
3. **备用 IP**：Windows 的结果会记录主 IP 与最多 8 个备用 IP 并随测速结果持久化；写入 Hosts 时使用通过验证的优选 IP。
4. **Android DNS-only VPN**：只添加 `addRoute("10.111.222.2", 32)`，普通流量不进入 TUN，因此不需要 tun2socks。应用通过 `addDisallowedApplication(packageName)` 让自身的上游 DNS 转发与下载请求绕过 VPN，并用 `protect(socket)` 发送上游查询。

## 安全边界与已知限制

- 本工具不提供远程代理服务器、VPN 节点或“翻墙”能力，只做本机线路优选、Hosts/DNS 调度与 Android 镜像下载管理；若网络完全禁止访问相关资源则无法绕过。
- Windows 加速只写入系统 Hosts 标记区块，不启动本地代理、不修改 Git 配置、不修改系统代理；写入需要管理员权限，通过自身 UAC 提权辅助进程完成，只改动 `# GitHubGreen Start/End` 标记区块。
- Hosts 加速受系统 DNS 缓存、浏览器安全 DNS（DoH）、VPN/代理软件影响；Android 必须关闭私人 DNS。
- 公共镜像可用性受第三方状态影响；Android 下载失败会自动回退直连，重试按钮可重新发起。
- Windows 更新包未签 Authenticode；客户端只从官方 GitHub Release 资产下载 zip 到当前目录（或打开浏览器），不会自动解压、替换程序或执行更新文件；用户下载后可对照 Release 附件 `SHA256SUMS.txt` 校验，再解压并自行选择启动带版本号的新 exe。
- Windows 客户端目标为 .NET Framework 4.8（仅支持 Windows 10 及以上，Windows 10 已内置 .NET Framework 4.8，无需兼容更旧系统）。单文件 `GitHubGreen-<版本>.exe` 约 200 KB，zip 约 120 KB，运行时没有第三方 DLL。
- 当前自动化验证覆盖 Core 的 `net8.0` 与 `net48` 单元测试（`net48` 在 GitHub Windows Runner 上执行）、跨平台 WinForms 编译与打包检查、Android 构建与模拟器验证；真实 Windows 桌面 UI 与 UAC 弹窗需在 Windows 上人工/CI 运行（见 `docs/verification.md`）。
