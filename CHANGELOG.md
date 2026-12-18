# 更新日志

## [2.8.1] - 2026-12-18

### Windows 安装版、开机启动开关与定时刷新
- Windows 端改为 NSIS 安装版：新增 `windows/installer/installer.nsi`，当前用户安装到 `%LOCALAPPDATA%\Programs\GitHubGreen`，创建开始菜单/桌面快捷方式与 `HKCU` 卸载项；固定安装为 `GitHubGreen.exe`，卸载时清理启动项、快捷方式与程序文件（保留 Hosts 标记区块与数据目录）。
- 发布产物恢复为 `dist/GitHubGreen-<版本>-windows-amd64-setup.exe` 与根目录平铺的 `dist/GitHubGreen-<版本>-windows-amd64.zip`（内含 setup exe 与说明文档）；GitHub Release 上传该 zip，CI/Release 在 Ubuntu 任务安装 NSIS；Windows 更新检查重新选择 `-windows-amd64.zip` 安装包并下载到数据目录 `updates/`，界面文案改为「下载更新包」，不自动解压或运行安装程序。
- 开机启动改为设置开关：单页「数据与程序」卡片新增自绘 `ToggleSwitch`（「开机自动启动」），**默认关闭**；开启时写入 `HKCU\Software\Microsoft\Windows\CurrentVersion\Run\GitHubGreen`，关闭或卸载时移除，状态持久化到 `state.json`；安装程序不再默认写入启动项并清理旧残留。
- 新增 Hosts 定时刷新：Hosts 加速开启且程序运行期间，每隔 30 分钟自动重新测速并更新 `# GitHubGreen Start/End` 标记区块；新增 Core `AutoRefreshHostsAsync` 与界面定时器，无可用线路时保留原区块并提示。
- 去掉 Hosts 历史备份恢复功能：移除单页 Hosts 卡片中的备份下拉框/恢复按钮、`BackupVm`、`HostsRestoreAsync` 与状态中的备份列表；自动备份文件仍保留用于人工兜底。
- 新增 `StartupService` 与 `AppCore_AutoStart_DefaultsOffAndPersists`、`AppCore_AutoRefresh_SkipsWhenHostsNotAccelerated` 测试；同步更新 README、使用说明、验证记录与版本号至 2.8.1。

## [2.8.0] - 2026-12-18

### 双端更新确认与 Windows 自动下载 exe
- Android 自动升级改为先弹窗询问：发现新版本时提示「立即升级 / 稍后」，用户同意后才自动下载并校验 APK，校验通过后自动调起系统安装器；若已有下载好的更新包也会先询问再安装。
- Windows 启动时及每 6 小时自动检查 GitHub Release，发现新版本先弹窗询问，用户同意后自动下载新版 exe 到当前 exe 同级目录并显示进度；仅接受 `.exe` 资产，拒绝 zip，下载后不自动替换运行中的旧程序。
- Windows Release 产物改为仅独立 `GitHubGreen-<版本>.exe`（不再生成/上传 zip），`scripts/build-windows.sh`、`scripts/build.sh`、CI/Release 工作流与测试同步更新。

### Windows 单页界面与优选线路修复
- 移除 Windows 侧栏/Tab 导航与独立设置页，合并为单页滚动卡片（一键加速、Hosts 详情与备份、优选线路、软件更新、数据与程序），窗口默认 900×740，内容区限制最大宽度并居中。
- 优选线路列表改为两行式行布局：第一行域名 + 状态徽章，第二行 IP 胶囊 + 延迟条/毫秒数；修复滚动时 GDI+ 变换导致 GDI 文本错位、IP 不显示与状态列异常的问题，并增大列表高度。
- Windows UI 冒烟测试改为校验单页布局，并注入示例线路渲染后生成线路截图供人工检查。
- 同步版本号至 2.8.0。

## [2.7.1] - 2026-12-18

### Android 移除镜像下载功能
- 移除 Android 端「镜像下载」「下载任务」「自定义镜像」界面与交互，仅保留 DNS 加速、线路测速与自动升级。
- 删除 `Downloads.kt` 及下载任务模型/状态，移除公共 GitHub 镜像探测与自定义镜像持久化；更新下载改为直接从 GitHub Release 获取，仍保留 SHA-256 校验与自动安装。
- 首页指标调整为「可用线路」「最快延迟」两项，新增与删除对应矢量资源；清理 `app.js`/WebView 移除后遗留的镜像下载代码。
- 同步版本号至 2.7.1。

## [2.7.0] - 2026-12-18

