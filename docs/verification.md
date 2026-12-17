# 验证记录（2026-12-17）

环境：Debian 12 容器（x86_64），Go 1.23.4，JDK 21，Node.js 22，git 2.39.5；Android SDK 36 + Android 16 (API 36) x86_64 模拟器（KVM）。测试期间到 GitHub 的网络抖动明显，因此同时验证了备用 IP、代理预检回退与「仅 TLS」降级逻辑。

## 1. 桌面静态检查、单元测试与竞态检测

命令：`./scripts/test.sh`

```text
==> gofmt
==> go vet (linux + windows)
==> go test -race
ok  	githubgreen	2.126s
==> Linux tray D-Bus test
ok  	githubgreen	0.012s
==> JS syntax
==> cross build check
.../github-green:            ELF 64-bit LSB executable, x86-64, statically linked, stripped
.../GitHubGreen.exe:         PE32+ executable (console) x86-64, for MS Windows, 9 sections
.../GitHubGreen-Desktop.exe: PE32+ executable (GUI) x86-64, for MS Windows, 9 sections
全部检查通过。
```

单元测试覆盖 Hosts 区块/备份、候选解析、DoH 解析、镜像模板与链接转换、ZIP 魔数探测、代理 PAC/CONNECT TLS 隧道/HTTP 转发/备用 IP 故障切换、下载器回退/去重/取消/失败状态、Git 配置备份/多值还原/无备份还原、HTTP API、CSRF 与 Host 校验、退出清理逻辑。Linux 托盘测试通过私有会话总线与模拟 `StatusNotifierWatcher` 实际调用 D-Bus：验证服务名注册、`Title`/`Menu` 属性、`GetLayout`、`GetProperty` 动态标签（启动加速 ↔ 停止加速）、`Event(clicked)` 回调与 SNI `Activate`。

## 2. 桌面单页 UI 自动化（Playwright + Chromium）

针对最终单页控制台执行完整流程，全部通过：

1. 一键加速：可用线路 `12/12`，最快 `124 ms`，线路表 12 行，顶栏状态「加速中」；
2. 390×844 窄屏：页面横向溢出为 0，生成 `docs/screenshots/desktop-mobile.png`；
3. Hosts：写入 → 备份下拉框出现 → 移除 → 从下拉框恢复；备份 3 份、下拉选项 2 个，用户原内容保留；
4. 链接转换：候选 6 项（5 镜像 + 直连），推荐 `gh-proxy.com`；
5. 内置下载：`master.zip` 下载完成（351 B，来源 `gh-proxy.com`）；
6. 设置：端口热切换 `32932 → 17890` 且代理/Git 同步；端口 80 前端内联报错；`bad://mirror` 后端 409 内联报错；自定义镜像添加后自动重测（5→6，自定义项已检测），移除后自动重测（6→5）；
7. 页面内「退出程序」：无二次确认弹窗，直接关闭服务并停止代理、还原 Git；随后 `/api/health` 不可达。

浏览器控制台仅出现测试故意触发的 409 与退出后预期的 `ERR_CONNECTION_REFUSED`，无 JS 运行时错误。桌面与窄屏截图由该流程生成。

## 3. 桌面端到端测试（真实网络 + 最终 Linux 二进制）

命令：`TMPDIR=/root/tmp BIN="$PWD/dist/GitHubGreen-1.0.0-linux-amd64/github-green" scripts/e2e.sh`

```text
0. 启动控制台 ... PASS 服务启动，仅监听 127.0.0.1:44633
1. 初始状态与安全校验 ... PASS 初始状态 / CSRF 403 / Host 校验 403
2. 设置代理端口 ... PASS 端口保存 / 非法端口 80 拒绝 (409)
3. 一键加速 ... PASS 可用线路 12/12，可用镜像 4/5
   · 线路优选: 已优选 12/12 个域名，用时 11.6 秒
   · 本地智能代理: 已监听 127.0.0.1:49603
   · Git 自动加速: 已为 8 个 GitHub 域名配置代理，可随时还原
4. 通过本地代理真实访问 GitHub ... PASS PAC / api.github.com / raw.githubusercontent.com / 流量统计（连接 2，下行 12466 字节，上行 1555 字节）
5. Git clone ... PASS 第 1 次尝试成功，README: Hello World!
6. Hosts 写入 / 移除 / 恢复 ... PASS 写入 12 条、用户内容保留、仅移除标记区块、从备份恢复后逐字节一致
7. 链接转换 ... PASS 推荐 ghproxy.vip、直连可用、带凭据链接 400
8. 内置下载器 ... PASS master.zip 来源 ghproxy.vip，ZIP 校验通过
9. 修改代理端口 ... PASS 非法自定义镜像 409、端口 49603 → 47085、旧端口关闭、Git 同步
10. 停止加速并还原 Git 配置 ... PASS 无关 Git 配置保持不变
11. 优雅退出 ... PASS SIGTERM 后写入停止日志
12. 命令行 CLI ... PASS scan --json 12/12、hosts apply/status/remove、download 及 ZIP 校验
全部端到端测试通过。
```

