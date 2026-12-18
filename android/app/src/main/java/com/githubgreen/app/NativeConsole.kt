package com.githubgreen.app

import android.content.ClipData
import android.content.ClipboardManager
import android.content.Context
import android.graphics.Color
import android.graphics.Typeface
import android.graphics.drawable.GradientDrawable
import android.os.Handler
import android.os.Looper
import android.text.Editable
import android.text.InputType
import android.text.Layout
import android.text.TextWatcher
import android.util.TypedValue
import android.view.Gravity
import android.view.KeyEvent
import android.view.View
import android.view.ViewGroup
import android.view.inputmethod.EditorInfo
import android.view.inputmethod.InputMethodManager
import android.widget.EditText
import android.widget.FrameLayout
import android.widget.ImageView
import android.widget.LinearLayout
import android.widget.ScrollView
import android.widget.TextView
import org.json.JSONArray
import org.json.JSONObject
import java.net.URL
import java.text.SimpleDateFormat
import java.util.Date
import java.util.Locale
import java.util.TimeZone
import kotlin.math.max
import kotlin.math.min

private val MATCH = ViewGroup.LayoutParams.MATCH_PARENT
private val WRAP = ViewGroup.LayoutParams.WRAP_CONTENT

private data class CandidateLink(
    val mirrorId: String,
    val name: String,
    val url: String,
    val available: Boolean,
    val latencyMs: Long,
    val direct: Boolean,
)

private data class Conversion(
    val input: String,
    val targetHost: String,
    val isGitHub: Boolean,
    val candidates: List<CandidateLink>,
    val recommended: Int,
)

private data class ScanStats(val total: Int, val ok: Int, val fastest: Long?)

private class DownloadRow(
    val bar: BarView,
    val amount: TextView,
    val hint: TextView,
)

private enum class ButtonKind { PRIMARY, SECONDARY, GHOST }

private enum class ButtonSize { LG, ROW, MD, SM, XS }

private enum class BadgeKind { DEFAULT, GREEN, WARN, RED, BLUE }

private data class HeaderViews(val root: LinearLayout, val subtitle: TextView)

/**
 * Native single-page console built entirely from Android framework views.
 * Mirrors the previous WebView page's state machine, actions and visual language.
 */
internal class NativeConsole(private val activity: MainActivity) {

    private val handler = Handler(Looper.getMainLooper())
    private val prefs = activity.getSharedPreferences("githubgreen_ui", Context.MODE_PRIVATE)

    private var polling = false
    private var lastEventSeq = -1L
    private var vpnPending = false
    private var data: JSONObject? = null
    private var convert: Conversion? = null
    private var convertErrorText = ""
    private var settingsDirty = false
    private var settingsFormSig: String? = null
    private var suppressMirrorWatcher = false
    private var routesSig: String? = null
    private var mirrorsSig: String? = null
    private var downloadsStructSig: String? = null
    private val downloadRows = HashMap<String, DownloadRow>()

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
    private lateinit var metricMirrors: TextView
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

    private lateinit var convertInput: EditText
    private lateinit var convertError: TextView
    private lateinit var convertResult: LinearLayout
    private lateinit var convertRecoName: TextView
    private lateinit var convertRecoMeta: TextView
    private lateinit var convertHost: TextView
    private lateinit var convertLinks: LinearLayout
    private lateinit var mirrorBadge: TextView
    private lateinit var mirrorChips: FlowLayout

    private lateinit var downloadList: LinearLayout
    private lateinit var downloadsEmpty: LinearLayout

    private lateinit var mirrorsInput: EditText
    private lateinit var settingsError: TextView
    private lateinit var btnSaveMirrors: TextView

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
        loadSavedInput()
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
        content.addView(buildMirrorsCard(), linearParams(MATCH, WRAP, bottom = activity.dp(12)))
        content.addView(buildDownloadsCard(), linearParams(MATCH, WRAP, bottom = activity.dp(12)))
        content.addView(buildSettingsCard(), linearParams(MATCH, WRAP, bottom = activity.dp(12)))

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

