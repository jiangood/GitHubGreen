# GitHubGreen

> Windows 安装版 / Android 的 GitHub 访问加速工具 · **Windows 原生 C# 客户端（仅 Hosts 模式）+ Android 客户端**

GitHubGreen 把「线路优选、Hosts 管理」集中在一个界面里。Windows 客户端使用 **C# / .NET Framework 4.8 Windows Forms** 原生实现，采用深绿色自绘主题与**单页滚动卡片**（无侧栏/Tab 切换），以圆角卡片展示状态、指标、Hosts 与优选线路列表；不驻留托盘，关闭窗口即退出程序；加速只支持 **Hosts 模式**，不启动本地代理、不修改 Git 配置。Android 客户端使用 **Kotlin + DNS-only `VpnService`**，以前台通知保活，保持同设计语言的单页滚动布局。Windows 安装版按当前用户安装，开机自动启动为设置页开关（默认关闭），Hosts 开启后每隔 30 分钟自动刷新；两端更新都会先提示用户，同意后再自动下载安装包。所有桌面状态与备份保存在数据目录中。

<p>
  <img src="docs/screenshots/android.png" alt="GitHubGreen Android 端单页界面" width="330">
</p>

## 支持范围

| 平台 | 实现 | 产物 |
| --- | --- | --- |
| Windows 10+ x64 | C# / .NET Framework 4.8 Windows Forms 原生客户端（`GitHubGreen.Core` 核心库 + `GitHubGreen.App` 界面） | `GitHubGreen-<版本>-windows-amd64.zip`（含安装程序 `GitHubGreen-<版本>-windows-amd64-setup.exe`） |
| Android 10+ | Kotlin 原生应用 + 原生 View 单页界面 + `VpnService` | `GitHubGreen-<版本>-android.apk`（Release 签名） |

> 当前版本只发布 Windows 桌面端与 Android 端；不再提供 Linux 桌面版及 Linux 构建产物。

## 技术栈

- **Windows 客户端**：**C# + Windows Forms，目标框架 .NET Framework 4.8**（仅支持 Windows 10 及以上；Windows 10 已内置该运行时），核心逻辑位于 `GitHubGreen.Core`（同时支持 `net48`/`net8.0` 编译与测试），App 将 Core 源码链接编译为单个 `GitHubGreen.exe`（约 200 KB，NSIS 安装程序约 330 KB，发布 zip 约 300 KB），不使用任何第三方运行时 DLL，也无需额外安装 .NET 运行时。JSON 持久化与 GitHub API 解析使用内置的轻量 JSON 读写器；单实例按版本隔离（命名 Mutex + EventWaitHandle），同版本重复启动会激活已有窗口；界面使用自绘圆角卡片、胶囊按钮、矢量图标、深色下拉与自绘线路列表，不依赖系统主题控件、托盘、浏览器或 WebView 运行时。
- **Android 客户端**：**Kotlin + Android SDK 原生 View**（不使用 WebView、无第三方依赖）。加速采用 **DNS-only `VpnService`**（只把虚拟 DNS 地址 `10.111.222.2/32` 路由进 TUN，不转发其他流量），由**前台服务 + 常驻通知**保活；线路测速、DNS 转发与自动升级均在 Kotlin 中实现，界面由原生框架视图与自绘控件构建，保持与桌面端同一设计语言的单页滚动布局。
- **为什么这样选型？** Windows 端只需要 Hosts 写入与 UAC 提权、线路优选和简单更新提示，C# + .NET Framework 4.8 WinForms 可直接使用系统 API 与异步网络栈，且 Windows 10 及以上自带 4.8 运行时，产物很小；Android 端需要原生 `VpnService`、前台通知、DNS 报文处理与自动升级安装，因此使用原生 Kotlin。两端共享的是设计与功能边界，而不是强行共用一套壳。

## 功能特性

