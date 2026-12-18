package com.githubgreen.app

import android.app.AlertDialog
import android.content.ClipData
import android.content.ClipboardManager
import android.graphics.Color
import android.graphics.Typeface
import android.graphics.drawable.GradientDrawable
import android.os.Handler
import android.os.Looper
import android.util.TypedValue
import android.view.Gravity
import android.view.View
import android.view.ViewGroup
import android.widget.FrameLayout
import android.widget.ImageView
import android.widget.LinearLayout
import android.widget.ScrollView
import android.widget.TextView
import org.json.JSONArray
import org.json.JSONObject
import java.text.SimpleDateFormat
import java.util.Date
import java.util.Locale
import java.util.TimeZone
import kotlin.math.max
import kotlin.math.min

private val MATCH = ViewGroup.LayoutParams.MATCH_PARENT
private val WRAP = ViewGroup.LayoutParams.WRAP_CONTENT

private data class ScanStats(val total: Int, val ok: Int, val fastest: Long?)

private enum class ButtonKind { PRIMARY, SECONDARY, GHOST }

private enum class ButtonSize { LG, MD, XS }

private enum class BadgeKind { DEFAULT, GREEN, WARN, RED, BLUE }

private data class HeaderViews(val root: LinearLayout, val subtitle: TextView)

/**
 * Native single-page console built entirely from Android framework views.
 * Keeps the DNS acceleration, route selection and automatic update flows.
 */
internal class NativeConsole(private val activity: MainActivity) {

    private val handler = Handler(Looper.getMainLooper())

    private var polling = false
    private var lastEventSeq = -1L
    private var vpnPending = false
    private var data: JSONObject? = null
    private var routesSig: String? = null
    private var updateDialog: AlertDialog? = null
    private var promptedAvailableVersion: String? = null
    private var promptedReadyVersion: String? = null
    private var approvedUpdateVersion: String? = null

    private val toasts = ArrayList<View>()

    lateinit var root: FrameLayout
        private set
    private lateinit var topProgress: BarView
    private lateinit var topDot: DotView
    private lateinit var topStatusText: TextView
    private lateinit var statusPill: LinearLayout
    private lateinit var footerText: TextView

    private lateinit var metricOk: TextView
    private lateinit var metricFast: TextView
    private lateinit var heroDesc: TextView
    private lateinit var btnVpn: TextView
    private lateinit var btnScan: TextView

    private lateinit var updateNotice: LinearLayout
    private lateinit var updateTitle: TextView
    private lateinit var updateDesc: TextView
    private lateinit var updateBtn: TextView
    private lateinit var updateProgressWrap: LinearLayout
    private lateinit var updateBar: BarView
    private lateinit var updateMeta: TextView
    private lateinit var privateDnsNotice: LinearLayout

    private lateinit var routesMeta: TextView
    private lateinit var routesBadge: TextView
    private lateinit var routesContainer: LinearLayout
    private lateinit var routesEmpty: LinearLayout

    private lateinit var toastContainer: LinearLayout

    private val pollRunnable = object : Runnable {
        override fun run() {
            if (!polling) return
            renderState()
            if (polling) handler.postDelayed(this, 850L)
        }
    }

    init {
        buildUi()
        bindEvents()
    }

    // ------------------------------ lifecycle ------------------------------

    fun resume() {
        if (polling) return
        polling = true
        handler.removeCallbacks(pollRunnable)
        pollRunnable.run()
    }

    fun pause() {
        polling = false
        handler.removeCallbacks(pollRunnable)
        val hadDialog = updateDialog != null
        updateDialog?.dismiss()
        updateDialog = null
        if (hadDialog) {
            promptedAvailableVersion = null
            promptedReadyVersion = null
        }
    }

    fun destroy() {
        pause()
        handler.removeCallbacksAndMessages(null)
    }

    private fun pollAfter(ms: Long) {
        if (!polling) return
        handler.removeCallbacks(pollRunnable)
        handler.postDelayed(pollRunnable, ms)
    }

    // ------------------------------ UI construction ------------------------------

    private fun buildUi() {
        root = FrameLayout(activity).apply { setBackgroundColor(Palette.BG) }

        val column = LinearLayout(activity).apply { orientation = LinearLayout.VERTICAL }
        root.addView(column, FrameLayout.LayoutParams(MATCH, MATCH))

        column.addView(buildTopBar(), linearParams(MATCH, WRAP))

        val scroll = ScrollView(activity).apply {
            isFillViewport = true
            isVerticalScrollBarEnabled = false
            overScrollMode = View.OVER_SCROLL_IF_CONTENT_SCROLLS
        }
        val content = LinearLayout(activity).apply {
            orientation = LinearLayout.VERTICAL
            setPadding(activity.dp(12), activity.dp(12), activity.dp(12), activity.dp(24))
        }
        content.addView(buildHeroCard(), linearParams(MATCH, WRAP, bottom = activity.dp(12)))
        content.addView(buildRoutesCard(), linearParams(MATCH, WRAP, bottom = activity.dp(12)))

        footerText = activity.textView(
            "GitHubGreen v2.0.0 · Android · 仅使用本机 DNS 加速",
            10.5f,
            Palette.FAINT,
        ).apply {
            gravity = Gravity.CENTER
            setPadding(activity.dp(6), activity.dp(4), activity.dp(6), 0)
        }
        content.addView(footerText, linearParams(MATCH, WRAP))

        scroll.addView(content, FrameLayout.LayoutParams(MATCH, WRAP))
        column.addView(scroll, LinearLayout.LayoutParams(MATCH, 0, 1f))

        topProgress = BarView(activity).apply {
            trackColor = Color.TRANSPARENT
            setBarColors(
                intArrayOf(
                    Color.TRANSPARENT,
                    Palette.ACCENT3,
                    Palette.ACCENT,
                    Color.TRANSPARENT,
                ),
            )
            visibility = View.GONE
        }
        root.addView(
            topProgress,
            FrameLayout.LayoutParams(MATCH, activity.dp(2), Gravity.TOP),
        )

        toastContainer = LinearLayout(activity).apply {
            orientation = LinearLayout.VERTICAL
            gravity = Gravity.BOTTOM or Gravity.CENTER_HORIZONTAL
            setPadding(activity.dp(12), 0, activity.dp(12), activity.dp(14))
            visibility = View.GONE
        }
        root.addView(
            toastContainer,
            FrameLayout.LayoutParams(MATCH, WRAP, Gravity.BOTTOM),
        )
    }