补充验证：`autoAccelerate=true` 重启后约 11 秒自动完成测速与代理启动；真实抖动网络下出现过 `github.com` HTTPS 校验全部超时，扫描将其标记为 `tlsOnly` 并保留备用 IP，本地代理预检自动切换后 `https://github.com/` 返回 HTTP 200（538 KB，约 2.7 秒，含预检开销）。某次当次对比中直连 538 KB 页面 15 秒超时（约 28 KB/s），经代理 0.58 秒完成；网络随时变化，不构成性能承诺。

## 4. Android 端（Android 16 x86_64 模拟器，release APK）

构建与签名：`./scripts/build-android.sh` 生成 `dist/GitHubGreen-1.0.0-android.apk`（2.2 MB，`minSdk 29`、`targetSdk 34`）；`apksigner verify --print-certs` 通过（自签名证书 `CN=GitHubGreen`）。

实测结果：

- 安装 release APK 并启动：单页 WebView 控制台正常渲染；通知权限授权后界面显示「未加速」。
- 点击「重新测速」：完成真实线路优选，页面显示可用线路 `12/12`、最快 `142–144 ms`、可用镜像 `4/5`、用时约 16–18 秒；`adb shell` 重启应用后测速结果仍从 SharedPreferences 恢复显示。
- 点击「开启 DNS 加速」：先出现系统 VPN 授权对话框；同意后：
  - `dumpsys activity services com.githubgreen.app` 显示 `GGVpnService` `isForeground=true foregroundId=1001`，通知渠道 `githubgreen_vpn`，通知带 `ONGOING_EVENT|FOREGROUND_SERVICE` 标记；
  - `dumpsys connectivity` 显示 VPN 网络：`InterfaceName: tun0`、`LinkAddresses: [10.111.222.1/32]`、`DnsAddresses: [10.111.222.2]`，`Routes: [10.111.222.2/32 -> tun0]`（仅 DNS 地址进入 TUN，其他流量不经过 VPN，应用自身被排除在 VPN 之外）；
  - `adb shell ping -c 1 github.com` 解析为 `20.27.177.113`，与页面线路表中 `github.com` 的优选 IP 一致；
  - 非 GitHub 域名 `example.com`、`baidu.com` 经上游 DNS 转发正常解析（如 `example.com → 172.66.147.243` / `104.20.23.154`）。
- 持久性：按 Home 回到桌面 3 秒后，服务仍 `isForeground=true`，通知记录仍在，`ping github.com` 仍解析到优选 IP `20.27.177.113`。
- 关闭：回到应用点击「关闭 DNS 加速」后，`dumpsys connectivity` 中该 VPN 网络消失、服务记录消失；`ping github.com` 恢复为底层网络 DNS 返回的地址（`20.205.243.166`，未经优化）。
- 下载：在镜像区粘贴 `https://github.com/octocat/Hello-World/archive/refs/heads/master.zip` 并点「下载」，任务自动选择镜像 `gh-proxy.com` 完成，通知条显示「下载完成」；`/sdcard/Download/GitHubGreen/master.zip` 存在（351 字节）。
- 截图：`docs/screenshots/android.png` 取自 release APK 真机模拟器界面。

## 5. GitHub Actions 发布流程与「干净环境」模拟

仓库已加入 `.github/workflows/ci.yml` 与 `.github/workflows/release.yml`。由于本环境未配置用户的 GitHub 远端仓库，未实际向 github.com 触发工作流；改为在本地按「干净 checkout」方式完整模拟了工作流步骤：