| 模块 | 说明 |
| --- | --- |
| 界面布局 | Windows 使用**无侧栏/Tab 的单页滚动卡片**：一键加速（状态与主/次操作、三项指标）、Hosts 详情、优选线路（两行式行布局，固定显示域名/状态、IP/延迟）、软件更新、数据与程序（含开机启动开关）；深绿色主题、自绘圆角卡片/胶囊按钮/矢量图标/细滚动条，默认窗口 900×740（最小 760×600）。Android 使用原生 Kotlin 视图保持单页滚动界面（圆角卡片、胶囊按钮、矢量图标、延迟条与状态徽章）。 |
| 线路优选 | GitHub520 快照 + AliDNS / DNSPod / Cloudflare / Google DoH + 本机 DNS + 已知节点；逐个进行 **TLS 握手（含证书/主机名校验）+ 真实 HTTPS GET** 验证；记录主 IP 与最多 8 个备用 IP；结果自动持久化。 |
| Hosts 加速（Windows，唯一加速模式） | 只替换 `# GitHubGreen Start/End` 区块，外部记录逐字节保留；修改前自动备份（保留最近 30 份），不再提供应用内历史备份恢复；写入系统 Hosts 时自动通过 UAC 重新启动自身提权，只在该辅助进程内改 hosts 并回传状态。 |
| 一键加速（Windows） | 单一主按钮按状态切换：「一键加速」（线路优选 → 写入系统 Hosts）/「停止加速」（移除标记区块）；次要按钮为「仅测速」或「更新 Hosts」。不启动本地代理、不修改 Git 配置、不修改系统代理、不安装证书。 |
| Windows 自动刷新 | Hosts 加速开启且程序运行期间，每隔 **30 分钟**自动重新测速并更新 Hosts 标记区块；若没有可用线路则保留现有区块并提示。 |
| Windows 安装与启动 | NSIS 安装程序为当前用户安装到 `%LOCALAPPDATA%\Programs\GitHubGreen`，创建开始菜单/桌面快捷方式与卸载项；「数据与程序」卡片提供「开机自动启动」开关（**默认关闭**），开启时写入 `HKCU\...\Run` 启动项，关闭开关或卸载时移除。 |
| Windows 关闭行为 | 不驻留系统托盘；关闭窗口或点击「退出程序」即退出进程，已写入的 Hosts 标记区块保持原状，可手动移除或再次打开程序停止加速。再次启动程序时会唤起已有实例窗口。 |
| Windows 更新 | 启动时及每 6 小时自动检查公开仓库 `jiangood/GitHubGreen` 的最新 GitHub Release；发现新版本后先弹窗询问，用户点击同意后自动下载新版 Windows 安装包 zip 到数据目录 `updates/` 并显示进度，解压后运行其中的 setup exe 覆盖升级；不自动解压或运行安装程序。同时保留手动「检查更新」「下载更新包」「打开下载页」。 |
| Android DNS 加速 | 免 Root。基于 `VpnService` 的 DNS-only 方案：GitHub 域名由本地返回优选 IP，其他域名转发到当前网络 DNS（并带公共 DNS 回退），**普通流量不经过 VPN**。A/AAAA/HTTPS 查询分别处理，IPv4 优先。 |
| Android 持久性 | VPN 服务运行在前台并显示常驻通知；按 Home 或返回键后服务与 DNS 加速继续运行，通知可随时回到控制台或停止。`START_STICKY` 提高被系统回收后的恢复概率。 |
| Android 其他功能 | 单页界面内完成线路测速与优选 IP 复制；检测「私人 DNS」并给出跳转关闭入口；**自动升级**（启动/回到前台自动检查 GitHub Release，发现新版本先弹窗询问，用户同意后自动在应用内下载 APK、显示进度并校验 SHA-256，校验通过后自动调起系统安装器覆盖升级；缺少安装权限时自动引导授权后继续；已下载就绪时也会先询问再安装）。不再提供镜像转换/镜像下载/下载任务/自定义镜像功能。 |
| 安装版（Windows） | 通过 `GitHubGreen-<版本>-windows-amd64-setup.exe` 安装到 `%LOCALAPPDATA%\Programs\GitHubGreen`，仅支持 Windows 10 及以上，依赖系统内置的 .NET Framework 4.8，无需额外安装运行时；安装后可在设置卡片通过开关启用开机自动启动（默认关闭）。默认数据目录为程序旁 `GitHubGreen-data/`，不可写时回退 `%LOCALAPPDATA%\GitHubGreen`。Android 使用系统标准安装流程。 |
| 本地安全 | Windows 加速只修改标明 `# GitHubGreen Start/End` 的 Hosts 区块，提权仅接受带严格校验的标记区块，修改前自动备份；Windows 更新只在用户同意后从官方 Release 资产下载安装包 zip 到数据目录，不自动解压、不运行安装程序、不执行任何更新文件。 |

