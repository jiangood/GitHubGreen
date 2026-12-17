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