### Android 原生界面（移除 WebView）
- Android 端界面由 WebView 加载 `assets/www` 下的 HTML/CSS/JS 改为原生 Kotlin 框架视图与自绘控件（`NativeConsole.kt`、`NativeTheme.kt`、`NativeWidgets.kt`），移除全部 WebView 与 JS 桥接代码及前端静态资源。
- 新增矢量图标资源与原生圆角卡片、胶囊按钮/徽章、延迟条、不定进度条、自动换行标签、Toast、底部进度指示等绘制，保持深绿色单页滚动布局与原有全部功能（DNS 加速开关、测速、镜像转换/下载任务、自定义镜像、私人 DNS 提示、应用内更新）。
- 下载任务进度改为原地刷新（不随每次轮询重建视图），避免下载过程中列表闪烁与点击中断。

### Android 自动升级
- 应用启动与回到前台时自动检查更新（6 小时内节流）；发现新版本后自动在应用内下载 APK 并校验 SHA-256。
- 校验完成后自动调起系统安装界面，无需手动点击「下载更新」「立即安装」；缺少「安装未知应用」权限时自动跳转授权，返回后继续安装。
- 保留更新进度展示与「重试更新」「立即安装」手动兜底按钮，避免下载或校验失败时无法恢复。
- 同步版本号至 2.7.0。

## [2.6.2] - 2026-12-17

### Windows 高 DPI 与界面打磨
- 修复 `AutoScaleMode` 在 `BuildUi()` 之前设置、只缩放空窗体而子控件保持 96-DPI 尺寸的问题：将自动缩放移到界面构建完成后，150% DPI 下侧栏品牌/副标题截断、页头标题与副标题重叠、「更新 Hosts」按钮截断、底部版本与平台文字重叠均恢复正常。
- `Theme.Scale` 改为按系统 DPI 计算自绘缩放比例（`.NET Framework 4.8` 下 `Control.DeviceDpi` 恒为 96），使自绘圆角、图标、间距与字体缩放保持一致。
- 启动时按当前显示器工作区适配窗口尺寸，避免在小尺寸/低缩放副屏上窗口底部被截断；页面内容继续通过滚动宿主滚动。
- 深色标题栏（`DwmSetWindowAttribute`）与深绿色主题统一。
- 修复 `--ui-smoke` 将隐藏页面按钮误判为 offscreen 导致 `RESULT: FAIL` 的问题，仅检查可见按钮并按所在屏幕工作区判断；冒烟测试恢复 `RESULT: PASS`。
- 同步版本号至 2.6.2。

## [2.6.1] - 2026-12-17

### Windows 启动与布局修复
- 修复 `RoundedTextField` 构造函数在初始化子 `TextBox` 前设置高度、触发 `OnLayout` 导致 `NullReferenceException` 的问题（2.6.0 启动即崩溃、无界面显示）；调整初始化顺序并在布局中增加空值保护。
- 修复左侧边栏未设置 `Dock = DockStyle.Left` 导致只显示 100px 高并遮挡页头的问题；修复内容页 `StackPanel` 自动收缩宽度导致卡片只占左侧 352px 的问题，改由滚动宿主固定内容宽度。
- 将文本测量使用的 `int.MaxValue` 候选尺寸改为安全上限，避免极端 GDI 文本测量问题。
- 新增 Windows 真实 Runner 的 WinForms UI 冒烟测试（构造窗体、执行导航点击、检查控件边界与截图），并在 CI 中上传报告与主界面/设置页截图；本地与 CI 均验证通过。
- 同步版本号至 2.6.1。

## [2.6.0] - 2026-12-17

### Windows 界面重设计
- 重做 WinForms 客户端视觉与布局：采用与 Android 端一致的深绿色主题（新增 `Theme.cs` 与 `Controls.cs`），以左侧导航（一键加速 / 设置与更新）+ 右侧卡片内容区替代默认 TabControl/GroupBox，窗口调整为 940×720（最小 800×600）。
- 自绘圆角卡片、胶囊主/次按钮、状态徽章、指标块、深色下拉选择、带延迟条与状态徽章的优选线路列表、细滚动条与底部状态栏；按钮与列表提供悬停、按下、禁用与键盘焦点态，图标全部使用 GDI+ 矢量绘制。
- 更新卡片新增下载进度条与百分比/字节进度；保留原有 Hosts 写入/停止、备份恢复、测速、检查/下载更新与打开目录/退出等全部功能。
- 精简界面文案，移除顶部/卡片/状态栏/侧栏中重复的状态、版本、模式与操作说明，只保留每处必要信息。
- 同步更新 README、使用说明、验证记录与版本号至 2.6.0。