    private fun buildTopBar(): View {
        val wrapper = LinearLayout(activity).apply { orientation = LinearLayout.VERTICAL }

        val bar = LinearLayout(activity).apply {
            orientation = LinearLayout.HORIZONTAL
            gravity = Gravity.CENTER_VERTICAL
            setPadding(activity.dp(14), 0, activity.dp(14), 0)
            setBackgroundColor(Palette.BG)
        }

        val brand = LinearLayout(activity).apply {
            orientation = LinearLayout.HORIZONTAL
            gravity = Gravity.CENTER_VERTICAL
        }
        val logo = LogoView(activity)
        brand.addView(logo, linearParams(activity.dp(34), activity.dp(34)))
        val brandText = LinearLayout(activity).apply {
            orientation = LinearLayout.VERTICAL
            setPadding(activity.dp(9), 0, 0, 0)
        }
        brandText.addView(
            activity.textView("GitHubGreen", 15.5f, Palette.TEXT, bold = true).apply {
                letterSpacing = -0.015f
                setLineSpacing(0f, 1.15f)
            },
            linearParams(WRAP, WRAP),
        )
        brandText.addView(
            activity.textView("Android · DNS 加速", 10.5f, Palette.MUTED).apply {
                letterSpacing = 0.03f
                setLineSpacing(0f, 1.15f)
            },
            linearParams(WRAP, WRAP, top = activity.dp(2)),
        )
        brand.addView(brandText, linearParams(WRAP, WRAP))
        bar.addView(brand, linearParams(0, WRAP, 1f))

        statusPill = LinearLayout(activity).apply {
            orientation = LinearLayout.HORIZONTAL
            gravity = Gravity.CENTER_VERTICAL
            setPadding(activity.dp(11), 0, activity.dp(11), 0)
            background = activity.shape(Palette.BG, 999f, Palette.BORDER, 1f)
        }
        topDot = DotView(activity)
        statusPill.addView(topDot, linearParams(activity.dp(10), activity.dp(10), right = activity.dp(7)))
        topStatusText = activity.textView("未加速", 12f, Palette.TEXT2, medium = true).apply {
            includeFontPadding = false
        }
        statusPill.addView(topStatusText, linearParams(WRAP, WRAP))
        bar.addView(statusPill, linearParams(WRAP, activity.dp(32)))

        wrapper.addView(bar, linearParams(MATCH, activity.dp(60)))
        val divider = View(activity).apply {
            setBackgroundColor(Color.argb(20, 163, 230, 180))
        }
        wrapper.addView(divider, linearParams(MATCH, activity.dp(1)))
        return wrapper
    }

    private fun makeCard(hero: Boolean = false): LinearLayout {
        val bg = if (hero) {
            activity.shape(
                radiusDp = 16f,
                strokeColor = Palette.BORDER,
                strokeDp = 1f,
                gradient = intArrayOf(0xFF122A1F.toInt(), 0xFF081610.toInt()),
                orientation = GradientDrawable.Orientation.TL_BR,
            )
        } else {
            activity.shape(
                radiusDp = 16f,
                strokeColor = Palette.BORDER,
                strokeDp = 1f,
                gradient = intArrayOf(0xFF12261D.toInt(), 0xFF0B1A14.toInt()),
                orientation = GradientDrawable.Orientation.TOP_BOTTOM,
            )
        }
        return LinearLayout(activity).apply {
            orientation = LinearLayout.VERTICAL
            background = bg
        }
    }

    private fun panelHeader(title: String, subtitle: String, badge: TextView?): HeaderViews {
        val head = LinearLayout(activity).apply {
            orientation = LinearLayout.HORIZONTAL
            gravity = Gravity.TOP
        }
        val left = LinearLayout(activity).apply { orientation = LinearLayout.VERTICAL }
        left.addView(
            activity.textView(title, 15f, Palette.TEXT, bold = true).apply {
                letterSpacing = -0.01f
            },
            linearParams(WRAP, WRAP),
        )
        val sub = activity.textView(subtitle, 12f, Palette.MUTED, lineSpacingMult = 1.5f)
        left.addView(sub, linearParams(MATCH, WRAP, top = activity.dp(2)))
        head.addView(left, linearParams(0, WRAP, 1f))
        if (badge != null) {
            head.addView(badge, linearParams(WRAP, WRAP, left = activity.dp(10)))
        }
        return HeaderViews(head, sub)
    }

    private fun addPanelDivider(parent: LinearLayout, topMarginDp: Float) {
        val divider = View(activity).apply { setBackgroundColor(Palette.DIVIDER) }
        parent.addView(divider, linearParams(MATCH, activity.dp(1), top = activity.dp(topMarginDp)))
    }

    private fun makeEmptyState(iconRes: Int, title: String, subtitle: String): LinearLayout {
        val box = LinearLayout(activity).apply {
            orientation = LinearLayout.VERTICAL
            gravity = Gravity.CENTER_HORIZONTAL
            setPadding(activity.dp(10), activity.dp(20), activity.dp(10), activity.dp(20))
        }
        val icon = ImageView(activity).apply {
            setImageResource(iconRes)
            setColorFilter(Palette.FAINT)
            alpha = 0.7f
            scaleType = ImageView.ScaleType.CENTER_INSIDE
        }
        val iconSize = activity.dp(26f)
        box.addView(icon, linearParams(iconSize, iconSize))
        box.addView(
            activity.textView(title, 13f, Palette.TEXT2, medium = true).apply {
                gravity = Gravity.CENTER
            },
            linearParams(WRAP, WRAP, top = activity.dp(4)),
        )
        val hint = activity.textView(subtitle, 12f, Palette.FAINT, lineSpacingMult = 1.55f).apply {
            gravity = Gravity.CENTER
            maxWidth = activity.dp(280)
        }
        box.addView(hint, linearParams(WRAP, WRAP, top = activity.dp(2)))
        return box
    }