    private fun makeEmptyState(iconRes: Int, title: String, subtitle: String, compact: Boolean): LinearLayout {
        val box = LinearLayout(activity).apply {
            orientation = LinearLayout.VERTICAL
            gravity = Gravity.CENTER_HORIZONTAL
            setPadding(
                activity.dp(10),
                activity.dp(if (compact) 12f else 20f),
                activity.dp(10),
                activity.dp(if (compact) 12f else 20f),
            )
        }
        val icon = ImageView(activity).apply {
            setImageResource(iconRes)
            setColorFilter(Palette.FAINT)
            alpha = 0.7f
            scaleType = ImageView.ScaleType.CENTER_INSIDE
        }
        val iconSize = activity.dp(if (compact) 22f else 26f)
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
        val metricMirrorsPair = makeMetric("可用镜像")
        metricMirrors = metricMirrorsPair.second
        metrics.addView(metricMirrorsPair.first, linearParams(0, WRAP, 1f, left = activity.dp(7)))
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
                "它会绕过本地加速。请设为「关闭」，或改用桌面端的代理方式。",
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
            compact = false,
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

    private fun buildMirrorsCard(): LinearLayout {
        val card = makeCard()
        card.setPadding(activity.dp(15), activity.dp(15), activity.dp(15), activity.dp(13))

        mirrorBadge = TextView(activity)
        styleBadge(mirrorBadge, "0 / 0 可用", BadgeKind.WARN)
        val header = panelHeader(
            "镜像下载",
            "粘贴 GitHub 链接，生成加速地址或直接交给系统下载。",
            mirrorBadge,
        )
        card.addView(header.root, linearParams(MATCH, WRAP, bottom = activity.dp(10)))

        val convertRow = LinearLayout(activity).apply {
            orientation = LinearLayout.HORIZONTAL
            gravity = Gravity.CENTER_VERTICAL
        }
        convertInput = EditText(activity).apply {
            setTextSize(TypedValue.COMPLEX_UNIT_SP, 12f)
            setTextColor(Palette.TEXT)
            setHintTextColor(Palette.PLACEHOLDER)
            hint = "https://github.com/owner/repo/releases/download/..."
            typeface = Typeface.create(Typeface.MONOSPACE, Typeface.NORMAL)
            inputType = InputType.TYPE_CLASS_TEXT or InputType.TYPE_TEXT_VARIATION_URI
            imeOptions = EditorInfo.IME_ACTION_DONE
            setSingleLine(true)
            gravity = Gravity.CENTER_VERTICAL
            includeFontPadding = false
            setPadding(activity.dp(11), 0, activity.dp(11), 0)
            background = inputBackground(false)
        }
        convertRow.addView(convertInput, linearParams(0, activity.dp(42), 1f, right = activity.dp(7)))

        val btnConvert = makeButton("解析", ButtonKind.SECONDARY, ButtonSize.ROW)
        convertRow.addView(btnConvert, linearParams(WRAP, WRAP, right = activity.dp(7)))
        val btnDownload = makeButton("下载", ButtonKind.PRIMARY, ButtonSize.ROW, R.drawable.ic_download)
        convertRow.addView(btnDownload, linearParams(WRAP, WRAP))
        card.addView(convertRow, linearParams(MATCH, WRAP))

        card.addView(
            activity.textView(
                "支持 Release / Archive / Raw / Gist；不要粘贴含 Token 或密码的私有链接。文件保存到系统「下载/GitHubGreen」。",
                11f,
                Palette.MUTED,
                lineSpacingMult = 1.5f,
            ),
            linearParams(MATCH, WRAP, top = activity.dp(6)),
        )

        convertError = activity.textView("", 12f, 0xFFFECACA.toInt(), lineSpacingMult = 1.5f).apply {
            setPadding(activity.dp(10), activity.dp(8), activity.dp(10), activity.dp(8))
            background = activity.shape(
                fill = Color.argb(20, 248, 113, 113),
                radiusDp = 9f,
                strokeColor = Color.argb(66, 248, 113, 113),
                strokeDp = 1f,
            )
            visibility = View.GONE
        }
        card.addView(convertError, linearParams(MATCH, WRAP, top = activity.dp(9)))

        convertResult = LinearLayout(activity).apply {
            orientation = LinearLayout.VERTICAL
            visibility = View.GONE
        }
        val headFlow = FlowLayout(activity)
        val recoBadge = TextView(activity)
        styleBadge(recoBadge, "推荐", BadgeKind.GREEN)
        headFlow.addView(recoBadge, flowParams())
        convertRecoName = activity.textView("--", 12.5f, Palette.TEXT, medium = true)
        headFlow.addView(convertRecoName, flowParams())
        convertRecoMeta = activity.textView("", 11f, Palette.MUTED)
        headFlow.addView(convertRecoMeta, flowParams())
        convertHost = activity.textView("", 11f, Palette.MUTED)
        headFlow.addView(convertHost, flowParams())
        convertResult.addView(headFlow, linearParams(MATCH, WRAP))

        convertLinks = LinearLayout(activity).apply {
            orientation = LinearLayout.VERTICAL
        }
        convertResult.addView(convertLinks, linearParams(MATCH, WRAP, top = activity.dp(5)))
        card.addView(convertResult, linearParams(MATCH, WRAP, top = activity.dp(11)))

        val mirrorStatus = LinearLayout(activity).apply {
            orientation = LinearLayout.VERTICAL
        }
        val divider = View(activity).apply { setBackgroundColor(Palette.DIVIDER) }
        mirrorStatus.addView(divider, linearParams(MATCH, activity.dp(1)))
        mirrorStatus.addView(
            activity.textView("镜像状态", 11f, Palette.FAINT),
            linearParams(WRAP, WRAP, top = activity.dp(9)),
        )
        mirrorChips = FlowLayout(activity)
        mirrorStatus.addView(mirrorChips, linearParams(MATCH, WRAP, top = activity.dp(5)))
        card.addView(mirrorStatus, linearParams(MATCH, WRAP, top = activity.dp(11)))

        btnConvert.setOnClickListener {
            hideKeyboard(convertInput)
            doConvert()
        }
        btnDownload.setOnClickListener {
            hideKeyboard(convertInput)
            doDownloadInput()
        }
        return card
    }

    private fun buildDownloadsCard(): LinearLayout {
        val card = makeCard()
        card.setPadding(activity.dp(15), activity.dp(15), activity.dp(15), activity.dp(13))

        val header = panelHeader(
            "下载任务",
            "自动选最快可用镜像，失败回退直连；保存在「下载/GitHubGreen」。",
            null,
        )
        card.addView(header.root, linearParams(MATCH, WRAP, bottom = activity.dp(10)))

        downloadList = LinearLayout(activity).apply { orientation = LinearLayout.VERTICAL }
        card.addView(downloadList, linearParams(MATCH, WRAP))

        downloadsEmpty = makeEmptyState(
            R.drawable.ic_download,
            "还没有下载任务",
            "在上方粘贴链接，点击「下载」。",
            compact = true,
        )
        card.addView(downloadsEmpty, linearParams(MATCH, WRAP))
        return card
    }

    private fun buildSettingsCard(): LinearLayout {
        val card = makeCard()
        card.setPadding(activity.dp(15), activity.dp(15), activity.dp(15), activity.dp(13))

        val optionalBadge = TextView(activity)
        styleBadge(optionalBadge, "可选", BadgeKind.GREEN)
        val header = panelHeader(
            "自定义镜像",
            "每行一个，{url} 代表原链接，最多 8 个；保存后自动重新测速。",
            optionalBadge,
        )
        card.addView(header.root, linearParams(MATCH, WRAP, bottom = activity.dp(10)))

        mirrorsInput = EditText(activity).apply {
            setTextSize(TypedValue.COMPLEX_UNIT_SP, 11.5f)
            setTextColor(Palette.TEXT)
            setHintTextColor(Palette.PLACEHOLDER)
            hint = "https://your-mirror.example/{url}"
            typeface = Typeface.create(Typeface.MONOSPACE, Typeface.NORMAL)
            inputType = InputType.TYPE_CLASS_TEXT or
                InputType.TYPE_TEXT_FLAG_MULTI_LINE or
                InputType.TYPE_TEXT_FLAG_NO_SUGGESTIONS
            setHorizontallyScrolling(false)
            gravity = Gravity.TOP or Gravity.START
            includeFontPadding = false
            setLineSpacing(0f, 1.55f)
            setPadding(activity.dp(11), activity.dp(9), activity.dp(11), activity.dp(9))
            minimumHeight = activity.dp(62)
            background = inputBackground(false)
        }
        card.addView(mirrorsInput, linearParams(MATCH, WRAP))

        settingsError = activity.textView("", 12f, 0xFFFECACA.toInt(), lineSpacingMult = 1.5f).apply {
            setPadding(activity.dp(10), activity.dp(8), activity.dp(10), activity.dp(8))
            background = activity.shape(
                fill = Color.argb(20, 248, 113, 113),
                radiusDp = 9f,
                strokeColor = Color.argb(66, 248, 113, 113),
                strokeDp = 1f,
            )
            visibility = View.GONE
        }
        card.addView(settingsError, linearParams(MATCH, WRAP, top = activity.dp(9)))

        btnSaveMirrors = makeButton("保存镜像设置", ButtonKind.PRIMARY, ButtonSize.MD, R.drawable.ic_check)
        card.addView(btnSaveMirrors, linearParams(MATCH, WRAP, top = activity.dp(10)))

        addPanelDivider(card, 10f)
        val tip = LinearLayout(activity).apply {
            orientation = LinearLayout.HORIZONTAL
            gravity = Gravity.TOP
        }
        val infoIcon = ImageView(activity).apply {
            setImageResource(R.drawable.ic_info)
            setColorFilter(Palette.FAINT)
            scaleType = ImageView.ScaleType.CENTER_INSIDE
        }
        tip.addView(infoIcon, linearParams(activity.dp(14), activity.dp(14), top = activity.dp(2)))
        val tipText = activity.textView(
            "公共镜像仅用于公开资源；下载可执行文件后请核对官方哈希。按返回键或回到桌面后，DNS 加速由前台通知保活继续运行。",
            11f,
            Palette.FAINT,
            lineSpacingMult = 1.58f,
        )
        tip.addView(tipText, linearParams(0, WRAP, 1f, left = activity.dp(7)))
        card.addView(tip, linearParams(MATCH, WRAP, top = activity.dp(9)))
        return card
    }

    private fun inputBackground(focused: Boolean): GradientDrawable =
        activity.shape(
            fill = Palette.SURFACE_CODE,
            radiusDp = 11f,
            strokeColor = if (focused) Color.argb(128, 52, 211, 153) else Palette.BORDER,
            strokeDp = 1f,
        )

    private fun flowParams(rightDp: Float = 5f, bottomDp: Float = 3f): ViewGroup.MarginLayoutParams =
        ViewGroup.MarginLayoutParams(WRAP, WRAP).apply {
            rightMargin = activity.dp(rightDp)
            bottomMargin = activity.dp(bottomDp)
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
        ButtonSize.ROW -> ButtonMetrics(42f, 11f, 8f, 11f, 13f, 16f)
        ButtonSize.MD -> ButtonMetrics(42f, 14f, 9f, 11f, 13.5f, 16f)
        ButtonSize.SM -> ButtonMetrics(34f, 10f, 6f, 9f, 12f, 14f)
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

    private fun makeIconButton(iconRes: Int, tint: Int, contentDesc: String): ImageView {
        val size = activity.dp(32)
        return ImageView(activity).apply {
            layoutParams = linearParams(size, size)
            setPadding(activity.dp(9), activity.dp(9), activity.dp(9), activity.dp(9))
            scaleType = ImageView.ScaleType.CENTER_INSIDE
            setImageResource(iconRes)
            setColorFilter(tint)
            background = activity.ripple(
                activity.shape(
                    fill = Color.argb(8, 255, 255, 255),
                    radiusDp = 9f,
                    strokeColor = Palette.BORDER,
                    strokeDp = 1f,
                ),
            )
            isClickable = true
            isFocusable = true
            this.contentDescription = contentDesc
        }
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
        convertInput.setOnFocusChangeListener { view, focused ->
            view.background = inputBackground(focused)
        }
        convertInput.addTextChangedListener(object : TextWatcher {
            override fun beforeTextChanged(s: CharSequence?, start: Int, count: Int, after: Int) = Unit
            override fun onTextChanged(s: CharSequence?, start: Int, before: Int, count: Int) = Unit
            override fun afterTextChanged(s: Editable?) {
                if (convertErrorText.isNotEmpty()) {
                    convertErrorText = ""
                    renderConvert()
                }
            }
        })
        convertInput.setOnEditorActionListener { _, actionId, event ->
            val enterDown = event != null &&
                event.keyCode == KeyEvent.KEYCODE_ENTER &&
                event.action == KeyEvent.ACTION_DOWN
            if (actionId == EditorInfo.IME_ACTION_DONE || enterDown) {
                hideKeyboard(convertInput)
                doConvert()
                true
            } else {
                false
            }
        }

        mirrorsInput.setOnFocusChangeListener { view, focused ->
            view.background = inputBackground(focused)
        }
        mirrorsInput.addTextChangedListener(object : TextWatcher {
            override fun beforeTextChanged(s: CharSequence?, start: Int, count: Int, after: Int) = Unit
            override fun onTextChanged(s: CharSequence?, start: Int, before: Int, count: Int) = Unit
            override fun afterTextChanged(s: Editable?) {
                if (suppressMirrorWatcher) return
                settingsDirty = true
                if (settingsError.visibility == View.VISIBLE) settingsError.visibility = View.GONE
            }
        })
        btnSaveMirrors.setOnClickListener {
            hideKeyboard(mirrorsInput)
            val err = Engine.saveCustomMirrors(mirrorsInput.text.toString())
            if (err.isNotEmpty()) {
                settingsError.text = err
                settingsError.visibility = View.VISIBLE
                return@setOnClickListener
            }
            settingsError.visibility = View.GONE
            settingsDirty = false
            settingsFormSig = null
            showToast("已保存镜像设置", "正在重新测速并检测镜像…", "info", 3000L)
            pollAfter(250L)
        }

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
            if (u.optString("state") == "ready") {
                activity.installUpdateApk()
            } else {
                val err = Engine.startUpdateDownload()
                if (err.isNotEmpty()) showToast("无法开始更新", err, "error")
            }
            pollAfter(150L)
        }
    }

    private fun loadSavedInput() {
        val saved = prefs.getString("gg-android-input", "")
        if (!saved.isNullOrEmpty()) convertInput.setText(saved)
    }

    private fun saveInput(raw: String) {
        prefs.edit().putString("gg-android-input", raw).apply()
    }

    private fun hideKeyboard(view: View) {
        val imm = activity.getSystemService(Context.INPUT_METHOD_SERVICE) as? InputMethodManager
        imm?.hideSoftInputFromWindow(view.windowToken, 0)
        view.clearFocus()
    }

    // ------------------------------ conversion ------------------------------

    private fun doConvert() {
        val raw = convertInput.text.toString().trim()
        try {
            convert = buildConversion(raw)
            convertErrorText = ""
            saveInput(raw)
        } catch (t: Throwable) {
            convert = null
            convertErrorText = t.message ?: "链接解析失败"
        }
        renderConvert()
    }

    private fun doDownloadInput() {
        val raw = convertInput.text.toString().trim()
        if (raw.isEmpty()) {
            convert = null
            convertErrorText = "请先粘贴 GitHub 链接，再点击「下载」。"
            renderConvert()
            return
        }
        try {
            normalizeUserUrl(raw)
        } catch (t: Throwable) {
            convert = null
            convertErrorText = t.message ?: "链接无效"
            renderConvert()
            return
        }
        convertErrorText = ""
        renderConvert()
        val err = Engine.startDownload(raw, "auto")
        if (err.isNotEmpty()) {
            convertErrorText = err
            renderConvert()
        }
        saveInput(raw)
        pollAfter(200L)
    }

    private fun buildConversion(rawInput: String): Conversion {
        val canonical = normalizeUserUrl(rawInput)
        val host = runCatching { URL(canonical).host }.getOrNull()?.lowercase(Locale.US) ?: ""
        val isGH = isGitHubHost(host)
        val candidates = ArrayList<CandidateLink>()
        val mirrors = data?.optJSONArray("mirrors") ?: JSONArray()
        if (isGH) {
            for (i in 0 until mirrors.length()) {
                val m = mirrors.optJSONObject(i) ?: continue
                val name = m.optString("name") + if (m.optBoolean("builtin")) "" else " · 自定义"
                val url = m.optString("template").replace("{url}", canonical)
                candidates.add(
                    CandidateLink(
                        mirrorId = m.optString("id"),
                        name = name,
                        url = url,
                        available = m.optBoolean("ok"),
                        latencyMs = m.optLong("latencyMs"),
                        direct = false,
                    ),
                )
            }
        }
        val directIndex = candidates.size
        candidates.add(
            CandidateLink(
                mirrorId = "direct",
                name = "GitHub 直连",
                url = canonical,
                available = true,
                latencyMs = 0,
                direct = true,
            ),
        )
        var recommended = candidates.indexOfFirst { !it.direct && it.available }
        if (recommended < 0) recommended = directIndex
        return Conversion(canonical, host, isGH, candidates, recommended)
    }

    private fun renderConvert() {
        if (convertErrorText.isNotEmpty()) {
            convertError.text = convertErrorText
            convertError.visibility = View.VISIBLE
        } else {
            convertError.visibility = View.GONE
        }
        val c = convert
        if (c == null) {
            convertResult.visibility = View.GONE
            convertLinks.removeAllViews()
            return
        }
        convertResult.visibility = View.VISIBLE
        val rec = c.candidates.getOrNull(c.recommended)
        if (rec != null) {
            convertRecoName.text = rec.name
            convertRecoMeta.text = when {
                rec.direct -> "没有已验证镜像，将使用直连"
                rec.available -> "${rec.latencyMs} ms · 已通过文件校验"
                else -> "未检测"
            }
        }
        convertHost.text = if (c.isGitHub) {
            "目标：${c.targetHost}"
        } else {
            "非 GitHub：${c.targetHost} · 仅直连"
        }

        convertLinks.removeAllViews()
        c.candidates.forEachIndexed { index, x ->
            val isReco = index == c.recommended
            val unavailable = !x.direct && !x.available
            val item = LinearLayout(activity).apply {
                orientation = LinearLayout.VERTICAL
                setPadding(activity.dp(10), activity.dp(9), activity.dp(10), activity.dp(9))
                background = if (isReco) {
                    activity.shape(
                        radiusDp = 11f,
                        strokeColor = Color.argb(82, 52, 211, 153),
                        strokeDp = 1f,
                        gradient = intArrayOf(
                            Color.argb(26, 34, 197, 94),
                            Color.argb(92, 4, 15, 10),
                        ),
                        orientation = GradientDrawable.Orientation.LEFT_RIGHT,
                    )
                } else {
                    activity.shape(
                        fill = Color.argb(92, 4, 15, 10),
                        radiusDp = 11f,
                        strokeColor = Palette.BORDER,
                        strokeDp = 1f,
                    )
                }
                if (unavailable) alpha = 0.68f
            }

            val nameFlow = FlowLayout(activity)
            nameFlow.addView(
                activity.textView(x.name, 12.5f, Palette.TEXT, medium = true),
                flowParams(),
            )
            if (isReco) {
                val badge = TextView(activity)
                styleBadge(badge, "推荐", BadgeKind.GREEN)
                nameFlow.addView(badge, flowParams())
            }
            if (x.direct) {
                val badge = TextView(activity)
                styleBadge(badge, "直连", BadgeKind.BLUE)
                nameFlow.addView(badge, flowParams())
            } else if (x.available) {
                val badge = TextView(activity)
                styleBadge(badge, "${x.latencyMs} ms", BadgeKind.GREEN)
                nameFlow.addView(badge, flowParams())
            } else {
                val badge = TextView(activity)
                styleBadge(badge, "不可用", BadgeKind.RED)
                nameFlow.addView(badge, flowParams())
            }
            item.addView(nameFlow, linearParams(MATCH, WRAP))

            val urlView = activity.textView(x.url, 10f, Palette.MUTED, mono = true, lineSpacingMult = 1.45f).apply {
                breakStrategy = Layout.BREAK_STRATEGY_SIMPLE
                hyphenationFrequency = Layout.HYPHENATION_FREQUENCY_NONE
            }
            item.addView(urlView, linearParams(MATCH, WRAP, top = activity.dp(2)))

            val actionRow = LinearLayout(activity).apply {
                orientation = LinearLayout.HORIZONTAL
                gravity = Gravity.CENTER_VERTICAL
            }
            val copyBtn = makeButton("复制", ButtonKind.GHOST, ButtonSize.SM, R.drawable.ic_copy)
            copyBtn.setOnClickListener {
                copyToClipboard("GitHubGreen", x.url)
                showToast("已复制加速链接", x.url, "info", 2600L)
            }
            actionRow.addView(copyBtn, linearParams(0, WRAP, 1f))
            val dlBtn = makeButton("下载", ButtonKind.SECONDARY, ButtonSize.SM, R.drawable.ic_download)
            dlBtn.isEnabled = !unavailable
            dlBtn.alpha = if (unavailable) 0.5f else 1f
            dlBtn.setOnClickListener {
                if (unavailable) return@setOnClickListener
                val err = Engine.startDownload(c.input, if (x.direct) "direct" else x.mirrorId)
                if (err.isNotEmpty()) showToast("无法开始下载", err, "error")
                pollAfter(180L)
            }
            actionRow.addView(dlBtn, linearParams(0, WRAP, 1f, left = activity.dp(6)))
            item.addView(actionRow, linearParams(MATCH, WRAP, top = activity.dp(6)))

            convertLinks.addView(
                item,
                linearParams(
                    MATCH,
                    WRAP,
                    bottom = if (index == c.candidates.lastIndex) 0 else activity.dp(6),
                ),
            )
        }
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
        renderMirrors(d)
        renderDownloads(d)
        renderSettings(d)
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
        val mirrors = d.optJSONArray("mirrors") ?: JSONArray()
        if (mirrors.length() > 0) {
            var okCount = 0
            for (i in 0 until mirrors.length()) {
                if (mirrors.optJSONObject(i)?.optBoolean("ok") == true) okCount += 1
            }
            metricMirrors.text = "$okCount / ${mirrors.length()}"
        } else {
            metricMirrors.text = "--"
        }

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

    private fun renderMirrors(d: JSONObject) {
        val mirrors = d.optJSONArray("mirrors") ?: JSONArray()
        var avail = 0
        for (i in 0 until mirrors.length()) {
            if (mirrors.optJSONObject(i)?.optBoolean("ok") == true) avail += 1
        }
        styleBadge(
            mirrorBadge,
            "$avail / ${mirrors.length()} 可用",
            if (avail > 0) BadgeKind.GREEN else BadgeKind.WARN,
        )
        val sig = mirrors.toString()
        if (sig != mirrorsSig) {
            mirrorsSig = sig
            rebuildMirrorChips(mirrors)
        }
    }

    private fun rebuildMirrorChips(mirrors: JSONArray) {
        mirrorChips.removeAllViews()
        if (mirrors.length() == 0) {
            mirrorChips.addView(
                activity.textView("暂无镜像配置", 12f, Palette.MUTED),
                flowParams(),
            )
            return
        }
        for (i in 0 until mirrors.length()) {
            val m = mirrors.optJSONObject(i) ?: continue
            val testedAt = m.optLong("testedAt")
            val ok = m.optBoolean("ok")
            val latency = m.optLong("latencyMs")
            val dotColor: Int
            val valueText: String
            val valueColor: Int
            if (testedAt == 0L) {
                dotColor = Palette.MUTED_DOT
                valueText = "未检测"
                valueColor = Palette.FAINT
            } else if (ok) {
                dotColor = Palette.ACCENT
                valueText = "$latency ms"
                valueColor = Palette.ACCENT3
            } else {
                dotColor = Palette.DANGER
                valueText = "不可用"
                valueColor = 0xFFFCA5A5.toInt()
            }
            val chip = LinearLayout(activity).apply {
                orientation = LinearLayout.HORIZONTAL
                gravity = Gravity.CENTER_VERTICAL
                setPadding(activity.dp(7), activity.dp(3), activity.dp(7), activity.dp(3))
                background = activity.shape(
                    fill = Color.argb(6, 255, 255, 255),
                    radiusDp = 999f,
                    strokeColor = Palette.BORDER,
                    strokeDp = 1f,
                )
                contentDescription = m.optString("template") +
                    if (m.optString("error").isNotEmpty()) " · ${m.optString("error")}" else ""
            }
            val dot = DotView(activity).apply { setColors(dotColor) }
            chip.addView(dot, linearParams(activity.dp(6), activity.dp(6), right = activity.dp(4)))
            val name = activity.textView(
                m.optString("name") + if (m.optBoolean("builtin")) "" else " · 自定义",
                10.5f,
                Palette.TEXT2,
            ).apply {
                setSingleLine(true)
                ellipsize = android.text.TextUtils.TruncateAt.END
                maxWidth = activity.dp(120)
            }
            chip.addView(name, linearParams(WRAP, WRAP))
            val value = activity.textView(valueText, 10f, valueColor, mono = true).apply {
                setSingleLine(true)
            }
            chip.addView(value, linearParams(WRAP, WRAP, left = activity.dp(4)))
            mirrorChips.addView(chip, flowParams())
        }
    }

    private fun renderDownloads(d: JSONObject) {
        val tasks = d.optJSONArray("downloads") ?: JSONArray()
        if (tasks.length() == 0) {
            downloadList.removeAllViews()
            downloadRows.clear()
            downloadsStructSig = null
            downloadsEmpty.visibility = View.VISIBLE
            return
        }
        downloadsEmpty.visibility = View.GONE
        val struct = StringBuilder()
        for (i in 0 until tasks.length()) {
            val t = tasks.optJSONObject(i) ?: continue
            struct.append(t.optString("id")).append('|')
                .append(t.optString("filename")).append('|')
                .append(t.optString("status")).append('|')
                .append(t.optString("source")).append('|')
                .append(t.optString("error")).append('\n')
        }
        val sig = struct.toString()
        if (sig != downloadsStructSig) {
            downloadsStructSig = sig
            rebuildDownloads(tasks)
        } else {
            for (i in 0 until tasks.length()) {
                val t = tasks.optJSONObject(i) ?: continue
                downloadRows[t.optString("id")]?.let { updateDownloadRow(it, t) }
            }
        }
    }

    private fun updateDownloadRow(row: DownloadRow, t: JSONObject) {
        val status = t.optString("status")
        val isDone = status == "done"
        val isDownloading = status == "downloading"
        val total = t.optLong("total")
        val done = t.optLong("done")
        val speed = t.optLong("speed")
        val percent = if (isDone) {
            1f
        } else if (total > 0) {
            (done.toFloat() / total).coerceIn(0f, 1f)
        } else {
            0f
        }
        row.bar.setIndeterminate(isDownloading && total <= 0)
        row.bar.setProgress(percent)
        val amount = if (total > 0) "${fmtBytes(done)} / ${fmtBytes(total)}" else fmtBytes(done)
        val speedText = if (isDownloading && speed > 0) " · ${fmtRate(speed)}" else ""
        row.amount.setTextIfChanged("$amount$speedText")
        row.hint.setTextIfChanged(
            when {
                isDone -> "可点「打开」查看"
                isDownloading -> "保持应用运行"
                else -> ""
            },
        )
    }

    private fun rebuildDownloads(tasks: JSONArray) {
        downloadList.removeAllViews()
        downloadRows.clear()
        for (i in 0 until tasks.length()) {
            val t = tasks.optJSONObject(i) ?: continue
            if (downloadList.childCount > 0) {
                val divider = View(activity).apply { setBackgroundColor(Palette.DIVIDER) }
                downloadList.addView(divider, linearParams(MATCH, activity.dp(1)))
            }
            val id = t.optString("id")
            val filename = t.optString("filename").ifEmpty { "github-download" }
            val status = t.optString("status")
            val isDone = status == "done"
            val isFailed = status == "failed"
            val isCanceled = status == "canceled"
            val isDownloading = status == "downloading"
            val total = t.optLong("total")
            val done = t.optLong("done")
            val speed = t.optLong("speed")
            val percent = if (isDone) 100f else if (total > 0) (done.toFloat() / total * 100f).coerceIn(0f, 100f) else 0f
            val indeterminate = isDownloading && total <= 0

            val item = LinearLayout(activity).apply {
                orientation = LinearLayout.VERTICAL
                setPadding(0, activity.dp(9), 0, activity.dp(10))
            }

            val top = LinearLayout(activity).apply {
                orientation = LinearLayout.HORIZONTAL
                gravity = Gravity.TOP
            }
            val main = LinearLayout(activity).apply {
                orientation = LinearLayout.VERTICAL
            }
            main.addView(
                activity.textView(filename, 12.5f, Palette.TEXT, medium = true).apply {
                    setLineSpacing(0f, 1.35f)
                },
                linearParams(MATCH, WRAP),
            )
            val sourceText = t.optString("source")
            val source = when {
                sourceText.isNotEmpty() -> "通道 $sourceText"
                isDownloading -> "正在选择通道…"
                else -> "未分配通道"
            }
            val subText = source + if (isDone) " · 已保存到 系统「下载/GitHubGreen」" else ""
            main.addView(
                activity.textView(subText, 10.5f, Palette.FAINT, lineSpacingMult = 1.45f),
                linearParams(MATCH, WRAP, top = activity.dp(1)),
            )
            top.addView(main, linearParams(0, WRAP, 1f, right = activity.dp(8)))

            val side = LinearLayout(activity).apply {
                orientation = LinearLayout.VERTICAL
                gravity = Gravity.END
            }
            val badge = TextView(activity)
            when {
                isDownloading -> styleBadge(badge, "下载中", BadgeKind.BLUE)
                isDone -> styleBadge(badge, "已完成", BadgeKind.GREEN, R.drawable.ic_check)
                isFailed -> styleBadge(badge, "失败", BadgeKind.RED)
                else -> styleBadge(badge, "已取消", BadgeKind.DEFAULT)
            }
            side.addView(badge, linearParams(WRAP, WRAP))

            val actions = LinearLayout(activity).apply {
                orientation = LinearLayout.HORIZONTAL
                gravity = Gravity.END or Gravity.CENTER_VERTICAL
            }
            when {
                isDownloading -> {
                    val cancel = makeButton("取消", ButtonKind.GHOST, ButtonSize.XS, R.drawable.ic_x)
                    cancel.setOnClickListener {
                        Engine.cancelDownload(id)
                        pollAfter(180L)
                    }
                    actions.addView(cancel, linearParams(WRAP, WRAP))
                }
                isFailed || isCanceled -> {
                    val retry = makeButton("重试", ButtonKind.SECONDARY, ButtonSize.XS, R.drawable.ic_rotate)
                    retry.setOnClickListener {
                        val err = Engine.retryDownload(id)
                        if (err.isNotEmpty()) showToast("无法重试", err, "error")
                        pollAfter(180L)
                    }
                    actions.addView(retry, linearParams(WRAP, WRAP))
                    val remove = makeIconButton(
                        R.drawable.ic_trash,
                        0xFFFCA5A5.toInt(),
                        "移除任务",
                    )
                    remove.setOnClickListener {
                        Engine.removeDownload(id)
                        pollAfter(180L)
                    }
                    actions.addView(remove, linearParams(activity.dp(32), activity.dp(32), left = activity.dp(5)))
                }
                else -> {
                    val open = makeButton("打开", ButtonKind.SECONDARY, ButtonSize.XS, R.drawable.ic_folder)
                    open.setOnClickListener {
                        val err = Engine.openDownload(id)
                        if (err.isNotEmpty()) showToast("无法打开文件", err, "warn")
                    }
                    actions.addView(open, linearParams(WRAP, WRAP))
                    val remove = makeIconButton(
                        R.drawable.ic_trash,
                        0xFFFCA5A5.toInt(),
                        "移除记录（不删除文件）",
                    )
                    remove.setOnClickListener {
                        Engine.removeDownload(id)
                        pollAfter(180L)
                    }
                    actions.addView(remove, linearParams(activity.dp(32), activity.dp(32), left = activity.dp(5)))
                }
            }
            side.addView(actions, linearParams(WRAP, WRAP, top = activity.dp(5)))
            top.addView(side, linearParams(WRAP, WRAP))
            item.addView(top, linearParams(MATCH, WRAP))

            val progressWrap = LinearLayout(activity).apply {
                orientation = LinearLayout.VERTICAL
            }
            val bar = BarView(activity).apply {
                if (isDone) {
                    setBarColors(intArrayOf(0xFF16A34A.toInt(), 0xFF34D399.toInt()))
                } else if (isFailed) {
                    setBarColors(intArrayOf(0xFFB91C1C.toInt(), 0xFFF87171.toInt()))
                }
                setProgress(percent / 100f)
                if (indeterminate) setIndeterminate(true)
            }
            progressWrap.addView(bar, linearParams(MATCH, activity.dp(5)))

            val metaRow = LinearLayout(activity).apply {
                orientation = LinearLayout.HORIZONTAL
                gravity = Gravity.CENTER_VERTICAL
            }
            val amount = if (total > 0) "${fmtBytes(done)} / ${fmtBytes(total)}" else fmtBytes(done)
            val speedText = if (isDownloading && speed > 0) " · ${fmtRate(speed)}" else ""
            val amountView = activity.textView("$amount$speedText", 10.5f, Palette.MUTED, mono = true)
            metaRow.addView(amountView, linearParams(0, WRAP, 1f, right = activity.dp(10)))
            val hintText = when {
                isDone -> "可点「打开」查看"
                isDownloading -> "保持应用运行"
                else -> ""
            }
            val hintView = activity.textView(hintText, 10.5f, Palette.MUTED).apply {
                gravity = Gravity.END
            }
            metaRow.addView(hintView, linearParams(WRAP, WRAP))
            progressWrap.addView(metaRow, linearParams(MATCH, WRAP, top = activity.dp(5)))

            if (isFailed && t.optString("error").isNotEmpty()) {
                progressWrap.addView(
                    activity.textView(t.optString("error"), 11f, 0xFFFCA5A5.toInt(), lineSpacingMult = 1.5f),
                    linearParams(MATCH, WRAP, top = activity.dp(5)),
                )
            }
            item.addView(progressWrap, linearParams(MATCH, WRAP, top = activity.dp(7)))

            val row = DownloadRow(bar, amountView, hintView)
            downloadRows[id] = row
            updateDownloadRow(row, t)
            downloadList.addView(item, linearParams(MATCH, WRAP))
        }
    }

    private fun renderSettings(d: JSONObject) {
        val custom = d.optJSONArray("customMirrors") ?: JSONArray()
        val sig = custom.toString()
        if (!settingsDirty && sig != settingsFormSig) {
            settingsFormSig = sig
            suppressMirrorWatcher = true
            mirrorsInput.setText(custom.strings().joinToString("\n"))
            suppressMirrorWatcher = false
        }
    }

    private fun renderUpdate(d: JSONObject) {
        val u = d.optJSONObject("update") ?: JSONObject()
        val show = u.optBoolean("hasUpdate") && u.optString("apkUrl").isNotEmpty()
        updateNotice.visibility = if (show) View.VISIBLE else View.GONE
        if (!show) {
            activity.clearAutoInstallGuard()
            return
        }

        val st = u.optString("state", "available").ifEmpty { "available" }
        val pct = u.optInt("progress", 0).coerceIn(0, 100)
        val total = u.optLong("total")
        val done = u.optLong("done")
        val speed = u.optLong("speed")

        if (st == "ready") {
            updateTitle.setTextIfChanged("新版本 v${u.optString("latestVersion")} 已下载，准备自动安装")
        } else {
            updateTitle.setTextIfChanged(
                "发现新版本 v${u.optString("latestVersion")}（当前 v${u.optString("currentVersion")}）",
            )
        }
        val desc = when (st) {
            "downloading" -> {
                val amount = if (total > 0) "${fmtBytes(done)} / ${fmtBytes(total)}" else fmtBytes(done)
                "正在自动下载更新包… $amount" + if (speed > 0) " · ${fmtRate(speed)}" else ""
            }
            "verifying" -> "下载完成，正在校验 SHA-256…"
            "ready" -> "更新包已下载并通过校验，正在自动调起系统安装界面；若未自动弹出，可点击「立即安装」。"
            "error" -> "自动更新失败：${u.optString("error").ifEmpty { "请稍后重试" }}；可点击「重试更新」重新下载。"
            else -> "将自动下载 APK 并校验 SHA-256，随后自动调起系统安装界面；同签名覆盖升级会保留数据与设置。"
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
            else -> "下载更新"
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
            activity.maybeAutoInstallUpdate(u.optString("latestVersion"))
        } else {
            activity.clearAutoInstallGuard()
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
