# 验证记录（2.8.1）

## Windows 安装版、开机启动开关、30 分钟刷新与移除恢复（2.8.1）

- **安装版**：新增 `windows/installer/installer.nsi`（NSIS 3 Unicode，MUI2 中英文），当前用户安装到 `%LOCALAPPDATA%\Programs\GitHubGreen`，安装为固定名 `GitHubGreen.exe`，创建开始菜单/桌面快捷方式与 `HKCU` 卸载项；卸载时停止运行实例并清理启动项、快捷方式、注册表项与安装文件（保留数据目录）。安装程序不再默认写入启动项，并清理旧版本残留。
- **开机启动开关**：单页「数据与程序」卡片新增自绘 `ToggleSwitch`（「开机自动启动」，默认关闭）；Core 新增 `StartupService`（`Microsoft.Win32.Registry` 读写 `HKCU\Software\Microsoft\Windows\CurrentVersion\Run\GitHubGreen`）与持久化 `AutoStart` 字段（默认 `false`），通过 `AppCore.SetAutoStart` 切换，启动时按持久化设置同步。
- **30 分钟刷新**：`MainForm` 在 `Load` 时启动 30 分钟定时器，仅在 Hosts 加速开启时调用 `AppCore.AutoRefreshHostsAsync()` 重新测速并更新 Hosts 标记区块，无可用线路则保留现有区块并提示；手动操作与自动刷新通过 Core 的 `_scanning/_accelerating` 互斥。
- **去掉恢复功能**：移除单页 Hosts 卡片里的备份下拉框、恢复按钮、`BackupVm` 与 `BtnHostsRestore_Click`，移除 `AppCore.HostsRestoreAsync` 和 `HostsInfo.Backups`；自动备份、数量裁剪与 Core 辅助方法保留，界面与文档不再提供应用内恢复入口。
- **发布 zip 与更新**：`scripts/build-windows.sh` 先发布 WinForms 程序，再调用 `makensis` 生成 `dist/GitHubGreen-2.8.1-windows-amd64-setup.exe`，最后打包根目录平铺的 `dist/GitHubGreen-2.8.1-windows-amd64.zip`（含 setup exe、`README.md`、`LICENSE`、`VERSION`、`使用说明.txt`，无嵌套目录）；`UpdateService.PickWindowsAsset` 选择 `-windows-amd64.zip`，`DownloadAsync` 仅接受 zip 并下载到数据目录 `updates/`；CI `package` 与 Release 工作流在 Ubuntu Runner 安装 `nsis`。
- **验证**：`./scripts/test.sh` 通过（`net8.0` 18 项测试，含新增 `AppCore_AutoRefresh_SkipsWhenHostsNotAccelerated`、`AppCore_AutoStart_DefaultsOffAndPersists` 与 30 分钟常量断言；WinForms `net48` 单页编译 0 警告 0 错误）；`SKIP_ANDROID=1 ./scripts/build.sh` 成功生成 NSIS 安装程序与发布 zip，`unzip -l` 确认根目录平铺且包含 setup exe，`SHA256SUMS.txt` 校验通过。
- **未在本容器执行**：真实 Windows 下的 NSIS 安装/卸载界面、开始菜单与桌面快捷方式、开机启动开关与注册表 Run 项、登录后自动启动、30 分钟实际等待后的 Hosts 自动刷新（含 UAC 授权提示）需在 Windows 实机确认。


## 双端更新确认、Windows exe 自动下载与单页 UI（2.8.0）

- **更新交互**：Android `Update.kt` 不再在检查完成后静默自动下载；`NativeConsole` 在 `available` 状态弹窗询问，用户同意后才调用 `Engine.startUpdateDownload()` 并在 `ready` 状态自动调起安装器；启动时存在已下载更新包也会先询问再安装。Windows `MainForm` 在 `OnShown` 自动检查并每 6 小时定时检查，发现新版本弹窗询问，同意后自动下载并显示进度。
- **Windows 仅下载 exe**：`UpdateService.PickWindowsAsset` 只选择 `GitHubGreen-*.exe` 资产；`DownloadAsync` 拒绝非 `.exe` 文件名；`scripts/build-windows.sh` 只输出 `dist/GitHubGreen-<版本>.exe`，`build.sh`、`ci.yml`、`release.yml` 同步改为 exe 产物与校验和，不再生成/上传 zip。
- **Windows 单页 UI**：移除侧栏导航、设置页与页面切换，所有卡片合并到单页 `ScrollHost`，内容最大宽度 780 并居中；状态栏显示版本与平台信息。
- **优选线路修复**：重写 `RouteListView` 为两行式行布局（域名+状态徽章 / IP 胶囊+延迟条），移除会干扰 `TextRenderer` 的 GDI+ `TranslateTransform`，改为行坐标直接偏移；IP 与状态在大 DPI 和滚动场景下固定显示。UI 冒烟测试注入示例线路并输出 `form-routes.png` 截图。
- **验证**：Android Kotlin 全量源文件对照 Android API 36 `android.jar` 编译通过（退出码 0）；Windows Core 单元测试与 WinForms 编译/UI 冒烟测试、Android APK 构建由 GitHub Actions 工作流执行验证。