    private fun buildHeroCard(): LinearLayout {
        val card = makeCard(hero = true)
        card.setPadding(activity.dp(16), activity.dp(17), activity.dp(16), activity.dp(14))

        val eyebrow = LinearLayout(activity).apply {
            orientation = LinearLayout.HORIZONTAL
            gravity = Gravity.CENTER_VERTICAL
        }
        val eyebrowDot = DotView(activity).apply {
            setColors(Palette.ACCENT, Color.argb(31, 52, 211, 153))
        }
        eyebrow.addView(eyebrowDot, linearParams(activity.dp(10), activity.dp(10), right = activity.dp(7)))
        eyebrow.addView(
            activity.textView("免 Root · 系统级 DNS 加速", 10.5f, Palette.ACCENT3, medium = true).apply {
                letterSpacing = 0.06f
            },
            linearParams(WRAP, WRAP),
        )
        card.addView(eyebrow, linearParams(MATCH, WRAP))

        val title = activity.textView("一键加速 GitHub", 28f, 0xFFF4FFF9.toInt(), bold = true).apply {
            setLineSpacing(0f, 1.16f)
            letterSpacing = -0.03f
        }
        card.addView(title, linearParams(WRAP, WRAP, top = activity.dp(8), bottom = activity.dp(6)))

        heroDesc = activity.textView(
            "开启后，系统 DNS 中的 GitHub 域名会解析到优选 IP；不转发其他流量。",
            13f,
            Palette.TEXT2,
            lineSpacingMult = 1.62f,
        )
        card.addView(heroDesc, linearParams(MATCH, WRAP))

        val actions = LinearLayout(activity).apply {
            orientation = LinearLayout.HORIZONTAL
            gravity = Gravity.CENTER_VERTICAL
        }
        btnVpn = makeButton("开启 DNS 加速", ButtonKind.PRIMARY, ButtonSize.LG, R.drawable.ic_zap)
        actions.addView(btnVpn, linearParams(0, WRAP, 1f))
        btnScan = makeButton("重新测速", ButtonKind.GHOST, ButtonSize.LG, R.drawable.ic_refresh)
        actions.addView(btnScan, linearParams(0, WRAP, 1f, left = activity.dp(8)))
        card.addView(actions, linearParams(MATCH, WRAP, top = activity.dp(13)))

        val metrics = LinearLayout(activity).apply {
            orientation = LinearLayout.HORIZONTAL
        }
        val metricOkPair = makeMetric("可用线路")
        metricOk = metricOkPair.second
        metrics.addView(metricOkPair.first, linearParams(0, WRAP, 1f))
        val metricFastPair = makeMetric("最快延迟")
        metricFast = metricFastPair.second
        metrics.addView(metricFastPair.first, linearParams(0, WRAP, 1f, left = activity.dp(7)))
        card.addView(metrics, linearParams(MATCH, WRAP, top = activity.dp(12)))

        card.addView(buildUpdateNotice(), linearParams(MATCH, WRAP, top = activity.dp(10)))
        card.addView(buildPrivateDnsNotice(), linearParams(MATCH, WRAP, top = activity.dp(10)))

        val note = activity.textView(
            "开启时系统会弹出一次 VPN 授权（仅用于本机 DNS）；通知栏常驻以保持后台运行。浏览器若开启「安全 DNS / DoH」请关闭。",
            11f,
            Palette.FAINT,
            lineSpacingMult = 1.55f,
        )
        card.addView(note, linearParams(MATCH, WRAP, top = activity.dp(10)))
        return card
    }

    private fun makeMetric(label: String): Pair<LinearLayout, TextView> {
        val box = LinearLayout(activity).apply {
            orientation = LinearLayout.VERTICAL
            setPadding(activity.dp(9), activity.dp(8), activity.dp(9), activity.dp(8))
            background = activity.shape(
                fill = Color.argb(117, 4, 15, 10),
                radiusDp = 11f,
                strokeColor = Palette.BORDER,
                strokeDp = 1f,
            )
        }
        box.addView(
            activity.textView(label, 10.5f, Palette.MUTED).apply {
                setSingleLine(true)
            },
            linearParams(MATCH, WRAP),
        )
        val value = activity.textView("--", 14f, 0xFFD7FBE7.toInt(), bold = true, mono = true).apply {
            setSingleLine(true)
            ellipsize = android.text.TextUtils.TruncateAt.END
        }
        box.addView(value, linearParams(MATCH, WRAP, top = activity.dp(1)))
        return Pair(box, value)
    }

    private fun buildUpdateNotice(): LinearLayout {
        updateNotice = LinearLayout(activity).apply {
            orientation = LinearLayout.HORIZONTAL
            gravity = Gravity.TOP
            setPadding(activity.dp(10), activity.dp(9), activity.dp(10), activity.dp(9))
            background = activity.shape(
                fill = Color.argb(102, 4, 15, 10),
                radiusDp = 11f,
                strokeColor = Palette.BORDER,
                strokeDp = 1f,
            )
            visibility = View.GONE
        }
        val icon = ImageView(activity).apply {
            setImageResource(R.drawable.ic_download)
            setColorFilter(Palette.TEXT2)
            scaleType = ImageView.ScaleType.CENTER_INSIDE
        }
        updateNotice.addView(icon, linearParams(activity.dp(16), activity.dp(16), top = activity.dp(2)))

        val body = LinearLayout(activity).apply {
            orientation = LinearLayout.VERTICAL
            setPadding(activity.dp(8), 0, 0, 0)
        }
        updateTitle = activity.textView("发现新版本", 12f, Palette.TEXT, medium = true)
        body.addView(updateTitle, linearParams(MATCH, WRAP))
        updateDesc = activity.textView(
            "将自动下载 APK 并校验 SHA-256，随后自动调起系统安装界面；同签名覆盖升级会保留数据与设置。",
            11f,
            Palette.TEXT2,
            lineSpacingMult = 1.5f,
        )
        body.addView(updateDesc, linearParams(MATCH, WRAP, top = activity.dp(1)))

        updateProgressWrap = LinearLayout(activity).apply {
            orientation = LinearLayout.VERTICAL
            visibility = View.GONE
        }
        updateBar = BarView(activity)
        updateProgressWrap.addView(updateBar, linearParams(MATCH, activity.dp(4)))
        updateMeta = activity.textView("", 10.5f, Palette.MUTED, mono = true)
        updateProgressWrap.addView(updateMeta, linearParams(MATCH, WRAP, top = activity.dp(4)))
        body.addView(updateProgressWrap, linearParams(MATCH, WRAP, top = activity.dp(6)))
        updateNotice.addView(body, linearParams(0, WRAP, 1f))

        updateBtn = makeButton("下载更新", ButtonKind.PRIMARY, ButtonSize.XS)
        updateNotice.addView(updateBtn, linearParams(WRAP, WRAP, left = activity.dp(8)))
        return updateNotice
    }