- 复制仓库到全新目录，显式排除 `dist/`、`android/local.properties`、`android/.gradle`、`android/app/build`、`android/build` 与根目录二进制，确保不依赖任何本地残留文件或固定路径；
- 仅通过环境变量提供工具链：`PATH` 含 Go，`JAVA_HOME=/opt/java`，`ANDROID_HOME=/root/android-sdk`；
- 执行 `./scripts/test.sh`：退出码 0（含竞态测试、托盘 D-Bus 测试、JS 检查、交叉构建）；
- 执行 `VERSION=1.0.1 ./scripts/build.sh`：退出码 0，脚本自动生成 `android/local.properties`、用 windres 按 1.0.1 重写 Windows 版本资源、完成 Linux/Windows/Android 三端构建与 `SHA256SUMS.txt`；
- 版本联动验证：`dist/GitHubGreen-1.0.1-linux-amd64/github-green version` 输出 `GitHubGreen 1.0.1`；`aapt2 dump badging` 显示 APK `versionCode='10001' versionName='1.0.1'`；归档名与校验文件均为 1.0.1；
- 该模拟从零构建产生 `GitHubGreen-1.0.1-{linux-amd64.tar.gz,windows-amd64.zip,android.apk}`，验证了版本号、资源文件、Android 版本与签名流程完全由 CI 环境驱动，不依赖开发机状态。

`release.yml` 的密钥处理：内置演示密钥 `android/keystore/githubgreen.jks`/`keystore.properties` 随仓库提交，零配置即可签名；若配置了 `ANDROID_KEYSTORE_BASE64`、`ANDROID_KEYSTORE_PASSWORD`、`ANDROID_KEYSTORE_ALIAS`、`ANDROID_KEY_PASSWORD` 四个 Secrets，工作流会用 Secrets 覆盖密钥文件与属性。发布使用 `softprops/action-gh-release@v2` 与 `GITHUB_TOKEN`（`contents: write`），将三个产物与 `SHA256SUMS.txt` 附加到 GitHub Release。


## 5.1 GitHub 托管 Runner 实际发布与自动升级实测

- 公开仓库：<https://github.com/jiangood/GitHubGreen>；最终提交 `a9d7144`，标签 `v1.1.0`。
- GitHub Actions 实际运行：`CI`（main，run 49947801159）成功；`Release`（v1.1.0，run 49947806160）成功，耗时约 1 分 29 秒，完成 Android SDK 安装、内置/Secrets 签名密钥步骤、Linux/Windows/Android 构建、校验和验证及 GitHub Release 发布。
- GitHub Release v1.1.0 已公开，附件：`GitHubGreen-1.1.0-linux-amd64.tar.gz`、`GitHubGreen-1.1.0-windows-amd64.zip`、`GitHubGreen-1.1.0-android.apk`、`SHA256SUMS.txt`；可在 Actions 页面看到构建日志。
- **自动升级端到端实测**：用当前源码以 `-ldflags "-X main.version=1.0.0"` 构建旧版本二进制放入独立目录，启动并开启本地代理后调用 `POST /api/update/check`：返回 `latestVersion=1.1.0, hasUpdate=true, assetName=GitHubGreen-1.1.0-linux-amd64.tar.gz, state=available`；调用 `POST /api/update/apply`：从 GitHub Release 下载该资产，按发布附件 `SHA256SUMS.txt` 校验 SHA-256，解压并替换可执行文件，返回 `state=installed, canRestart=true`；随后执行被替换后的二进制 `version` 输出 `GitHubGreen 1.1.0`，证明「检查 → 下载 Release 资产 → 校验 → 安装」全链路有效。

## 6. 限制与未执行项

- Windows 两个 exe 为交叉编译产物，已检查 PE 头、CUI/GUI 子系统、`.rsrc` 资源与版本字符串；未在真实 Windows 桌面运行托盘 UI、UAC 提权与资源管理器流程。
- Linux 托盘通过 D-Bus 协议级自动化测试（模拟 Watcher + 直接方法调用）；未在真实 KDE/GNOME 桌面宿主上截取托盘图标。
- Android 的「自定义镜像保存」与「打开下载完成文件」桥接方法与桌面逻辑一致，但未在模拟器中逐项点击；其余核心路径（测速、DNS 加速、转发、前台保活、后台持续、停止恢复、镜像下载落盘）均已实测。
- GitHub 托管 Runner 上的实际工作流执行需推送到远端仓库后触发；本地已完成同步骤的干净环境模拟。

## 7. GitHub Release v1.1.0 产物校验值（SHA-256）

```text
f461b8096fd1fe2b9658a54aa200ffbefdee47eb19ce95d52cc090eea0af8f2d  GitHubGreen-1.1.0-linux-amd64.tar.gz
5588ea1661ccda3a9e359342a8c8a23a7b76c3138eefe774f313227e964a417a  GitHubGreen-1.1.0-windows-amd64.zip
a1cad94916f6a0015fae11592f579279d0e5537a16949b6a637c6412df237187  GitHubGreen-1.1.0-android.apk
```

以上为 GitHub Release 附件中的 `SHA256SUMS.txt` 实际内容；Release 页面：<https://github.com/jiangood/GitHubGreen/releases/tag/v1.1.0>。