## Android 移除镜像下载（2.7.1）

- 移除 Android 端镜像下载相关界面与后端：删除 `Downloads.kt`（链接解析、镜像选择、MediaStore 下载与下载任务管理）、`Mirror`/`DownloadTask` 模型、`Scanner.kt` 的内置镜像探测与镜像模板校验、`Engine.kt` 的镜像/自定义镜像/下载任务状态与持久化字段。
- `NativeConsole.kt` 删除「镜像下载」「下载任务」「自定义镜像」卡片及转换/下载/设置逻辑，首页指标收敛为「可用线路」「最快延迟」；`NativeWidgets.kt` 移除不再使用的 `FlowLayout`，删除无引用的 `ic_folder`/`ic_rotate`/`ic_trash` 图标资源。
- 自动升级保留：`Update.kt` 改为直接从 GitHub Release 下载 APK，仍使用 `SHA256SUMS.txt` 校验并自动调起系统安装器；`Update.kt` 内置文件名清洗逻辑，不再依赖 `Downloads.kt`。
- 验证：使用 Kotlin 编译器对全部 Android Kotlin 源文件（含资源 `R` 桩）对照 Android API 36 `android.jar` 编译通过（退出码 0）；Gradle Release 工作流构建 APK 通过。

## Android 原生界面（2.7.0）

- 将 Android 端界面由 WebView（`assets/www` 的 HTML/CSS/JS）改为原生 Kotlin 视图：新增 `NativeConsole.kt`（单页控制台与状态渲染）、`NativeTheme.kt`（主题色/圆角/文字/按钮辅助）、`NativeWidgets.kt`（品牌 Logo、状态圆点、进度条与 FlowLayout 自绘控件）及 13 个矢量图标；删除全部 WebView、JS 桥接与前端静态资源，`MainActivity` 直接构造原生界面并保留 VPN 授权、安装权限与更新安装流程。
- 保持原功能与交互：DNS 加速开关、测速、优选线路列表与 IP 复制、GitHub 链接转换/镜像选择/复制/下载、镜像状态胶囊、下载任务（原地进度刷新、取消/重试/打开/移除）、自定义镜像保存、私人 DNS 提示、Toast 与底部提示、输入链接本地持久化。
- **Android 自动升级**：`GGApp` 启动检查与 `MainActivity.onResume` 节流检查（6 小时）发现新版本后，`Update.kt` 自动启动应用内下载并校验 SHA-256；`NativeConsole` 轮询到 `ready` 状态后自动调用 `MainActivity.maybeAutoInstallUpdate` 调起系统安装器，缺少未知来源安装权限时自动跳转授权页并在返回后继续安装；每版本每次进程仅自动触发一次，避免取消安装后循环弹窗，同时保留手动重试/立即安装按钮。
- 验证：使用 Kotlin 编译器对全部 Android Kotlin 源文件（含资源 `R` 桩）对照 Android API 36 `android.jar` 编译通过（退出码 0）；新增矢量图标 XML 均通过 XML 解析检查。当前容器未安装完整 Android SDK/Gradle 缓存，未在本机执行完整 APK 打包。

环境：Windows 实机（主屏 2160×1440 @150%，副屏 1600×900 @100%），.NET SDK `8.0.428`（本地临时安装），Windows Forms / .NET Framework 4.8。真实桌面会话中运行 WinForms 客户端与 `--ui-smoke` 冒烟测试并截图检查；本地构建与打包流程保持不变。

## 0. Windows 高 DPI 与布局打磨（2.6.2）