    private fun buildPrivateDnsNotice(): LinearLayout {
        privateDnsNotice = LinearLayout(activity).apply {
            orientation = LinearLayout.HORIZONTAL
            gravity = Gravity.TOP
            setPadding(activity.dp(10), activity.dp(9), activity.dp(10), activity.dp(9))
            background = activity.shape(
                fill = Color.argb(18, 251, 191, 36),
                radiusDp = 11f,
                strokeColor = Color.argb(64, 251, 191, 36),
                strokeDp = 1f,
            )
            visibility = View.GONE
        }
        val icon = ImageView(activity).apply {
            setImageResource(R.drawable.ic_alert)
            setColorFilter(Palette.WARN)
            scaleType = ImageView.ScaleType.CENTER_INSIDE
        }
        privateDnsNotice.addView(icon, linearParams(activity.dp(16), activity.dp(16), top = activity.dp(2)))

        val body = LinearLayout(activity).apply {
            orientation = LinearLayout.VERTICAL
            setPadding(activity.dp(8), 0, 0, 0)
        }
        body.addView(
            activity.textView("系统「私人 DNS」已开启", 12f, Palette.TEXT, medium = true),
            linearParams(MATCH, WRAP),
        )
        body.addView(
            activity.textView(
                "它会绕过本地加速。请设为「关闭」。",
                11f,
                Palette.TEXT2,
                lineSpacingMult = 1.5f,
            ),
            linearParams(MATCH, WRAP, top = activity.dp(1)),
        )
        privateDnsNotice.addView(body, linearParams(0, WRAP, 1f))

        val btn = makeButton("去关闭", ButtonKind.GHOST, ButtonSize.XS)
        btn.setOnClickListener { activity.openPrivateDnsSettings() }
        privateDnsNotice.addView(btn, linearParams(WRAP, WRAP, left = activity.dp(8)))
        return privateDnsNotice
    }

    private fun buildRoutesCard(): LinearLayout {
        val card = makeCard()
        card.setPadding(activity.dp(15), activity.dp(15), activity.dp(15), activity.dp(13))

        routesBadge = TextView(activity)
        styleBadge(routesBadge, "未测速", BadgeKind.DEFAULT)
        val header = panelHeader("优选线路", "尚未测速", routesBadge)
        routesMeta = header.subtitle
        card.addView(header.root, linearParams(MATCH, WRAP, bottom = activity.dp(10)))

        routesContainer = LinearLayout(activity).apply {
            orientation = LinearLayout.VERTICAL
            visibility = View.GONE
        }
        card.addView(routesContainer, linearParams(MATCH, WRAP))

        routesEmpty = makeEmptyState(
            R.drawable.ic_shield,
            "还没有测速结果",
            "点击「重新测速」，或直接点「开启 DNS 加速」自动完成。",
        )
        card.addView(routesEmpty, linearParams(MATCH, WRAP))

        addPanelDivider(card, 9f)
        val hint = activity.textView(
            "延迟为 TLS 握手耗时，候选同时经过证书校验与真实 HTTPS 探测；点按 IP 可复制。",
            11f,
            Palette.FAINT,
            lineSpacingMult = 1.55f,
        )
        card.addView(hint, linearParams(MATCH, WRAP, top = activity.dp(8)))
        return card
    }

    // ------------------------------ button / badge helpers ------------------------------

    private fun buttonTextColor(kind: ButtonKind): Int = when (kind) {
        ButtonKind.PRIMARY -> Palette.ACCENT_INK
        ButtonKind.SECONDARY -> 0xFFC3F7D8.toInt()
        ButtonKind.GHOST -> Palette.TEXT2
    }

    private fun buttonIconColor(kind: ButtonKind): Int = when (kind) {
        ButtonKind.PRIMARY -> Palette.ACCENT_INK
        ButtonKind.SECONDARY -> 0xFFC3F7D8.toInt()
        ButtonKind.GHOST -> Palette.TEXT2
    }

    private fun buttonBackground(kind: ButtonKind, radiusDp: Float): GradientDrawable = when (kind) {
        ButtonKind.PRIMARY -> activity.shape(
            radiusDp = radiusDp,
            strokeColor = Color.argb(128, 134, 239, 172),
            strokeDp = 1f,
            gradient = intArrayOf(0xFF5EEA96.toInt(), 0xFF26C865.toInt()),
            orientation = GradientDrawable.Orientation.TOP_BOTTOM,
        )
        ButtonKind.SECONDARY -> activity.shape(
            fill = Color.argb(26, 52, 211, 153),
            radiusDp = radiusDp,
            strokeColor = Color.argb(61, 52, 211, 153),
            strokeDp = 1f,
        )
        ButtonKind.GHOST -> activity.shape(
            fill = Color.argb(10, 255, 255, 255),
            radiusDp = radiusDp,
            strokeColor = Palette.BORDER,
            strokeDp = 1f,
        )
    }

    private data class ButtonMetrics(
        val minHeightDp: Float,
        val padH: Float,
        val padV: Float,
        val radius: Float,
        val textSp: Float,
        val iconDp: Float,
    )

    private fun buttonMetrics(size: ButtonSize): ButtonMetrics = when (size) {
        ButtonSize.LG -> ButtonMetrics(46f, 14f, 11f, 13f, 14f, 16f)
        ButtonSize.MD -> ButtonMetrics(42f, 14f, 9f, 11f, 13.5f, 16f)
        ButtonSize.XS -> ButtonMetrics(32f, 9f, 5f, 9f, 11.5f, 13f)
    }

    private fun makeButton(
        text: String,
        kind: ButtonKind,
        size: ButtonSize,
        iconRes: Int? = null,
    ): TextView {
        val m = buttonMetrics(size)
        val tv = activity.textView(text, m.textSp, buttonTextColor(kind), medium = true).apply {
            gravity = Gravity.CENTER
            includeFontPadding = false
            minimumHeight = activity.dp(m.minHeightDp)
            setPadding(activity.dp(m.padH), activity.dp(m.padV), activity.dp(m.padH), activity.dp(m.padV))
            background = activity.ripple(buttonBackground(kind, m.radius), Color.argb(46, 255, 255, 255))
            isClickable = true
            isFocusable = true
        }
        if (iconRes != null) {
            tv.setCompoundIcon(iconRes, buttonIconColor(kind), m.iconDp, 7f)
        }
        return tv
    }