## [2.5.3] - 2026-12-17

### Windows 更新包平铺解压
- Windows 发布 zip 改为根目录平铺结构：不再套 `GitHubGreen-<版本>-windows-amd64/` 顶层文件夹，解压到程序所在目录后 `GitHubGreen-<版本>.exe` 直接与旧版本 exe 同级并存，方便用户自行选择启动新版本。
- 同步更新 README 与使用说明中的更新/解压步骤，并更新版本号至 2.5.3。

## [2.5.2] - 2026-12-17

### Windows 恢复默认字号
- 可继承默认字号的控件全部使用 WinForms 默认字体：窗体恢复 `SystemFonts.MessageBoxFont`，标题、状态标题、指标数值、主/次按钮、Hosts 状态等不再设置自定义字号，仅保留必要的加粗强调。
- 按默认字号微调说明文本与路径标签高度，避免换行文字被裁切；保留紧凑窗口、按钮与分组间距。
- 更新文档与版本号至 2.5.2。

## [2.5.1] - 2026-12-17

### Windows 字号与紧凑布局
- 整体下调 WinForms 字号：窗体基准字体改为 8.25pt，标题 14→11.5pt、主状态标题 15→11.5pt、指标数值 13→10pt、主按钮 11→9.5pt，其余副标题、说明、按钮、状态栏统一继承基础字号。
- 同步收紧布局：窗口 880×680 → 820×620、最小 700×520；缩小按钮高度/内边距、GroupBox 内边距、行间距、备份下拉框与优选线路列表高度，说明文本高度按新字号调整。
- 更新日志、验证记录与版本号同步至 2.5.1。

## [2.5.0] - 2026-12-17

### Windows 更新与版本化 exe
- Windows 更新新增「下载到当前目录」：检查更新后可在应用内把 `GitHubGreen-<版本>-windows-amd64.zip` 流式下载到当前 exe 所在目录（先写 `.part`，完成后落盘），下载进度/状态通过按钮与底部状态栏反馈，完成后显示保存路径；仍保留「打开下载页」按钮。下载后不自动解压、不替换 exe、不重启，由用户自行选择新版本启动。
- 构建产物 exe 文件名加入版本号：发布时把 `GitHubGreen.exe` 与 `.config` 重命名为 `GitHubGreen-<版本>.exe` / `GitHubGreen-<版本>.exe.config`；用户解压新版本后可与旧版本 exe 并存并自行选择启动哪个版本。
- 单实例锁与窗口激活事件按版本隔离，同一版本重复启动仍激活已有窗口，不同版本 exe 可同时运行。
- `UpdateInfo` 增加 `DownloadedPath` 用于界面展示当前已下载路径；更新文档、使用说明与测试（`UpdateService_DownloadsZipToCurrentDirectory` 覆盖直接下载到当前目录、进度回调、`.part` 清理与无可用更新报错）。
- 同步版本号至 2.5.0。

## [2.4.0] - 2026-12-17

### Windows 客户端迁移 WinForms
- Windows 界面由 WPF 全部迁移为 Windows Forms 默认控件：移除 `App.xaml`、`App.xaml.cs`、`MainWindow.xaml`、`MainWindow.xaml.cs`，新增 `Program.cs` 与 `MainForm.cs`，项目配置改为 `<UseWindowsForms>true</UseWindowsForms>` 并移除 WPF 引用。
- 保持 2 个标签页与一键操作逻辑：主按钮在「一键加速 / 停止加速」间切换，次要按钮在「仅测速 / 更新 Hosts」间切换；Hosts 详情与备份、优选线路使用默认 GroupBox、ComboBox 与 ListView 展示，更新/目录/退出入口保留，操作提示改为底部状态栏。
- 移除系统托盘：删除 `TrayController` 与 `NotifyIcon` 托盘图标及驻留逻辑，关闭窗口或点击「退出程序」即退出进程；保留单实例激活（再次运行 exe 会唤起已有窗口）和 Hosts 标记区块/UAC 提权写入。
- 更新构建与测试脚本中的 WinForms 说明，同步版本号至 2.4.0。

## [2.3.1] - 2026-12-17

### Windows 界面与操作
- 重新整理默认样式布局：标签页精简为「一键加速」与「设置与更新」两页，主页面以状态标题、说明、主/次按钮和三项摘要指标（可用线路、Hosts 状态、最近测速）为核心；Hosts 详情与备份、优选线路列表收进可折叠区域，降低首屏操作噪音。
- 操作精简为一键切换：主按钮按状态显示「一键加速」（线路优选并写入 Hosts）或「停止加速」（移除标记区块），次要按钮按状态显示「仅测速」或「更新 Hosts」（重新测速并写入）；移除重复的写入/移除按钮，路径复制与备份恢复留在 Hosts 折叠区。
- 复制路径按钮与 Hosts 备份恢复、更新检查/打开下载页、数据目录/退出入口保持可用，界面文案与当前状态一一对应。
- 同步版本号至 2.3.1。