- **根因**：`MainForm` 在 `BuildUi()` 之前设置 `AutoScaleMode.Dpi`，WinForms 仅缩放空窗体，之后创建的控件仍保持 96-DPI 尺寸；同时 `.NET Framework 4.8` 下 `Control.DeviceDpi` 恒为 96，`Theme.Scale` 未按系统 DPI 缩放。150% DPI 下出现侧栏品牌截断、页头标题/副标题重叠、「更新 Hosts」按钮截断、页脚版本与平台文字重叠。
- **修复**：将 `AutoScaleDimensions = 96` 与 `AutoScaleMode = AutoScaleMode.Dpi` 移到 `BuildUi()` 之后，统一缩放全部控件尺寸/边距/内边距；`Theme.Scale` 改用 `GetDpiForSystem()`，保持自绘圆角/图标/间距与字体一致。
- **窗口适配**：`OnShown` 中按当前显示器工作区收缩窗口并同步调整 `MinimumSize`，在 1600×900 副屏上窗口完整可见，主内容继续通过 `ScrollHost` 滚动。
- **标题栏**：`OnHandleCreated` 调用 `DwmSetWindowAttribute` 启用深色标题栏，与深绿色主题统一。
- **冒烟测试修复**：`RunUiSmokeChecks` 只检查可见按钮，并使用按钮所在屏幕工作区判断是否可见；`--ui-smoke` 运行 `RESULT: PASS`（ExitCode 0）。
- **验证**：`dotnet build windows/src/GitHubGreen.App/GitHubGreen.App.csproj -c Release` 0 警告 0 错误；Core 测试 `net8.0` 16/16、`net48` 16/16 通过；实机 150% 主屏与 100% 副屏截图确认布局/文字正常、深色标题栏生效。
- **已知限制**：`.NET Framework 4.8` WinForms 按系统 DPI 缩放；窗口跨不同 DPI 显示器拖动时不会按目标显示器重新缩放布局（启动时已适配当前工作区）。

## 1. Windows 启动与布局修复（2.6.1）

- **启动崩溃根因**：2.6.0 中 `RoundedTextField` 构造函数先设置 `Height = 34`，触发 `OnLayout` 时子 `TextBox` 尚未初始化，抛出 `NullReferenceException`；异常发生在 `MainForm` 构造阶段，导致程序无窗口/界面无反应。
- **修复**：`RoundedTextField` 先创建并添加 `Box`，最后设置 `Height`，`OnLayout` 增加空值保护；文本测量 `Size(int.MaxValue, int.MaxValue)` 统一替换为安全上限 `Size(4096, 1024)`。
- **布局修复**：为侧边栏补上 `Dock = DockStyle.Left`（此前默认 208×100，遮挡页头）；`ScrollHost` 为页面内容设置固定 `MinimumSize/MaximumSize` 宽度，修复自动收缩导致卡片仅占左侧 352px 的问题。
- **真实 Windows UI 冒烟测试**：新增 `--ui-smoke` 模式与 `RunUiSmokeChecks`，在 `windows-latest` 真实桌面会话中构造 `MainForm`、等待 Load/Shown、检查控件可见/可点击边界、通过 `PerformClick` 切换两个页面，并用 `DrawToBitmap` 输出主界面与设置页截图；CI 上传 `report.txt`、`form.png`、`form-settings.png`。修复后冒烟测试 `RESULT: PASS`，主界面卡片宽度 672px、侧边栏高度 681px、11 个按钮均可见且边界有效、两个页面切换成功；人工查看截图确认深绿色主题卡片/指标/按钮/下拉/侧边栏/页头/状态栏渲染正常。
- **本地测试**：`./scripts/test.sh` 通过（`net8.0` 16 项测试 + `net48` WinForms 编译 0 警告 0 错误 + Android JS 语法检查）；分支 CI 的 Windows UI 冒烟测试与 Ubuntu 打包任务均通过。
- **Windows 打包**：`SKIP_ANDROID=1 ./scripts/build.sh` 生成 `dist/GitHubGreen-2.6.1-windows-amd64/GitHubGreen-2.6.1.exe`（209,408 bytes）与 `dist/GitHubGreen-2.6.1-windows-amd64.zip`（127,149 bytes，SHA-256 `97e3b5258216c9ba92df90e5257a4c17e7203592157556fd0893204914771a32`）；zip 根目录平铺。
- **未在本容器执行**：本机无法直接运行 WinForms；真实渲染由 Windows Runner 冒烟截图验证，UAC 提权写入仍需在真实 Windows 桌面人工确认。

## 1. Windows 界面重设计（2.6.0）

