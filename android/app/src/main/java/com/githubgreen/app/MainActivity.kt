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

class MainActivity : Activity() {

    companion object {
        private const val REQ_VPN = 1001
        private const val REQ_NOTIFICATIONS = 1002
        private const val TAG = "GitHubGreen"
    }

    private lateinit var webView: WebView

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