## 更新方式（GitHub Release 产物）

- **Windows 端（自动检查 + 询问同意 + 下载安装包 zip）**：应用启动时及每 6 小时后台通过 GitHub API 读取 `jiangood/GitHubGreen` 的最新 Release；发现更高版本且存在 `GitHubGreen-<版本>-windows-amd64.zip` 资产时，弹窗询问用户是否下载。用户点击同意后，应用自动把 zip 流式下载到数据目录 `updates/`（先写入 `.part` 临时文件，完成后落盘），显示进度条与百分比；**不自动解压、不运行安装程序、不替换正在运行的旧程序**，用户解压后运行其中 `GitHubGreen-<版本>-windows-amd64-setup.exe` 即可覆盖安装并保留数据。更新卡片保留「检查更新」「下载更新包」「打开下载页」作为手动兜底。
- **Android 端（自动升级）**：应用启动时及回到前台（6 小时内节流）后台检查最新 Release；发现更高版本且存在 `-android.apk` 资产时先弹窗询问用户，点击「立即升级」后**自动在应用内下载**官方 APK（直接从 GitHub Release 下载），显示进度与速度；下载完成后用 Release 附件 `SHA256SUMS.txt` 校验 SHA-256，校验通过后**自动调起系统安装界面**完成覆盖升级（首次会引导允许「安装未知应用」，返回后自动继续安装；同签名密钥升级保留线路、设置与数据，无需跳转浏览器）。若启动时已有校验通过的更新包，也会先询问是否立即安装；下载/校验/安装失败时界面保留「重试更新」「立即安装」按钮作为手动兜底。
- 更新源固定为 GitHub Release 资产，不依赖任何额外的更新服务器或本地上传。

## 获取与运行

构建产物位于 `dist/`：

| 文件 | 说明 |
| --- | --- |
| `dist/GitHubGreen-2.8.1-windows-amd64.zip` | Windows 10+ x64 安装版发布包（根目录平铺 zip，含 `GitHubGreen-2.8.1-windows-amd64-setup.exe`） |
| `dist/GitHubGreen-2.8.1-windows-amd64-setup.exe` | Windows 安装程序（NSIS，当前用户安装、快捷方式、卸载项与开机启动开关） |
| `dist/GitHubGreen-2.8.1-android.apk` | Android 10+ APK（自签名 release 构建，约 2.3 MB） |
| `dist/SHA256SUMS.txt` | 上述产物的 SHA-256 校验值 |

Release 页面：<https://github.com/jiangood/GitHubGreen/releases>

### Windows

1. 解压 `GitHubGreen-2.8.1-windows-amd64.zip`，运行其中的 **`GitHubGreen-2.8.1-windows-amd64-setup.exe`**。
2. 按安装向导完成安装：默认安装到当前用户目录 `%LOCALAPPDATA%\Programs\GitHubGreen`（无需管理员权限），自动创建开始菜单与桌面快捷方式并注册卸载项；安装完成后可立即启动 **GitHubGreen**（打开单页滚动卡片、不驻留托盘）。
3. 点击主按钮 **一键加速**：自动优选线路并写入系统 Hosts（非管理员时会弹出 UAC 授权）。开启后主按钮变为 **停止加速**，次要按钮变为 **更新 Hosts**；程序运行期间每隔 30 分钟自动重新测速并更新 Hosts。
4. 停止加速：点击「停止加速」，仅移除 GitHubGreen 标记区块。
5. 退出：直接关闭窗口，或滚动到「数据与程序」卡片点击「退出程序」；已写入的 Hosts 标记区块保持原状。
6. 开机自动启动：「数据与程序」卡片的 **开机自动启动** 开关默认关闭，打开后登录 Windows 自动启动 GitHubGreen。
7. 卸载：从开始菜单「卸载 GitHubGreen」或 Windows 设置 → 应用卸载；卸载会移除开机启动项与快捷方式，不删除 Hosts 标记区块与数据目录。

> 未签名个人工具首次运行可能触发 SmartScreen 提示，确认来源后可选择「更多信息 → 仍要运行」。

### Android