- **设计方向**：依据 `ui-ux-pro-max` 的桌面工具指引（清晰层级、键盘可达、可见焦点、状态卡片、减少噪音），沿用 Android 端深绿色视觉语言（`#06100C` 背景、`#34D399` 强调色），以左侧导航 + 右侧卡片替代 WinForms 默认 `TabControl`/`GroupBox`。
- **自绘控件**：新增 `Theme.cs` 与 `Controls.cs`：圆角/渐变卡片 `CardPanel`、自定义滚动宿主 `ScrollHost`、主/次/幽灵/危险按钮 `PillButton`、侧边栏导航 `NavButton`、状态徽章 `PillBadge`、指标块 `MetricTile`、自动换行标签 `WrappedLabel`、深色下拉 `ThemedDropDown`、带延迟条与状态徽章的线路列表 `RouteListView`、进度条 `SlimProgress`、状态栏 `StatusBar`、页头 `PageHeader` 与侧边栏；图标全部用 GDI+ 矢量绘制，不引入第三方 DLL。
- **交互与可访问性**：按钮/导航/下拉/列表支持悬停、按下、禁用与键盘焦点虚线框；Tab 顺序覆盖导航、主操作、复制路径、备份选择/恢复、线路列表（方向键/PageUp/PageDown/Home/End 滚动）与设置页按钮；下拉支持 Space/Enter/方向键；状态徽章不只依赖颜色（同时显示文字与圆点）。
- **文案精简**：页头、卡片、指标、侧边栏与状态栏去掉重复的状态/版本/模式/操作说明，安全边界说明只保留在 Hosts 卡片，退出说明只保留在底部状态栏，设计语言说明集中在页头/卡片标题；更新下载增加进度条与百分比/字节进度。
- **布局适配**：默认窗口 940×720、最小 800×600；文本使用 `Microsoft YaHei UI`（回退 `Segoe UI`），路径/延迟使用 `Consolas`（回退 `Cascadia Mono`），自定义绘制按 `DeviceDpi` 缩放；长内容在右侧内容区用自绘细滚动条滚动。
- **本地测试**：`./scripts/test.sh` 通过（`net8.0` 16 项测试 + `net48` WinForms 编译 0 警告 0 错误 + Android JS 语法检查）。
- **Windows 打包**：`SKIP_ANDROID=1 ./scripts/build.sh` 生成 `dist/GitHubGreen-2.6.0-windows-amd64/GitHubGreen-2.6.0.exe`（202,752 bytes）与 `dist/GitHubGreen-2.6.0-windows-amd64.zip`（124,302 bytes，SHA-256 `6ca87168e0bfebdb4e527e7de79551e633146b4fed1491b159517fe1b7136404`），zip 根目录平铺；`使用说明.txt` 已同步左侧导航与深绿色自绘主题说明。
- **未在本容器执行**：真实 Windows 下字体渲染、自绘控件视觉、DPI 缩放、下拉菜单与 UAC 写入交互需在 Windows 上人工确认（当前仅完成跨平台编译、单元测试与打包检查）。

## 1. Windows 更新包根目录平铺（2.5.3）

- **zip 结构**：`scripts/build-windows.sh` 直接以发布目录 `OUT` 为根打包（`zip -qr ... *`，Python 分支使用相对 `OUT` 的路径），不再包含 `GitHubGreen-<版本>-windows-amd64/` 顶层文件夹；zip 根目录直接为 `GitHubGreen-2.5.3.exe`、`GitHubGreen-2.5.3.exe.config`、`README.md`、`LICENSE`、`VERSION`、`使用说明.txt`。
- **同级并存**：用户将 zip 解压到程序所在目录时，新版本 `GitHubGreen-2.5.3.exe` 直接落在旧版本 exe 同级目录，可自行选择启动哪个版本；不自动解压、不替换旧 exe、不重启。
- **本地测试**：`./scripts/test.sh` 通过（`net8.0` 16 项测试 + `net48` WinForms 编译 + Android JS 语法检查）。
- **Windows 打包**：`SKIP_ANDROID=1 ./scripts/build.sh` 生成 `dist/GitHubGreen-2.5.3-windows-amd64.zip`（约 105 KB，SHA-256 `6aee3068ade3a6912dc4db9dbdce4488f499329266e7c245c9d1c305c3627a7b`）；`unzip -l` 已确认根目录平铺、无嵌套文件夹。

## 1. Windows 恢复默认字号（2.5.2）

- **默认字号**：窗体使用 `SystemFonts.MessageBoxFont`；标题、主/次状态、指标数值、主/次按钮、Hosts 状态等不再显式设置字号，统一继承 WinForms 默认字体，仅保留必要 `FontStyle.Bold` 强调。
- **布局适配**：说明文字、Hosts 元信息、路径标签和更新文本高度按默认字号微调，保留 820×620 窗口与紧凑间距。
- **本地测试**：`./scripts/test.sh` 通过（`net8.0` 16 项测试 + `net48` WinForms 编译 + Android JS 语法检查）。
- **Windows 打包**：`SKIP_ANDROID=1 ./scripts/build.sh` 生成 `dist/GitHubGreen-2.5.2-windows-amd64/GitHubGreen-2.5.2.exe`（162,816 bytes）与 `dist/GitHubGreen-2.5.2-windows-amd64.zip`（107,574 bytes，SHA-256 `bf972b65ed4f8e24d2245cd296f08264ab9d7ca76acb7920529e328c441732cf`）。
- **未在本容器执行**：真实 Windows 下默认字体的实际渲染与 DPI 缩放需在 Windows 上人工确认。