## [2.3.0] - 2026-12-17

### Windows 简化
- Windows 客户端仅保留 Hosts 加速：移除本地 HTTP CONNECT 代理、PAC、Git 全局代理配置以及设置页中的代理端口/启动自动加速选项；「一键加速」改为线路优选 + 写入系统 Hosts，停止加速或托盘切换会移除标记区块，保留 Hosts 备份/恢复与 UAC 提权写入。
- 移除「镜像与下载」功能页及 Windows 端镜像检测、链接转换、内置下载器与自定义镜像设置；保留线路优选与 Hosts 管理。
- Windows 更新改为仅提供下载地址：检查 GitHub Release 后显示 Windows zip 下载链接并可打开默认浏览器，由用户手动下载、解压覆盖并重启；不再在应用内下载、校验、替换 exe 或调度重启。
- Windows 界面改为 WPF 默认控件与默认样式，移除自定义深绿色主题、模板与圆角壳；恢复备份下拉框使用默认 ComboBox 样式，文字清晰可读。
- 同步版本号至 2.3.0。

## [2.2.0] - 2026-12-17

### Android 应用内更新
- 修复启动时未实际触发版本检查的问题（`GGApp` 启动后调用 `checkForUpdate`）。
- 新增应用内更新完整链路：检查最新 Release（读取 `-android.apk` 与 `SHA256SUMS.txt`）→ 在应用内下载 APK（优先镜像/API，失败回退直连，显示进度/速度）→ SHA-256 校验 → 点击「立即安装」通过自定义只读 `ContentProvider` 暴露 APK 给系统安装器 → 覆盖升级并保留数据与设置。
- 新增 `REQUEST_INSTALL_PACKAGES` 权限与 `UpdateFileProvider`（`content://com.githubgreen.app.updateprovider/...`）；首次安装若无「安装未知应用」权限，会跳转系统设置并在返回后自动继续调起安装器。
- 更新提示支持状态机与进度条：`下载更新` → `下载中 xx%` → `校验中…` → `立即安装` / `重试更新`，失败时内联显示原因。
- Android 16 x86_64 模拟器端到端验证：从 2.1.0 测试包检测到 v2.1.1 → 应用内下载并校验 → 引导开启安装未知应用 → 系统「是否更新此应用」→ 升级到 v2.1.1，线路 12/12 与镜像 4/5 等数据保留。
- 同步版本号至 2.2.0。

## [2.1.1] - 2026-12-17

### 界面
- Windows 默认窗口收窄为 **980×680**（最小 880×580），不再默认占据大块屏幕；顶部栏与标签栏边距收紧，Hero 指标区改为 380px，标签页内容超出时在标签页内部滚动。
- 同步版本号至 2.1.1。

## [2.1.0] - 2026-12-17

### 界面
- Windows WPF 客户端从长单页改为 **4 个标签页**：**加速**、**优选线路**、**镜像与下载**、**设置与更新**；顶部状态栏与底部提示固定可见，保留深绿色主题、内联 Toast、无二级页面、无确认弹窗。
- 标签页采用自定义胶囊式 TabItem 样式（选中高亮/悬停反馈），线路列表独立整页展示，镜像解析与下载任务并排展示，设置/更新/目录/退出集中到独立标签页。
- Android 端保持原有单页滚动 WebView 界面；同步版本号至 2.1.0。

## [2.0.2] - 2026-12-17

### 优化
- **Windows 产物大幅瘦身**：Windows 客户端改为目标 `.NET Framework 4.8`（Windows 10/11 内置运行时），App 将 Core 源码链接编译为单个 `GitHubGreen.exe`（约 300 KB），发行 zip 由约 59 MB 降至约 **185 KB**，运行时无需额外安装 .NET 运行时或携带任何第三方 DLL。
- 移除 `System.Text.Json` 依赖，改用内置轻量 JSON 读写器（兼容原有 `state.json`/Git 备份等 camelCase 数据格式）；补充 JSON 往返与 GitHub Release 资产解析单元测试。
- 新增 `net48` 兼容层（TLS/HTTP/文件/进程/网络/时间 API 条件分支）；`GitHubGreen.Core` 与测试项目同时支持 `net8.0;net48`，Windows CI 会分别执行两套框架的单元测试，Linux 本地执行 `net8.0` 测试。
- 同步版本号至 2.0.2，并重新验证 Windows 单文件打包、Android APK 构建与 GitHub Release 自动更新链路。