1. 将 `GitHubGreen-2.8.1-android.apk` 传到手机，允许「安装未知来源应用」后安装（要求 Android 10 及以上，arm64/arm/x86 通用）。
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
- Android 端不提供 GitHub 链接解析、镜像下载、下载任务管理或自定义镜像功能，仅保留 DNS 加速、线路测速与自动升级。
- 该 APK 使用仓库内自签名密钥（`android/keystore/githubgreen.jks`，口令 `githubgreen`）签名，仅用于演示与个人使用，上架应用商店需替换为你自己的发布密钥。
- 自动升级首次安装时，Android 会要求允许 GitHubGreen「安装未知应用」：应用会自动跳转到授权页，打开开关后返回即可继续自动安装；更新包会校验 SHA-256，系统还会校验签名一致后才覆盖安装。

## 使用指南（Windows 界面）

Windows 端为**无侧栏/Tab 的单页滚动界面**，底部状态栏显示操作反馈与版本信息；界面为深绿色自绘主题，支持键盘 Tab 导航与可见焦点态：

1. **一键加速卡片**：展示当前状态、主/次操作与三项指标（可用线路、Hosts 状态、最近测速）。
2. **Hosts 详情卡片**：提供 Hosts 路径、复制路径与安全说明（不再提供应用内备份恢复）。
3. **优选线路卡片**：使用两行式行布局——第一行固定显示域名与状态徽章（可用 / 仅 TLS / 不可用），第二行固定显示优选 IP 标签、延迟条与延迟毫秒数；不可用域名显示失败原因，列表支持滚轮与键盘滚动。
4. **软件更新卡片**：显示版本状态、更新说明与下载进度，自动检查新版本并在用户同意后下载安装包 zip 到数据目录 `updates/`，同时保留「检查更新」「下载更新包」「打开下载页」。
5. **数据与程序卡片**：包含「开机自动启动」开关（默认关闭）、数据目录、打开目录与退出程序。

### 一键加速（Windows，Hosts 模式）

点击「一键加速」依次完成：线路优选 → 写入系统 Hosts。它**不启动本地代理、不修改 Git、不修改系统代理**。

- 写入系统 Hosts 时会通过 UAC 重新启动自身辅助模式（`--apply-hosts`）完成，仅替换 `# GitHubGreen Start` 到 `# GitHubGreen End` 之间的内容，外部记录逐字节保留，行尾风格与 UTF-8 BOM 保持一致。
- 每次写入、移除前都会自动备份到数据目录 `backups/`（保留最近 30 份）；应用内不提供历史备份恢复入口。
- Hosts 加速开启后，程序运行期间每隔 30 分钟自动重新测速并更新一次 Hosts 标记区块。
- 点「停止加速」只删除 GitHubGreen 标记区块。Hosts 方式会受系统 DNS 缓存、浏览器安全 DNS、VPN/代理软件影响；也可手动点「更新 Hosts」立即重新测速写入。

### 更新与目录

- **自动更新**：启动时及每 6 小时通过 GitHub API 读取最新 Release；发现新版本会先弹窗询问，同意后自动下载安装包 zip 到数据目录 `updates/` 并显示进度。用户解压后运行其中的 setup exe 即可覆盖安装；程序不自动解压、不运行安装程序、不重启。也可手动点击「检查更新」「下载更新包」或「打开下载页」。
- **开机启动**：默认关闭；在「数据与程序」卡片打开「开机自动启动」开关后写入 `HKCU\Software\Microsoft\Windows\CurrentVersion\Run`，登录 Windows 后自动启动 GitHubGreen，关闭开关即移除。
- **数据目录**：显示数据目录路径（安装目录可写时为程序旁 `GitHubGreen-data/`，否则为 `%LOCALAPPDATA%\GitHubGreen`），可一键在资源管理器中打开。
- **退出**：直接关闭窗口或点击「退出程序」按钮即可退出；程序不驻留系统托盘。

## 构建、测试与发布

### 目录结构