## 1. Windows 字号缩小与整体紧凑化（2.5.1）

- **字号调整**：WinForms 窗体基准字体由 9pt 下调为 8.25pt；标题 14→11.5pt、主状态标题 15→11.5pt、指标数值 13→10pt、主按钮 11→9.5pt，按钮/副标题/说明/状态栏继承基础字号。
- **紧凑布局**：默认窗口 880×680 → 820×620、最小 740×560 → 700×520；GroupBox 内边距、按钮最小高度与内边距、行间距、恢复备份下拉宽度、优选线路列表高度及说明标签高度按新字号收紧。
- **本地测试**：`./scripts/test.sh` 通过（`net8.0` 16 项测试 + `net48` WinForms 编译 + Android JS 语法检查）。
- **Windows 打包**：`SKIP_ANDROID=1 ./scripts/build.sh` 生成 `dist/GitHubGreen-2.5.1-windows-amd64/GitHubGreen-2.5.1.exe`（约 160 KB）与 `dist/GitHubGreen-2.5.1-windows-amd64.zip`（约 106 KB，SHA-256 `82e8d8de151c1f089ed80bb69835e68096c16488e99391bab22c28d634804ca1`）。
- **未在本容器执行**：真实 Windows 下不同 DPI 缩放的字体与控件观感需在 Windows 上人工确认。

## 1. Windows 更新直接下载与版本化 exe（2.5.0）

- **直接下载到当前目录**：`UpdateService.DownloadAsync` 使用 `NetUtil.CreateFor(null, ...)` 从 Release 资产 URL 流式读取 zip 到当前 exe 所在目录（先写 `<name>.part`，完成后 `Compat.MoveReplace` 落盘，失败清理 `.part`），支持进度回调并校验 HTTP 200；`UpdateInfo.DownloadedPath` 记录已下载路径并在界面显示；不自动解压、替换或重启。
- **更新界面**：WinForms「设置与更新」组在存在可用更新时同时显示「下载到当前目录」与「打开下载页」按钮，下载中按钮显示「正在下载…」并禁用重复操作，完成状态栏提示保存路径。
- **版本化 exe**：`scripts/build-windows.sh` 发布后把 `GitHubGreen.exe` 与 `GitHubGreen.exe.config` 重命名为 `GitHubGreen-<版本>.exe` / `GitHubGreen-<版本>.exe.config`；`scripts/build.sh` 产物列表同步；zip 内为版本化 exe，解压后可与旧版本并存由用户自行选择启动。
- **单实例按版本隔离**：`Program.cs` 的 Mutex 与激活事件名附加 `AppInfo.Version`，同版本重复启动仍唤起已有窗口，不同版本 exe 可同时运行。
- **本地测试**：`./scripts/test.sh` 通过（`net8.0` 16 项测试，新增 `UpdateService_DownloadsZipToCurrentDirectory` 覆盖下载目录、字节内容、进度回调、`.part` 清理与无可用更新报错；`net48` WinForms 编译 + Android JS 语法检查）。
- **Windows 打包**：`SKIP_ANDROID=1 ./scripts/build.sh` 生成 `dist/GitHubGreen-2.5.0-windows-amd64/GitHubGreen-2.5.0.exe`（162,816 bytes）与 `dist/GitHubGreen-2.5.0-windows-amd64.zip`（约 106 KB，SHA-256 `0d767ec68b6a904bab468cf4d7619edae69ba663149a2fab97d142d3ae060430`）；zip 内包含 `GitHubGreen-2.5.0.exe` 与 `GitHubGreen-2.5.0.exe.config`。
- **未在本容器执行**：真实 Windows WinForms 界面点击、直接下载保存目录与 UAC Hosts 写入需在 Windows 上人工验证；本机已通过 Core 单元测试、WinForms 跨平台编译和打包检查。

## 1. Windows 客户端迁移 WinForms 并移除托盘（2.4.0）