## [2.0.1] - 2026-12-17

### 修复
- Windows 本地代理的 HTTPS 预检由 `SocketsHttpHandler` 改为直接 `TcpClient` + `SslStream` 发起 HTTP/1.1 校验，避免在真实网络下预检误判超时导致连接直接回退系统 DNS；保持证书/主机名校验、4.2 秒超时、失败 IP 冷却与备用 IP 切换逻辑不变。

## [2.0.0] - 2026-12-17

### 重构
- **Windows 客户端改用 C# / .NET 8 WPF 原生重写**：拆分为 `GitHubGreen.Core`（`net8.0` 核心库）与 `GitHubGreen.App`（`net8.0-windows` 单页 WPF + 系统托盘），不再使用 Go + 内嵌 WebView。
- Windows 继续提供单页界面（无标签页/二级页面/确认弹窗）、关闭窗口隐藏到托盘、单实例激活、扫描与 TLS+HTTPS 双重验证、本地 CONNECT 代理与 PAC、Git 配置备份/还原、Hosts 标记区块备份/UAC 提权/恢复、镜像健康检测与下载器、GitHub Release 自动更新（下载 zip + `SHA256SUMS.txt` 校验 + 替换运行中 exe）。
- **移除 Linux 桌面版与 Go 桌面实现**：删除 Go 源码/依赖/构建脚本、Linux 托盘与 Linux 产物，发布只包含 Windows 与 Android。
- 新增 `windows/tests/GitHubGreen.Core.Tests` xUnit 测试（40 项），覆盖 Hosts 区块/备份、镜像模板与链接转换、代理 PAC/CONNECT 隧道、下载器去重/重试/取消、GitHub Release 校验与自更新替换、AppCore 设置持久化与代理生命周期等。
- 构建解耦：新增 `scripts/build-windows.sh`，Windows 版本号通过 `VERSION` 文件经 MSBuild `-p:Version` 注入，所有路径由 `DOTNET`/`JAVA_HOME`/`ANDROID_HOME` 环境变量提供。
- 重写 GitHub Actions：`ci.yml` 在 `windows-latest` 上跑 C# 测试与 WPF 编译，在 `ubuntu-latest` 上打包 Windows zip + Android APK + 校验和；`release.yml` 仅发布 `GitHubGreen-<版本>-windows-amd64.zip`、`GitHubGreen-<版本>-android.apk`、`SHA256SUMS.txt`，保留 Android 演示签名密钥与 Secrets 覆盖机制。
- Android：运行时版本号改为读取已安装 APK 的 `versionName`（修复此前硬编码 1.0.0 导致自动更新比较不准确的问题）；同步版本到 2.0.0。

# 更新日志

## [1.2.0] - 2026-12-17

### 文档与发布
- 完善 GitHub Release 自动升级说明：桌面端按平台下载 Release 资产、使用发布附件 `SHA256SUMS.txt` 校验并替换程序；Android 端打开 Release 中的签名 APK 覆盖升级。
- 补充 GitHub Actions 工作流、签名密钥（仓库内置演示密钥 + GitHub Secrets 覆盖）、本地环境解耦与托管 Runner 实测记录。
- 同步版本号并重新构建 Windows / Linux / Android 三端发行产物。

## [1.1.0] - 2026-12-17

### 新增
- 桌面端与 Android 端接入 GitHub Release 自动升级检查与安装流程。
- 公开仓库 <https://github.com/jiangood/GitHubGreen> 与自动 Release 发布工作流。

### 修复
- CI：改用托管 Runner 预装 Android SDK，避免第三方 setup-android Action 安装失败。
- CI：为 MinGW windres 安装头文件并支持资源生成失败时回退。

## [1.0.0] - 2026-12-17

### 新增
- 单页控制台（无侧边栏、标签页与二级页面）：一键加速、本地智能代理、Git 自动加速、Hosts 管理、镜像解析与内置下载、下载任务、自定义镜像、退出。
- Windows Win32 托盘与 Linux D-Bus StatusNotifierItem 托盘，关闭浏览器后后台常驻。
- Android 原生应用：DNS-only VpnService（免 Root、其他流量不经过 VPN）、前台通知保活、线路测速、镜像下载与自定义镜像。
- GitHub Actions CI 与 Release 工作流：标签触发自动构建并发布 Linux/Windows/Android 产物及校验和。