    private fun styleBadge(tv: TextView, text: String, kind: BadgeKind, iconRes: Int? = null) {
        val fg: Int
        val bg: Int
        val border: Int
        when (kind) {
            BadgeKind.DEFAULT -> {
                fg = Palette.TEXT2
                bg = Color.argb(8, 255, 255, 255)
                border = Palette.BORDER
            }
            BadgeKind.GREEN -> {
                fg = 0xFFA7F3D0.toInt()
                bg = Color.argb(28, 34, 197, 94)
                border = Color.argb(66, 52, 211, 153)
            }
            BadgeKind.WARN -> {
                fg = 0xFFFDE68A.toInt()
                bg = Color.argb(22, 251, 191, 36)
                border = Color.argb(59, 251, 191, 36)
            }
            BadgeKind.RED -> {
                fg = 0xFFFECACA.toInt()
                bg = Color.argb(23, 248, 113, 113)
                border = Color.argb(64, 248, 113, 113)
            }
            BadgeKind.BLUE -> {
                fg = 0xFFBAE6FD.toInt()
                bg = Color.argb(23, 125, 211, 252)
                border = Color.argb(56, 125, 211, 252)
            }
        }
        tv.setTextIfChanged(text)
        tv.setTextSize(TypedValue.COMPLEX_UNIT_SP, 11f)
        tv.setTextColor(fg)
        tv.typeface = Typeface.create("sans-serif-medium", Typeface.NORMAL)
        tv.includeFontPadding = false
        tv.gravity = Gravity.CENTER
        tv.background = activity.shape(fill = bg, radiusDp = 999f, strokeColor = border, strokeDp = 1f)
        tv.setPadding(activity.dp(8), activity.dp(3), activity.dp(8), activity.dp(3))
        tv.setCompoundIcon(iconRes, fg, 11f, 4f)
    }

    // ------------------------------ events ------------------------------

    private fun bindEvents() {
        btnVpn.setOnClickListener {
            val d = data ?: return@setOnClickListener
            if (d.optBoolean("vpnRunning")) {
                vpnPending = false
                activity.stopVpn()
                pollAfter(200L)
            } else {
                if (d.optBoolean("scanning")) return@setOnClickListener
                vpnPending = true
                render(d)
                activity.beginVpnFlow()
                pollAfter(700L)
            }
        }
        btnScan.setOnClickListener {
            if (data?.optBoolean("scanning") == true) return@setOnClickListener
            Engine.scan()
            pollAfter(250L)
        }
        updateBtn.setOnClickListener {
            val u = data?.optJSONObject("update") ?: return@setOnClickListener
            if (!u.optBoolean("hasUpdate")) return@setOnClickListener
            val latest = u.optString("latestVersion")
            val st = u.optString("state", "available").ifEmpty { "available" }
            if (st == "ready") {
                updateDialog?.dismiss()
                updateDialog = null
                approvedUpdateVersion = latest
                activity.installUpdateApk()
            } else if (st != "downloading" && st != "verifying") {
                updateDialog?.dismiss()
                updateDialog = null
                approvedUpdateVersion = latest
                val err = Engine.startUpdateDownload()
                if (err.isNotEmpty()) showToast("无法开始更新", err, "error")
            }
            pollAfter(150L)
        }
    }

    private fun showUpdateDialog(
        title: String,
        message: String,
        positive: String,
        onPositive: () -> Unit,
    ) {
        updateDialog?.dismiss()
        if (activity.isFinishing) return
        val dialog = AlertDialog.Builder(activity)
            .setTitle(title)
            .setMessage(message)
            .setPositiveButton(positive) { _, _ ->
                updateDialog = null
                onPositive()
            }
            .setNegativeButton("稍后") { _, _ -> updateDialog = null }
            .setOnCancelListener { updateDialog = null }
            .create()
        updateDialog = dialog
        dialog.show()
    }

    // ------------------------------ state rendering ------------------------------

    private fun renderState() {
        val raw = try {
            Engine.stateJson()
        } catch (_: Throwable) {
            return
        }
        val d = try {
            JSONObject(raw)
        } catch (_: Throwable) {
            return
        }
        applyState(d)
    }

    private fun applyState(d: JSONObject) {
        val ev = d.optJSONObject("event")
        if (lastEventSeq < 0) {
            lastEventSeq = ev?.optLong("seq") ?: 0L
        } else if (ev != null && ev.optLong("seq") > lastEventSeq) {
            lastEventSeq = ev.optLong("seq")
            showToast(
                ev.optString("title"),
                ev.optString("message"),
                ev.optString("type", "info").ifEmpty { "info" },
            )
            vpnPending = false
        }
        if (vpnPending && (d.optBoolean("vpnRunning") || d.optBoolean("scanning"))) {
            vpnPending = false
        }
        data = d
        render(d)
    }

    private fun render(d: JSONObject) {
        renderUpdate(d)
        renderTop(d)
        renderHero(d)
        renderRoutes(d)
    }

    private fun scanStats(scan: JSONObject?): ScanStats {
        if (scan == null) return ScanStats(0, 0, null)
        val domains = scan.optJSONArray("domains") ?: return ScanStats(0, 0, null)
        var total = 0
        var ok = 0
        var fastest: Long? = null
        for (i in 0 until domains.length()) {
            val x = domains.optJSONObject(i) ?: continue
            total += 1
            if (x.optBoolean("ok") && x.optString("ip").isNotEmpty()) {
                ok += 1
                val latency = x.optLong("latencyMs")
                fastest = if (fastest == null) latency else min(fastest, latency)
            }
        }
        return ScanStats(total, ok, fastest)
    }

    private fun renderTop(d: JSONObject) {
        val scanning = d.optBoolean("scanning")
        val vpnRunning = d.optBoolean("vpnRunning")
        val bg: Int
        val stroke: Int
        val textColor: Int
        val dot: Int
        val halo: Int
        when {
            scanning -> {
                bg = Color.argb(20, 251, 191, 36)
                stroke = Color.argb(71, 251, 191, 36)
                textColor = 0xFFFDE68A.toInt()
                dot = Palette.WARN
                halo = Color.argb(38, 251, 191, 36)
                topStatusText.setTextIfChanged("正在测速…")
            }
            vpnRunning -> {
                bg = Color.argb(26, 34, 197, 94)
                stroke = Color.argb(77, 52, 211, 153)
                textColor = 0xFFB9F6D2.toInt()
                dot = Palette.ACCENT
                halo = Color.argb(41, 52, 211, 153)
                topStatusText.setTextIfChanged("DNS 加速中")
            }
            else -> {
                bg = 0xFF0A1711.toInt()
                stroke = Palette.BORDER
                textColor = Palette.TEXT2
                dot = Palette.MUTED_DOT
                halo = Color.argb(41, 100, 116, 139)
                topStatusText.setTextIfChanged("未加速")
            }
        }
        topStatusText.setTextColor(textColor)
        statusPill.background = activity.shape(fill = bg, radiusDp = 999f, strokeColor = stroke, strokeDp = 1f)
        topDot.setColors(dot, halo)
        footerText.setTextIfChanged("GitHubGreen v${d.optString("version")} · Android · 仅使用本机 DNS 加速")
    }