- **技术栈迁移**：删除 WPF 的 `App.xaml`/`App.xaml.cs`/`MainWindow.xaml`/`MainWindow.xaml.cs` 与 `TrayController.cs`，新增 `Program.cs` 与 `MainForm.cs`；`GitHubGreen.App.csproj` 改为 `UseWindowsForms=true` + `StartupObject=GitHubGreen.App.Program`，保留 Core 源码链接、单文件发布与 `--apply-hosts` UAC 辅助模式。
- **界面与交互**：MainForm 使用 WinForms 默认控件（TabControl、GroupBox、Label、Button、TextBox、ComboBox、ListView、StatusStrip），保持「一键加速 / 设置与更新」两页与主按钮一键切换逻辑；Hosts 详情/备份与优选线路在「一键加速」页内分组展示，恢复备份 ComboBox 使用 `DropDownList`；提示改用底部状态栏。
- **移除托盘**：不再创建 `NotifyIcon`/托盘菜单，关闭窗口或「退出程序」直接结束进程；保留单实例 Mutex + EventWaitHandle 激活已有窗口，Hosts 标记区块与 UAC 写入逻辑不变。
- **本地测试**：`./scripts/test.sh` 通过（`net8.0` 15 项测试 + `net48` WinForms 编译 + Android JS 语法检查）。
- **Windows 打包**：`SKIP_ANDROID=1 ./scripts/build.sh` 生成 `dist/GitHubGreen-2.4.0-windows-amd64/GitHubGreen.exe`（约 154 KB）与 `dist/GitHubGreen-2.4.0-windows-amd64.zip`（约 103 KB，SHA-256 `9efe82047cb76d43bbc7b481010a30a6e86bad802ee042e3532cc8e6278daf30`）。
- **未在本容器执行**：真实 Windows WinForms 窗口视觉、DPI 缩放、ListView/StatusStrip 交互与 UAC Hosts 写入需在 Windows 上人工验证。

## 1. Windows 界面布局与一键操作（2.3.1）

- **两页标签**：「一键加速」页集中主流程；「设置与更新」页保留检查更新、下载地址与目录/退出。
- **一键切换**：主按钮按 Hosts 状态在「一键加速」（线路优选 + 写入 Hosts）与「停止加速」（移除标记区块）间切换；次要按钮在「仅测速」与「更新 Hosts」（重新测速 + 写入）间切换，移除重复的写入/移除按钮。
- **逻辑布局**：顶部显示全局状态；主卡片以状态标题、说明、主/次按钮和三项摘要指标（可用线路、Hosts 状态、最近测速）为主；Hosts 详情/备份与优选线路收进默认折叠的 Expander；恢复备份下拉框保持默认 ComboBox 样式、文字清晰。
- **本地测试**：`./scripts/test.sh` 通过（`net8.0` 15 项测试 + `net48` WPF 编译 + Android JS 语法检查）。
- **Windows 打包**：`SKIP_ANDROID=1 ./scripts/build.sh` 生成 `dist/GitHubGreen-2.3.1-windows-amd64/GitHubGreen.exe`（约 200 KB）与 `dist/GitHubGreen-2.3.1-windows-amd64.zip`（约 144 KB，SHA-256 `1044c7483d79963ab98d39314bfa304b1d9d0b10a145cb37fdc47ac9f0994d41`）。

## 1. Windows 端简化（2.3.0）

- **仅保留 Hosts 加速**：移除 `ProxyServer`、`GitService` 与本地代理/PAC/Git 配置逻辑；`AppCore` 的「一键加速」改为线路优选后写入系统 Hosts，停止加速/托盘切换只移除 `# GitHubGreen Start/End` 标记区块，保留备份、恢复与 UAC 提权写入。移除设置项中的代理端口、启动自动加速。
- **移除镜像与下载页**：删除 Windows 端镜像检测/链接转换/内置下载器及「镜像与下载」标签页；界面精简为 3 个标签页（加速 / 优选线路 / 设置与更新）。
- **更新仅提供下载地址**：`UpdateService` 只检查最新 Release、解析 Windows zip 资产并给出下载地址；界面显示下载链接与「打开下载页」按钮（默认浏览器打开），不在应用内下载、校验、解压、替换 exe 或重启。`UpdateInfo` 移除下载状态机与校验相关字段。
- **默认界面样式**：`App.xaml` 移除自定义主题资源，`MainWindow.xaml` 全部改用 WPF 默认控件/样式（默认 TabControl、GroupBox、Button、ComboBox、TextBox 等）；Hosts 恢复备份下拉框为默认 `ComboBox`，文字清晰可读。
- **本地测试**：`./scripts/test.sh` 通过（`net8.0` 15 项测试 + `net48` WPF 编译 + Android JS 语法检查）。
- **Windows 打包**：`SKIP_ANDROID=1 ./scripts/build.sh` 生成 `dist/GitHubGreen-2.3.0-windows-amd64/GitHubGreen.exe`（约 201 KB）与 `dist/GitHubGreen-2.3.0-windows-amd64.zip`（约 145 KB，SHA-256 `9ce6b73b14e9291689aeebda1396545fd692eda3c1da5c3bd7c330f51a63e14a`）。
- **未在本容器执行**：真实 Windows 桌面点击、默认控件视觉与 UAC Hosts 写入交互仍需在 Windows 上人工验证；本机只验证跨平台编译、单元测试与打包。

## 1. Windows 端（2.1.x 界面改进 + 2.0.2 体积优化）

