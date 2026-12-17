package com.githubgreen.app

import android.Manifest
import android.annotation.SuppressLint
import android.app.Activity
import android.content.ClipData
import android.content.ClipboardManager
import android.content.Intent
import android.content.pm.PackageManager
import android.graphics.Color
import android.net.Uri
import android.net.VpnService
import android.os.Build
import android.os.Bundle
import android.provider.Settings
import android.util.Log
import android.webkit.ConsoleMessage
import android.webkit.JavascriptInterface
import android.webkit.WebChromeClient
import android.webkit.WebResourceRequest
import android.webkit.WebView
import android.webkit.WebViewClient
import java.io.File

class MainActivity : Activity() {

    companion object {
        private const val REQ_VPN = 1001
        private const val REQ_NOTIFICATIONS = 1002
        private const val REQ_INSTALL_PERMISSION = 1003
        private const val TAG = "GitHubGreen"
    }

    private lateinit var webView: WebView
    private var pendingInstallPermission = false

    @SuppressLint("SetJavaScriptEnabled")
    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        Engine.init(applicationContext)
        if (Build.VERSION.SDK_INT >= 33 &&
            checkSelfPermission(Manifest.permission.POST_NOTIFICATIONS) != PackageManager.PERMISSION_GRANTED
        ) {
            requestPermissions(arrayOf(Manifest.permission.POST_NOTIFICATIONS), REQ_NOTIFICATIONS)
        }
        webView = WebView(this).apply {
            setBackgroundColor(Color.parseColor("#06100C"))
            settings.javaScriptEnabled = true
            settings.domStorageEnabled = true
            settings.allowFileAccess = true
            settings.textZoom = 100
            settings.setSupportZoom(false)
            settings.builtInZoomControls = false
            settings.loadWithOverviewMode = true
            settings.useWideViewPort = true
            webChromeClient = object : WebChromeClient() {
                override fun onConsoleMessage(msg: ConsoleMessage): Boolean {
                    Log.d(TAG, "web: ${msg.message()}")
                    return true
                }
            }
            webViewClient = object : WebViewClient() {
                override fun shouldOverrideUrlLoading(view: WebView, request: WebResourceRequest): Boolean {
                    val uri = request.url
                    if (uri.scheme == "file") return false
                    return try {
                        startActivity(Intent(Intent.ACTION_VIEW, uri))
                        true
                    } catch (_: Throwable) {
                        true
                    }
                }
            }
            addJavascriptInterface(Bridge(), "GGAndroid")
            loadUrl("file:///android_asset/www/index.html")
        }
        setContentView(webView)
    }

    override fun onActivityResult(requestCode: Int, resultCode: Int, data: Intent?) {
        super.onActivityResult(requestCode, resultCode, data)
        if (requestCode == REQ_VPN) {
            if (resultCode == RESULT_OK) {
                startVpnService()
            } else {
                Engine.emitEvent("未开启 DNS 加速", "未授予 VPN 权限，系统 DNS 未被修改。", "warn")
            }
        } else if (requestCode == REQ_INSTALL_PERMISSION) {
            continuePendingInstall()
        }
    }

    override fun onResume() {
        super.onResume()
        continuePendingInstall()
    }

    private fun continuePendingInstall() {
        if (!pendingInstallPermission) return
        pendingInstallPermission = false
        if (packageManager.canRequestPackageInstalls()) {
            val info = Engine.updateInfo
            if (info.state == "ready" && info.apkName.isNotEmpty()) {
                launchApkInstaller(info.apkName)
            } else {
                Engine.emitEvent("更新包状态已变化", "请返回应用重新下载或点击「立即安装」。", "warn")
            }
        } else {
            Engine.emitEvent("未授予安装权限", "请在系统设置中允许 GitHubGreen 安装未知应用后再点击「立即安装」。", "warn")
        }
    }

    private fun installUpdateApk() {
        val info = Engine.updateInfo
        if (info.state != "ready" || info.apkName.isEmpty()) {
            Engine.emitEvent("无法安装更新", "更新包尚未下载并校验完成，请先点击「下载更新」。", "warn")
            return
        }
        if (!packageManager.canRequestPackageInstalls()) {
            pendingInstallPermission = true
            try {
                val intent = Intent(
                    Settings.ACTION_MANAGE_UNKNOWN_APP_SOURCES,
                    Uri.parse("package:$packageName"),
                )
                startActivityForResult(intent, REQ_INSTALL_PERMISSION)
                Engine.emitEvent("需要安装权限", "请在系统设置中允许 GitHubGreen 安装未知应用，返回后会自动继续安装。", "info")
            } catch (t: Throwable) {
                pendingInstallPermission = false
                Engine.emitEvent("无法打开安装权限设置", shortError(t), "error")
            }
            return
        }
        launchApkInstaller(info.apkName)
    }

    private fun launchApkInstaller(apkName: String) {
        val file = File(File(filesDir, "updates"), apkName)
        if (!file.isFile || file.length() <= 0) {
            Engine.emitEvent("更新包不存在", "请重新点击「下载更新」后再安装。", "warn")
            return
        }
        val uri = Uri.Builder()
            .scheme("content")
            .authority("$packageName.updateprovider")
            .appendPath(apkName)
            .build()
        try {
            val intent = Intent(Intent.ACTION_VIEW).apply {
                setDataAndType(uri, "application/vnd.android.package-archive")
                addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION or Intent.FLAG_ACTIVITY_NEW_TASK)
                clipData = ClipData.newRawUri("GitHubGreen APK", uri)
            }
            for (pkg in listOf(
                "com.android.packageinstaller",
                "com.google.android.packageinstaller",
                "com.android.permissioncontroller",
            )) {
                runCatching { grantUriPermission(pkg, uri, Intent.FLAG_GRANT_READ_URI_PERMISSION) }
            }
            startActivity(intent)
            Engine.emitEvent("正在安装更新", "请在系统安装界面确认覆盖安装；同签名升级会保留数据与设置。", "info")
        } catch (t: Throwable) {
            Engine.emitEvent("无法调起系统安装", shortError(t), "error")
        }
    }

    private fun startVpnService() {
        try {
            val intent = Intent(this, GGVpnService::class.java).setAction(GGVpnService.ACTION_START)
            startForegroundService(intent)
        } catch (t: Throwable) {
            Engine.emitEvent("开启失败", shortError(t), "error")
        }
    }

    private fun beginVpnFlow() {
        if (GGVpnService.running) return
        if (!Engine.hasUsableRoutes()) {
            if (Engine.scanning) {
                Engine.emitEvent("正在测速", "请等待线路优选完成后再开启 DNS 加速。", "info")
                return
            }
            Engine.emitEvent("正在优选线路", "首次开启会先测速，完成后自动请求 VPN 授权…", "info")
            Engine.scan { ok ->
                runOnUiThread {
                    if (ok) launchVpnConsent() else Engine.emitEvent("无法开启 DNS 加速", "没有可用线路，请检查网络后重试。", "warn")
                }
            }
            return
        }
        launchVpnConsent()
    }

    private fun launchVpnConsent() {
        try {
            val prepare = VpnService.prepare(this)
            if (prepare != null) {
                startActivityForResult(prepare, REQ_VPN)
            } else {
                startVpnService()
            }
        } catch (t: Throwable) {
            Engine.emitEvent("无法请求 VPN 授权", shortError(t), "error")
        }
    }

    inner class Bridge {
        @JavascriptInterface
        fun getState(): String = Engine.stateJson()

        @JavascriptInterface
        fun scan() {
            Engine.scan()
        }

        @JavascriptInterface
        fun startVpn() {
            runOnUiThread { beginVpnFlow() }
        }

        @JavascriptInterface
        fun stopVpn() {
            runOnUiThread {
                try {
                    if (GGVpnService.running) {
                        startService(Intent(this@MainActivity, GGVpnService::class.java).setAction(GGVpnService.ACTION_STOP))
                    } else {
                        stopService(Intent(this@MainActivity, GGVpnService::class.java))
                    }
                } catch (_: Throwable) {
                }
            }
        }

        @JavascriptInterface
        fun saveCustomMirrors(text: String): String = Engine.saveCustomMirrors(text)

        @JavascriptInterface
        fun download(url: String, mirror: String): String = Engine.startDownload(url, mirror)

        @JavascriptInterface
        fun downloadUpdate(): String = Engine.startUpdateDownload()

        @JavascriptInterface
        fun installUpdate() {
            runOnUiThread { installUpdateApk() }
        }

        @JavascriptInterface
        fun cancelDownload(id: String) {
            Engine.cancelDownload(id)
        }

        @JavascriptInterface
        fun retryDownload(id: String): String = Engine.retryDownload(id)

        @JavascriptInterface
        fun removeDownload(id: String) {
            Engine.removeDownload(id)
        }

        @JavascriptInterface
        fun openDownload(id: String): String = Engine.openDownload(id)

        @JavascriptInterface
        fun copy(text: String) {
            runOnUiThread {
                try {
                    val cm = getSystemService(ClipboardManager::class.java)
                    cm.setPrimaryClip(ClipData.newPlainText("GitHubGreen", text))
                } catch (_: Throwable) {
                }
            }
        }

        @JavascriptInterface
        fun openPrivateDnsSettings() {
            runOnUiThread {
                try {
                    startActivity(Intent("android.settings.PRIVATE_DNS_SETTINGS"))
                } catch (_: Throwable) {
                    try {
                        startActivity(Intent(Settings.ACTION_WIRELESS_SETTINGS))
                    } catch (_: Throwable) {
                    }
                }
            }
        }
    }

    @Deprecated("Keeps the service alive in the background when the user presses Back.")
    override fun onBackPressed() {
        if (this::webView.isInitialized && webView.canGoBack()) {
            webView.goBack()
        } else {
            moveTaskToBack(true)
        }
    }

    override fun onDestroy() {
        if (this::webView.isInitialized) {
            webView.destroy()
        }
        super.onDestroy()
    }
}