    private fun renderHero(d: JSONObject) {
        val scan = d.optJSONObject("scan")
        val stats = scanStats(scan)
        val vpnRunning = d.optBoolean("vpnRunning")
        val scanning = d.optBoolean("scanning")

        metricOk.text = if (scan != null) "${stats.ok} / ${stats.total}" else "--"
        metricFast.text = stats.fastest?.let { "$it ms" } ?: "--"

        val desc = when {
            scanning -> "正在收集候选 IP 并验证 TLS 与 HTTPS，请稍候…"
            vpnRunning && stats.ok > 0 ->
                "DNS 加速运行中 · 已接管 ${stats.ok} 个 GitHub 域名 · 最快 ${stats.fastest ?: 0} ms"
            vpnRunning -> "DNS 加速已开启，但还没有可用线路。请关闭后重新测速，或直接点「重新测速」。"
            stats.ok > 0 -> "线路已测速，最快 ${stats.fastest ?: 0} ms。点「开启 DNS 加速」并授权 VPN 即可生效。"
            scan != null -> "上次测速没有可用线路，请检查网络后重新测速。"
            else -> "开启后，系统 DNS 中的 GitHub 域名会解析到优选 IP；不转发其他流量。"
        }
        heroDesc.setTextIfChanged(desc)

        val vpnBusy = !vpnRunning && (scanning || vpnPending)
        btnVpn.isEnabled = !vpnBusy
        btnVpn.alpha = if (vpnBusy) 0.5f else 1f
        val vpnLabel = when {
            vpnRunning -> "关闭 DNS 加速"
            scanning -> "正在测速…"
            vpnPending -> "请求 VPN 授权…"
            else -> "开启 DNS 加速"
        }
        btnVpn.setTextIfChanged(vpnLabel)
        btnVpn.setCompoundIcon(
            if (vpnBusy) null else if (vpnRunning) R.drawable.ic_stop else R.drawable.ic_zap,
            Palette.ACCENT_INK,
            16f,
            7f,
        )

        btnScan.isEnabled = !scanning
        btnScan.alpha = if (scanning) 0.5f else 1f
        btnScan.setTextIfChanged(if (scanning) "正在测速…" else "重新测速")
        btnScan.setCompoundIcon(
            if (scanning) null else R.drawable.ic_refresh,
            Palette.TEXT2,
            16f,
            7f,
        )

        privateDnsNotice.visibility = if (d.optBoolean("privateDnsOn")) View.VISIBLE else View.GONE

        val active = scanning || vpnPending
        if (active) {
            if (topProgress.visibility != View.VISIBLE) topProgress.visibility = View.VISIBLE
            topProgress.setIndeterminate(true)
        } else {
            topProgress.setIndeterminate(false)
            if (topProgress.visibility != View.GONE) topProgress.visibility = View.GONE
        }
    }

    private fun renderRoutes(d: JSONObject) {
        val scan = d.optJSONObject("scan")
        val stats = scanStats(scan)
        if (scan == null) {
            routesMeta.setTextIfChanged("尚未测速 · 点「重新测速」或直接开启 DNS 加速")
            styleBadge(routesBadge, "未测速", BadgeKind.DEFAULT)
        } else {
            val fast = stats.fastest?.let { " · 最快 $it ms" } ?: ""
            val duration = String.format(Locale.US, "%.1f", scan.optLong("durationMs") / 1000.0)
            routesMeta.setTextIfChanged(
                "${stats.ok}/${stats.total} 可用$fast · ${timeAgo(scan.optLong("at"))} · 用时 $duration 秒",
            )
            when {
                stats.ok == stats.total && stats.ok > 0 ->
                    styleBadge(routesBadge, "${stats.ok}/${stats.total} 可用", BadgeKind.GREEN)
                stats.ok > 0 ->
                    styleBadge(routesBadge, "${stats.ok}/${stats.total} 可用", BadgeKind.WARN)
                else ->
                    styleBadge(routesBadge, "无可用线路", BadgeKind.RED)
            }
        }

        val domains = scan?.optJSONArray("domains")
        if (scan == null || domains == null || domains.length() == 0) {
            routesContainer.visibility = View.GONE
            routesContainer.removeAllViews()
            routesSig = null
            routesEmpty.visibility = View.VISIBLE
            return
        }
        routesContainer.visibility = View.VISIBLE
        routesEmpty.visibility = View.GONE
        val sig = domains.toString()
        if (sig != routesSig) {
            routesSig = sig
            rebuildRoutes(domains)
        }
    }