- **4 标签页布局（2.1.0）**：`加速`（Hero + 本地智能代理 / Git 自动加速 / Hosts 加速）、`优选线路`、`镜像与下载`、`设置与更新`；顶部版本/加速状态栏与底部提示固定，无二级页面或确认弹窗；TabItem 采用胶囊式选中/悬停样式，Android 端保持原单页界面。
- **紧凑窗口（2.1.1）**：默认窗口从 1220×900 缩小为 **980×680**，最小 **880×580**；顶部栏/Tab 边距收紧，Hero 右侧指标区 380px；内容超出时在标签页内部滚动。
- **体积与运行时（2.0.2 起）**：目标框架 `.NET Framework 4.8`（仅支持 Windows 10 及以上，系统内置），单文件 `GitHubGreen.exe` 约 302 KiB，zip 约 186 KiB；无第三方运行时 DLL，JSON 使用内置轻量读写器；代理 HTTPS 预检使用直接 `TcpClient` + `SslStream`（2.0.1 修复）。

## 2. Android 应用内更新（2.2.0）

### 实现

- `GGApp.onCreate` 启动后调用 `Engine.checkForUpdate()`（修复此前只定义未触发的问题）；从 `releases/latest` 读取最新 `-android.apk` 与 `SHA256SUMS.txt` 资产。
- `Update.kt` 增加状态机：`available → downloading → verifying → ready / error`，包含进度、速度、总大小、错误信息；优先使用 Release API 资产地址获取校验和（失败回退镜像/直连），APK 下载支持已检测镜像回退直连，下载完成后强制校验 SHA-256，校验成功才写入 `filesDir/updates/<apkName>`。
- `UpdateFileProvider`（只读 `ContentProvider`）以 `content://com.githubgreen.app.updateprovider/<apkName>` 暴露更新包，Manifest 增加 `REQUEST_INSTALL_PACKAGES` 与 provider 声明；`MainActivity` 负责安装权限检查（Android 8+ `canRequestPackageInstalls()`，未授权时跳转 `ACTION_MANAGE_UNKNOWN_APP_SOURCES` 并在返回后自动继续）、授予 URI 权限并调起系统安装界面。
- WebView 更新提示增加进度条/状态：`下载更新` → `下载中 xx%` → `校验中…` → `立即安装` / `重试更新`；下载和安装均在应用内完成，不再跳转浏览器。

### Android 16 模拟器端到端实测（通过）

1. 构建含新更新逻辑的测试包 `versionName=2.1.0`（`versionCode=20010`）并覆盖安装到模拟器；启动应用后自动检查 GitHub Release 最新版 `v2.1.1`，界面显示「发现新版本 v2.1.1（当前 v2.1.0）」与「下载更新」。
2. 点击「下载更新」：按钮变为「下载中 0%」并出现进度条；约 30 秒内完成应用内下载与 SHA-256 校验，界面变为「新版本 v2.1.1 已准备安装」+「立即安装」。
3. 点击「立即安装」：当前未授权「安装未知应用」，自动跳转系统设置页 **Install unknown apps → GitHubGreen**；打开 **Allow from this source** 后按返回键。
4. 返回应用后自动继续并调起系统安装器，显示 **GitHubGreen — Do you want to update this app?**；点击 **Update**。
5. 安装成功，`dumpsys package com.githubgreen.app` 显示 `versionName=2.1.1`、`versionCode=20101`；重新打开应用后原有测速/镜像数据保留（`12 / 12` 可用线路、`4 / 5` 可用镜像），且不再显示更新提示。
6. 模拟器截图保存在宿主 `/root/tmp/android-update-1.png` … `-9.png`（未提交到仓库）。

## 3. 本地测试与构建（2.2.0）

命令：`./scripts/test.sh`（Linux：`net8.0` 41 项测试 + `net48` WPF 编译 + Android JS 语法检查）

```text
Passed!  - Failed:     0, Passed:    41, Skipped:     0, Total:    41
Build succeeded. 0 Warning(s) 0 Error(s)
全部检查通过。
```

`./scripts/build.sh` 生成：

```text
dist/GitHubGreen-2.2.0-windows-amd64/GitHubGreen.exe         309,248 bytes (~302 KiB)
dist/GitHubGreen-2.2.0-windows-amd64/GitHubGreen.exe.config  169 bytes
dist/GitHubGreen-2.2.0-windows-amd64.zip                     190,730 bytes (~186 KiB)
dist/GitHubGreen-2.2.0-android.apk                           2,295,214 bytes (~2.2 MiB)
```

```text
40cf1246c8e7b6b3f64d54c3f735e7d4588a9c904808dc57d35eff4ad1be5e55  GitHubGreen-2.2.0-windows-amd64.zip
d91cddc0da6b4e0228f9f3c779d6dff8219fc8f3385475ba23c86acac1098828  GitHubGreen-2.2.0-android.apk
```