```text
windows/
├── Directory.Build.props                 # 版本号从根 VERSION 读取
├── src/
│   ├── GitHubGreen.Core/                 # 核心逻辑（net8.0;net48，扫描/Hosts/更新）
│   └── GitHubGreen.App/                  # WinForms 自绘主题客户端（net48，链接 Core 源码编译为单 exe）
├── installer/installer.nsi               # NSIS 安装脚本（当前用户安装、快捷方式、卸载项、开机启动）
└── tests/GitHubGreen.Core.Tests/         # xUnit 单元测试（net8.0;net48）
android/                                  # Kotlin + Android SDK 项目
scripts/
├── build.sh                              # Windows 安装版 zip + Android APK + SHA256SUMS.txt
├── build-windows.sh                      # 发布 WinForms exe，生成 NSIS 安装程序并打包 zip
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
- `NSIS 3`（`makensis`，生成 Windows 安装程序）
- `zip`（或 `python3`）与 `sha256sum`
- Android APK 可选：JDK 17+、Android SDK（platform 36、build-tools 35+）与网络或已缓存 Gradle 依赖

```bash
./scripts/test.sh                                # Core 单元测试 + WinForms 编译
./scripts/build.sh                               # 构建 Windows 安装版 zip + Android APK + 校验和
VERSION=2.8.1 ./scripts/build.sh                 # 临时覆盖版本号（构建前同步写入 VERSION）
SKIP_ANDROID=1 ./scripts/build.sh                # 只构建 Windows 安装版 zip
DOTNET=/path/to/dotnet ANDROID_HOME=/path/to/sdk ./scripts/build.sh
```

- Windows 版本号由 `VERSION` 文件驱动：`scripts/build-windows.sh` 通过 `-p:Version=...` 注入 MSBuild，发布后由 NSIS 生成 `dist/GitHubGreen-<版本>-windows-amd64-setup.exe`（安装为固定名 `GitHubGreen.exe`），再打包根目录平铺的 `dist/GitHubGreen-<版本>-windows-amd64.zip`；`GitHubGreen.Core` 在运行时读取 `AssemblyInformationalVersion`（显示版本与更新比较均使用该值）。
- Android `versionName` 从根 `VERSION` 或 `-PversionName` 注入，`versionCode` 按 `major*10000 + minor*100 + patch` 计算（也可用环境变量 `VERSION_CODE` 覆盖）；运行时版本从已安装 APK 的 `versionName` 读取。

### CI 与 Release 工作流

- **`.github/workflows/ci.yml`**
  - `windows` 任务：`windows-latest` 上执行 `./scripts/test.sh`（真实 Windows 环境编译 WinForms，并分别运行 Core 的 `net8.0` 与 `net48` 单元测试），随后运行 `--ui-smoke` WinForms UI 冒烟测试（校验单页布局、控件边界与优选线路 IP/状态渲染并生成主界面与线路页截图），上传报告与截图 artifact。
  - `package` 任务：`ubuntu-latest` 上安装 NSIS、Android SDK/Gradle 缓存，执行 `./scripts/build.sh` 生成 Windows 安装版 zip、Android APK 与 `SHA256SUMS.txt`，校验校验和后上传产物。
- **`.github/workflows/release.yml`**
  - 推送 `v*` 标签触发，或 Actions → Release → Run workflow 手动填写版本号触发。
  - 工作流先把版本号写入 `VERSION`，再运行 `./scripts/test.sh` 与 `./scripts/build.sh`，验证 `sha256sum -c SHA256SUMS.txt`，最后用 `softprops/action-gh-release@v2` 与 `GITHUB_TOKEN` 创建 GitHub Release，上传 Windows 安装版 zip、Android APK 与 `SHA256SUMS.txt`（不再产生任何 Linux 产物）。
  - Windows C# 客户端不依赖外部更新服务器，读取该 Release 的 zip 资产地址用于询问、自动下载到数据目录或打开浏览器；发布资产命名必须保持 `GitHubGreen-<版本>-windows-amd64.zip`（zip 根目录直接包含 `GitHubGreen-<版本>-windows-amd64-setup.exe` 与说明文档）与 `GitHubGreen-<版本>-android.apk`。
- **Android 签名密钥**：仓库内置演示密钥 `android/keystore/githubgreen.jks` + `keystore.properties`，零配置即可签名；CI 若配置 Secrets `ANDROID_KEYSTORE_BASE64`、`ANDROID_KEYSTORE_PASSWORD`、`ANDROID_KEYSTORE_ALIAS`、`ANDROID_KEY_PASSWORD`，会使用 Secrets 覆盖签名密钥与属性。
- Windows 可执行文件目前未做 Authenticode 代码签名；Release 发布使用仓库自带 `GITHUB_TOKEN`，不需要额外 PAT。

## 数据目录（Windows 安装版）

安装到 `%LOCALAPPDATA%\Programs\GitHubGreen` 后，默认在程序所在目录创建 `GitHubGreen-data/`；不可写时回退 `%LOCALAPPDATA%\GitHubGreen`，也可用启动参数 `--data-dir DIR` 指定。

```text
GitHubGreen-data/
├── state.json                 # 最近测速结果、Hosts 应用时间与开机启动开关状态
├── updates/                   # 应用内下载的更新 zip（解压后运行 setup exe）
├── hosts-pending.txt / hosts-elevate-status.json  # UAC 提权写入 Hosts 的临时文件
└── backups/hosts-*.bak        # Hosts 自动备份（最多 30 份，应用内不提供恢复入口）
```

Android 端：线路测速结果保存在应用私有 SharedPreferences（不跨应用可见）；更新包临时保存在应用私有更新目录，校验通过后交给系统安装器覆盖升级。

## 工作原理

```text
Windows Hosts 加速（唯一模式）:
  优选测速（TLS + HTTPS 验证） → 写入系统 Hosts 标记区块 → 浏览器/系统应用直接解析到优选 IP
  开启后每 30 分钟自动重新测速并刷新标记区块
  停止加速 → 仅移除 # GitHubGreen Start/End 标记区块