    private fun rebuildRoutes(domains: JSONArray) {
        routesContainer.removeAllViews()
        for (i in 0 until domains.length()) {
            val x = domains.optJSONObject(i) ?: continue
            if (routesContainer.childCount > 0) {
                val divider = View(activity).apply { setBackgroundColor(Palette.DIVIDER) }
                routesContainer.addView(divider, linearParams(MATCH, activity.dp(1)))
            }
            val domain = x.optString("domain")
            if (x.optBoolean("ok")) {
                val row = LinearLayout(activity).apply {
                    orientation = LinearLayout.VERTICAL
                    setPadding(activity.dp(1), activity.dp(8), activity.dp(1), activity.dp(8))
                }
                val line1 = LinearLayout(activity).apply {
                    orientation = LinearLayout.HORIZONTAL
                    gravity = Gravity.CENTER_VERTICAL
                }
                val domainView = activity.textView(domain, 12.5f, Palette.TEXT, medium = true).apply {
                    setLineSpacing(0f, 1.35f)
                }
                line1.addView(domainView, linearParams(0, WRAP, 1f, right = activity.dp(9)))
                val status = TextView(activity)
                if (x.optBoolean("tlsOnly")) {
                    styleBadge(status, "仅 TLS", BadgeKind.WARN, R.drawable.ic_alert)
                } else {
                    val fallbacks = x.optJSONArray("fallbackIps")?.length() ?: 0
                    styleBadge(status, "可用", BadgeKind.GREEN, R.drawable.ic_check)
                    if (fallbacks > 0) status.contentDescription = "另有 $fallbacks 个备用 IP"
                }
                line1.addView(status, linearParams(WRAP, WRAP))
                row.addView(line1, linearParams(MATCH, WRAP))

                val line2 = LinearLayout(activity).apply {
                    orientation = LinearLayout.HORIZONTAL
                    gravity = Gravity.CENTER_VERTICAL
                }
                val ip = x.optString("ip")
                val ipBtn = activity.textView(ip, 11f, 0xFFBDF7D5.toInt(), mono = true).apply {
                    includeFontPadding = false
                    setPadding(activity.dp(6), activity.dp(2), activity.dp(6), activity.dp(2))
                    background = activity.ripple(
                        activity.shape(
                            fill = Color.argb(128, 4, 15, 10),
                            radiusDp = 6f,
                            strokeColor = Palette.BORDER,
                            strokeDp = 1f,
                        ),
                        Color.argb(42, 255, 255, 255),
                    )
                    isClickable = true
                    isFocusable = true
                    contentDescription = "复制 $domain 的 IP $ip"
                }
                ipBtn.setCompoundIcon(R.drawable.ic_copy, Color.argb(153, 189, 247, 213), 10f, 4f)
                ipBtn.setOnClickListener {
                    copyToClipboard("GitHubGreen", ip)
                    showToast("已复制 IP", ip, "info", 2200L)
                }
                line2.addView(ipBtn, linearParams(WRAP, WRAP))

                val spacer = View(activity)
                line2.addView(spacer, linearParams(0, 1, 1f))

                val latencyMs = x.optLong("latencyMs")
                val latencyCell = LinearLayout(activity).apply {
                    orientation = LinearLayout.HORIZONTAL
                    gravity = Gravity.CENTER_VERTICAL
                }
                val bar = BarView(activity).apply {
                    trackColor = Color.argb(26, 163, 230, 180)
                    val colors = when {
                        latencyMs <= 300 -> intArrayOf(0xFF22C55E.toInt(), 0xFF86EFAC.toInt())
                        latencyMs <= 800 -> intArrayOf(0xFFD97706.toInt(), 0xFFFBBF24.toInt())
                        else -> intArrayOf(0xFFDC2626.toInt(), 0xFFF87171.toInt())
                    }
                    setBarColors(colors)
                    val pct = (112f - latencyMs / 18f).coerceIn(16f, 100f) / 100f
                    setProgress(pct)
                }
                latencyCell.addView(bar, linearParams(0, activity.dp(5), 1f))
                val latencyText = activity.textView("$latencyMs ms", 11f, 0xFFD1FAE5.toInt(), mono = true).apply {
                    gravity = Gravity.END
                    setSingleLine(true)
                }
                latencyCell.addView(latencyText, linearParams(activity.dp(46), WRAP, left = activity.dp(7)))
                latencyCell.contentDescription = "来源：${x.optString("source").ifEmpty { "未知" }}"
                line2.addView(latencyCell, linearParams(activity.dp(122), WRAP, left = activity.dp(9)))
                row.addView(line2, linearParams(MATCH, WRAP, top = activity.dp(4)))
                routesContainer.addView(row, linearParams(MATCH, WRAP))
            } else {
                val row = LinearLayout(activity).apply {
                    orientation = LinearLayout.VERTICAL
                    setPadding(activity.dp(1), activity.dp(8), activity.dp(1), activity.dp(8))
                }
                val line1 = LinearLayout(activity).apply {
                    orientation = LinearLayout.HORIZONTAL
                    gravity = Gravity.CENTER_VERTICAL
                }
                line1.addView(
                    activity.textView(domain, 12.5f, Palette.TEXT2, medium = true).apply {
                        setLineSpacing(0f, 1.35f)
                    },
                    linearParams(0, WRAP, 1f, right = activity.dp(9)),
                )
                val status = TextView(activity)
                styleBadge(status, "不可用", BadgeKind.RED)
                line1.addView(status, linearParams(WRAP, WRAP))
                row.addView(line1, linearParams(MATCH, WRAP))
                val error = x.optString("error").ifEmpty { "未通过验证" }
                row.addView(
                    activity.textView(error, 11f, Palette.MUTED, lineSpacingMult = 1.45f),
                    linearParams(MATCH, WRAP, top = activity.dp(4)),
                )
                routesContainer.addView(row, linearParams(MATCH, WRAP))
            }
        }
    }

    private fun renderUpdate(d: JSONObject) {
        val u = d.optJSONObject("update") ?: JSONObject()
        val show = u.optBoolean("hasUpdate") && u.optString("apkUrl").isNotEmpty()
        updateNotice.visibility = if (show) View.VISIBLE else View.GONE
        if (!show) {
            updateDialog?.dismiss()
            updateDialog = null
            promptedAvailableVersion = null
            promptedReadyVersion = null
            approvedUpdateVersion = null
            activity.clearAutoInstallGuard()
            return
        }

        val st = u.optString("state", "available").ifEmpty { "available" }
        val latest = u.optString("latestVersion")
        val current = u.optString("currentVersion")
        val pct = u.optInt("progress", 0).coerceIn(0, 100)
        val total = u.optLong("total")
        val done = u.optLong("done")
        val speed = u.optLong("speed")

        if (st == "ready") {
            updateTitle.setTextIfChanged("新版本 v$latest 已下载，准备安装")
        } else {
            updateTitle.setTextIfChanged("发现新版本 v$latest（当前 v$current）")
        }
        val desc = when (st) {
            "downloading" -> {
                val amount = if (total > 0) "${fmtBytes(done)} / ${fmtBytes(total)}" else fmtBytes(done)
                "正在自动下载更新包… $amount" + if (speed > 0) " · ${fmtRate(speed)}" else ""
            }
            "verifying" -> "下载完成，正在校验 SHA-256…"
            "ready" -> "更新包已下载并通过校验，确认后将自动调起系统安装界面。"
            "error" -> "自动更新失败：${u.optString("error").ifEmpty { "请稍后重试" }}；可点击「重试更新」重新下载。"
            else -> "发现新版本，是否立即升级？同意后将自动下载并校验 APK，随后自动调起系统安装界面。"
        }
        updateDesc.setTextIfChanged(desc)

        val busy = st == "downloading" || st == "verifying"
        updateBtn.isEnabled = !busy
        updateBtn.alpha = if (busy) 0.5f else 1f
        val label = when (st) {
            "downloading" -> "下载中 $pct%"
            "verifying" -> "校验中…"
            "ready" -> "立即安装"
            "error" -> "重试更新"
            else -> "立即升级"
        }
        updateBtn.setTextIfChanged(label)

        val visible = st == "downloading" || st == "verifying"
        updateProgressWrap.visibility = if (visible) View.VISIBLE else View.GONE
        if (visible) {
            val indeterminate = st == "downloading" && total <= 0
            updateBar.setIndeterminate(indeterminate)
            updateBar.setProgress(pct / 100f)
            updateMeta.setTextIfChanged(
                if (st == "verifying") {
                    "正在校验 SHA-256…"
                } else {
                    fmtBytes(done) + if (total > 0) " / ${fmtBytes(total)}" else ""
                },
            )
        }
        if (st == "ready") {
            if (approvedUpdateVersion == latest) {
                activity.maybeAutoInstallUpdate(latest)
            } else if (promptedReadyVersion != latest) {
                promptedReadyVersion = latest
                showUpdateDialog(
                    "新版本 v$latest 已就绪",
                    "更新包已下载并通过 SHA-256 校验，是否立即安装？\n系统会调起安装界面，覆盖升级会保留数据与设置。",
                    "立即安装",
                ) {
                    approvedUpdateVersion = latest
                    activity.maybeAutoInstallUpdate(latest)
                }
            }
        } else {
            activity.clearAutoInstallGuard()
            if (st == "available" && promptedAvailableVersion != latest) {
                promptedAvailableVersion = latest
                showUpdateDialog(
                    "发现新版本 v$latest",
                    "当前版本 v$current。\n是否立即下载新版本并自动升级？\n下载完成后会自动校验并调起系统安装界面。",
                    "立即升级",
                ) {
                    approvedUpdateVersion = latest
                    val err = Engine.startUpdateDownload()
                    if (err.isNotEmpty()) showToast("无法开始更新", err, "error")
                    pollAfter(150L)
                }
            }
        }
    }