- Android `aapt2`：`package name='com.githubgreen.app' versionCode='20200' versionName='2.2.0'`，包含 `android.permission.REQUEST_INSTALL_PACKAGES`。
- Android `apksigner verify` 通过：证书 `CN=GitHubGreen, OU=Portable, O=GitHubGreen, L=Local, ST=Local, C=CN`（SHA-256 `50bce4b3…b657a`）。

## 4. GitHub Actions 与 Release 记录

### 2.2.0（Android 应用内更新）

- 提交 `9cd72c9`（`feat(android): in-app update download, SHA-256 verify and installer flow v2.2.0`）推送到 `main` 并打标签 `v2.2.0`。
- **CI（main）**：run [`49973440598`](https://github.com/jiangood/GitHubGreen/actions/runs/49973440598) 成功（`windows-latest` 的 C# 测试/WPF 编译与 `ubuntu-latest` 打包均通过）。
- **Release（v2.2.0）**：run [`49973781685`](https://github.com/jiangood/GitHubGreen/actions/runs/49973781685) 成功（约 1 分 31 秒）；页面：<https://github.com/jiangood/GitHubGreen/releases/tag/v2.2.0>。
- Release 附件（仅 Windows zip、Android APK、`SHA256SUMS.txt`）：

```text
10ff00097f117f3f64d7d0741357e895b83d7b7a89355ae7a8a8853ed0a0797e  GitHubGreen-2.2.0-windows-amd64.zip  (190,697 bytes)
253e6f9348de616e60ab79437ed3b9111c8fcd4000d3c7cc5a0ed40857d6ed0e  GitHubGreen-2.2.0-android.apk         (2,295,214 bytes)
```

### 2.1.1（紧凑窗口）

- 提交 `26cc251`，CI run [`49971286592`](https://github.com/jiangood/GitHubGreen/actions/runs/49971286592) 成功；Release run [`49971629341`](https://github.com/jiangood/GitHubGreen/actions/runs/49971629341) 成功；页面：<https://github.com/jiangood/GitHubGreen/releases/tag/v2.1.1>。

### 2.1.0（4 标签页界面）

- 提交 `b14d285`，CI run [`49970498483`](https://github.com/jiangood/GitHubGreen/actions/runs/49970498483) 成功；Release run [`49970954270`](https://github.com/jiangood/GitHubGreen/actions/runs/49970954270) 成功；页面：<https://github.com/jiangood/GitHubGreen/releases/tag/v2.1.0>。

### 2.0.2（体积优化版）

- 提交 `ef5f1e9`，CI run [`49968490439`](https://github.com/jiangood/GitHubGreen/actions/runs/49968490439) 成功；Windows Runner 上 `net8.0` 41 项 + `net48` 41 项全部通过；Release run [`49968863961`](https://github.com/jiangood/GitHubGreen/actions/runs/49968863961) 成功；页面：<https://github.com/jiangood/GitHubGreen/releases/tag/v2.0.2>。
- 附件：`GitHubGreen-2.0.2-windows-amd64.zip`（189,349 bytes，`c8198464…ec01bb`）、`GitHubGreen-2.0.2-android.apk`（2,273,294 bytes，`82d57f24…7c9248`）、`SHA256SUMS.txt`。

### 2.0.1 / 2.0.0

- 2.0.1：修复代理 HTTPS 预检为直接 TLS 校验；Release `v2.0.1`（run `49959698475`）成功。
- 2.0.0：C# WPF 客户端首次发布、移除 Linux 桌面版；Release `v2.0.0`（run `49957265941`）成功。

## 5. 未在本容器执行 / 已知限制

- Windows WPF 的实际窗口视觉点击、DPI 缩放、托盘鼠标交互、UAC 写入 Hosts 的提权弹窗，以及从 GitHub Release 实际下载并替换运行中 `GitHubGreen.exe` 的交互未在本 Linux 容器执行；`net48` 运行时逻辑由 Windows Runner 单元测试覆盖，WPF XAML 由跨平台编译与 Windows Runner 编译验证。
- Android DNS-only `VpnService` 核心逻辑未在本次 2.2.0 改动；2.2.0 重点验证了应用内更新链路。安装未知来源权限、系统安装器确认对话框、同签名覆盖升级与数据保留均在 Android 16 模拟器上实测通过。
- Android 更新包校验和取自 GitHub Release 的 `SHA256SUMS.txt`，安装阶段另有 Android 系统签名一致性校验；若设备网络无法访问 GitHub API、资产地址及所有公共镜像，则更新下载会失败并可在界面重试。