Windows 安装与启动:
  NSIS 安装到 %LOCALAPPDATA%\Programs\GitHubGreen → 快捷方式/卸载项
  → 「数据与程序」卡片「开机自动启动」开关（默认关闭）→ 开启时写入 HKCU Run 启动项 → 登录 Windows 自动启动

Windows 更新:
  启动/每 6 小时自动检查 GitHub Release latest → 发现新版弹窗询问
  → 用户同意后流式下载安装包 zip 到数据目录 updates/（.part → 目标文件）
  → 不自动解压、不运行安装程序、不重启
  → 用户解压后运行新版 setup exe 覆盖安装

Android 更新:
  启动/回到前台自动检查 GitHub Release latest → 发现新版弹窗询问
  → 用户同意后应用内下载 APK → SHA-256 校验 → 自动调起系统安装器（用户确认安装）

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
4. **Android DNS-only VPN**：只添加 `addRoute("10.111.222.2", 32)`，普通流量不进入 TUN，因此不需要 tun2socks。应用通过 `addDisallowedApplication(packageName)` 让自身的上游 DNS 转发与更新下载请求绕过 VPN，并用 `protect(socket)` 发送上游查询。

## 安全边界与已知限制

- 本工具不提供远程代理服务器、VPN 节点或“翻墙”能力，只做本机线路优选与 Hosts/DNS 调度；若网络完全禁止访问相关资源则无法绕过。
- Windows 加速只写入系统 Hosts 标记区块，不启动本地代理、不修改 Git 配置、不修改系统代理；写入需要管理员权限，通过自身 UAC 提权辅助进程完成，只改动 `# GitHubGreen Start/End` 标记区块。
- Hosts 加速受系统 DNS 缓存、浏览器安全 DNS（DoH）、VPN/代理软件影响；Android 必须关闭私人 DNS。
- Windows 安装程序与更新包未签 Authenticode；客户端只在用户同意后从官方 GitHub Release 资产下载 zip 到数据目录（或打开浏览器），不会自动解压、运行安装程序或执行更新文件；用户下载后可对照 Release 附件 `SHA256SUMS.txt` 校验，再解压并运行新版 setup exe。
- Windows 客户端目标为 .NET Framework 4.8（仅支持 Windows 10 及以上，Windows 10 已内置 .NET Framework 4.8，无需兼容更旧系统）。安装后主程序 `GitHubGreen.exe` 约 200 KB，NSIS 安装程序约 330 KB，发布 zip 约 300 KB，运行时没有第三方 DLL。
- 当前自动化验证覆盖 Core 的 `net8.0` 与 `net48` 单元测试（`net48` 在 GitHub Windows Runner 上执行）、跨平台 WinForms 编译与打包检查、Android 构建与模拟器验证；真实 Windows 桌面 UI 与 UAC 弹窗需在 Windows 上人工/CI 运行（见 `docs/verification.md`）。