    // ------------------------------ toast & helpers ------------------------------

    private fun showToast(title: String, message: String = "", type: String = "info", ttl: Long? = null) {
        val iconRes: Int
        val tint: Int
        val border: Int
        when (type) {
            "success" -> {
                iconRes = R.drawable.ic_check
                tint = Palette.ACCENT3
                border = Color.argb(82, 52, 211, 153)
            }
            "error" -> {
                iconRes = R.drawable.ic_alert
                tint = 0xFFFCA5A5.toInt()
                border = Color.argb(92, 248, 113, 113)
            }
            "warn" -> {
                iconRes = R.drawable.ic_alert
                tint = 0xFFFCD34D.toInt()
                border = Color.argb(82, 251, 191, 36)
            }
            else -> {
                iconRes = R.drawable.ic_info
                tint = 0xFF7DD3FC.toInt()
                border = Color.argb(71, 125, 211, 252)
            }
        }

        val toast = LinearLayout(activity).apply {
            orientation = LinearLayout.HORIZONTAL
            gravity = Gravity.TOP
            setPadding(activity.dp(12), activity.dp(10), activity.dp(11), activity.dp(10))
            background = activity.shape(
                fill = 0xFF10241C.toInt(),
                radiusDp = 13f,
                strokeColor = border,
                strokeDp = 1f,
            )
            alpha = 0f
            translationY = activity.dp(10).toFloat()
        }
        val icon = ImageView(activity).apply {
            setImageResource(iconRes)
            setColorFilter(tint)
            scaleType = ImageView.ScaleType.CENTER_INSIDE
        }
        toast.addView(icon, linearParams(activity.dp(16), activity.dp(16), top = activity.dp(2)))

        val body = LinearLayout(activity).apply {
            orientation = LinearLayout.VERTICAL
            setPadding(activity.dp(9), 0, 0, 0)
        }
        body.addView(
            activity.textView(title, 12.5f, Palette.TEXT, bold = true).apply {
                setLineSpacing(0f, 1.4f)
            },
            linearParams(MATCH, WRAP),
        )
        if (message.isNotEmpty()) {
            body.addView(
                activity.textView(message, 11.5f, Palette.TEXT2, lineSpacingMult = 1.5f),
                linearParams(MATCH, WRAP, top = activity.dp(2)),
            )
        }
        toast.addView(body, linearParams(0, WRAP, 1f))

        val close = ImageView(activity).apply {
            setImageResource(R.drawable.ic_x)
            setColorFilter(Palette.FAINT)
            scaleType = ImageView.ScaleType.CENTER_INSIDE
            setPadding(activity.dp(5), activity.dp(5), activity.dp(5), activity.dp(5))
            isClickable = true
            isFocusable = true
            contentDescription = "关闭通知"
            background = activity.ripple(
                activity.shape(fill = Color.TRANSPARENT, radiusDp = 7f),
            )
        }
        toast.addView(close, linearParams(activity.dp(24), activity.dp(24)))

        while (toasts.size >= 3) {
            val oldest = toasts.removeAt(0)
            toastContainer.removeView(oldest)
        }
        toasts.add(toast)
        toastContainer.addView(
            toast,
            linearParams(MATCH, WRAP, bottom = activity.dp(7)),
        )
        toastContainer.visibility = View.VISIBLE
        toast.animate().alpha(1f).translationY(0f).setDuration(240L).start()

        var removed = false
        fun removeToast() {
            if (removed) return
            removed = true
            toast.animate()
                .alpha(0f)
                .translationY(activity.dp(6).toFloat())
                .setDuration(200L)
                .withEndAction {
                    toastContainer.removeView(toast)
                    toasts.remove(toast)
                    if (toasts.isEmpty()) toastContainer.visibility = View.GONE
                }
                .start()
        }
        close.setOnClickListener { removeToast() }
        val duration = ttl ?: when (type) {
            "error" -> 6500L
            "warn" -> 6000L
            else -> 4200L
        }
        handler.postDelayed({ removeToast() }, duration)
    }

    private fun copyToClipboard(label: String, text: String) {
        try {
            val cm = activity.getSystemService(ClipboardManager::class.java)
            cm?.setPrimaryClip(ClipData.newPlainText(label, text))
        } catch (_: Throwable) {
        }
    }

    private fun fmtBytes(raw: Long): String {
        val n = max(0L, raw)
        if (n < 1024) return "$n B"
        val units = arrayOf("KiB", "MiB", "GiB", "TiB")
        var value = n.toDouble()
        var index = -1
        do {
            value /= 1024.0
            index += 1
        } while (value >= 1024.0 && index < units.size - 1)
        val text = when {
            value >= 100 -> String.format(Locale.US, "%.0f", value)
            value >= 10 -> String.format(Locale.US, "%.1f", value)
            else -> String.format(Locale.US, "%.2f", value)
        }
        return "$text ${units[index]}"
    }

    private fun fmtRate(bytesPerSecond: Long): String = "${fmtBytes(bytesPerSecond)}/s"

    private fun timeAgo(ms: Long): String {
        if (ms <= 0L) return "尚未测速"
        val s = max(0L, (System.currentTimeMillis() - ms) / 1000L)
        if (s < 15) return "刚刚"
        if (s < 60) return "$s 秒前"
        if (s < 3600) return "${s / 60} 分钟前"
        if (s < 86400) return "${s / 3600} 小时前"
        val format = SimpleDateFormat("yyyy-MM-dd", Locale.US).apply {
            timeZone = TimeZone.getDefault()
        }
        return format.format(Date(ms))
    }
}
