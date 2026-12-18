package com.githubgreen.app

import android.content.Context
import android.content.SharedPreferences
import android.os.Handler
import android.os.Looper
import android.provider.Settings
import org.json.JSONArray
import org.json.JSONObject
import java.net.HttpURLConnection
import java.util.concurrent.ConcurrentHashMap
import java.util.concurrent.Executors
import java.util.concurrent.TimeUnit
import java.util.concurrent.atomic.AtomicBoolean

object Engine {
    // Reflects the installed APK's versionName (set from repository VERSION or -PversionName).
    val VERSION: String
        get() = try {
            val ctx = appContext
            if (ctx == null) "2.0.0" else ctx.packageManager.getPackageInfo(ctx.packageName, 0).versionName ?: "2.0.0"
        } catch (_: Exception) {
            "2.0.0"
        }

    @Volatile
    internal var appContext: Context? = null
    internal val lock = Any()
    private val main = Handler(Looper.getMainLooper())
    internal val io = Executors.newCachedThreadPool()

    private var initialized = false
    internal var scan: ScanResult? = null
    internal var mirrors: List<Mirror> = emptyList()
    internal var customMirrors: List<String> = emptyList()
    internal var scanning = false
    internal val downloads = mutableListOf<DownloadTask>()
    internal val cancelFlags = ConcurrentHashMap<String, AtomicBoolean>()
    internal val activeConns = ConcurrentHashMap<String, HttpURLConnection>()
    internal var eventSeq = 0L
    internal var lastEvent: Event? = null
    @Volatile
    internal var updateInfo: UpdateInfo = UpdateInfo()
    @Volatile
    internal var lastUpdateCheckAt: Long = 0L

    private val prefs: SharedPreferences
        get() = appContext!!.getSharedPreferences("githubgreen", Context.MODE_PRIVATE)

    fun init(context: Context) {
        synchronized(lock) {
            if (initialized) return
            appContext = context.applicationContext
            loadLocked()
            initialized = true
        }
    }

    internal fun emitEvent(title: String, message: String, type: String) {
        synchronized(lock) {
            eventSeq += 1
            lastEvent = Event(eventSeq, title, message, type)
        }
    }

    internal fun postMain(block: () -> Unit) {
        main.post(block)
    }

    // ------------------------------ persistence ------------------------------

    private fun loadLocked() {
        val raw = prefs.getString("snapshot", null)
        if (raw.isNullOrEmpty()) {
            mirrors = buildMirrors(emptyList(), emptyList())
            return
        }
        try {
            val root = JSONObject(raw)
            customMirrors = root.optJSONArray("customMirrors")?.strings() ?: emptyList()
            val previous = root.optJSONArray("mirrors")?.objects()?.mapNotNull {
                runCatching { mirrorFromJson(it) }.getOrNull()
            } ?: emptyList()
            mirrors = buildMirrors(customMirrors, previous)
            val s = root.optJSONObject("scan")
            if (s != null) {
                scan = ScanResult(
                    at = s.long("at"),
                    durationMs = s.long("durationMs"),
                    domains = s.optJSONArray("domains")?.objects()?.mapNotNull {
                        runCatching { domainFromJson(it) }.getOrNull()
                    } ?: emptyList(),
                )
            }
        } catch (_: Throwable) {
            mirrors = buildMirrors(emptyList(), emptyList())
        }
    }

    internal fun saveSnapshotLocked() {
        try {
            val root = JSONObject()
            root.put("customMirrors", JSONArray().apply { customMirrors.forEach { put(it) } })
            root.put("mirrors", JSONArray().apply { mirrors.forEach { put(it.toJson()) } })
            val s = scan
            if (s != null) {
                root.put("scan", JSONObject().apply {
                    put("at", s.at)
                    put("durationMs", s.durationMs)
                    put("domains", JSONArray().apply { s.domains.forEach { put(it.toJson()) } })
                })
            }
            prefs.edit().putString("snapshot", root.toString()).apply()
        } catch (_: Throwable) {
            // Snapshot is best-effort; UI keeps working from in-memory state.
        }
    }

    // ------------------------------ state JSON ------------------------------

    fun stateJson(): String = synchronized(lock) {
        val root = JSONObject()
        root.put("version", VERSION)
        root.put("scanning", scanning)
        root.put("vpnRunning", GGVpnService.running)
        root.put("privateDnsOn", privateDnsOn())
        root.put("customMirrors", JSONArray().apply { customMirrors.forEach { put(it) } })

        val s = scan
        if (s != null) {
            root.put("scan", JSONObject().apply {
                put("at", s.at)
                put("durationMs", s.durationMs)
                put("domains", JSONArray().apply { s.domains.forEach { put(it.toJson()) } })
            })
        } else {
            root.put("scan", JSONObject.NULL)
        }
        root.put("mirrors", JSONArray().apply { mirrors.forEach { put(it.toJson()) } })
        root.put("downloads", JSONArray().apply { downloads.forEach { put(it.toJson()) } })
        root.put("update", updateJson())
        val ev = lastEvent
        if (ev != null) {
            root.put("event", JSONObject().apply {
                put("seq", ev.seq)
                put("title", ev.title)
                put("message", ev.message)
                put("type", ev.type)
            })
        } else {
            root.put("event", JSONObject.NULL)
        }
        root.toString()
    }

    private fun privateDnsOn(): Boolean {
        return try {
            val mode = Settings.Global.getString(appContext!!.contentResolver, "private_dns_mode")
            !mode.isNullOrBlank() && mode != "off"
        } catch (_: Throwable) {
            false
        }
    }

    // ------------------------------ scanning ------------------------------

    internal fun buildMirrorsLocked(previous: List<Mirror> = mirrors): List<Mirror> =
        buildMirrors(customMirrors.toList(), previous)

    fun hasUsableRoutes(): Boolean = synchronized(lock) {
        scan?.domains?.any { it.ok && it.ip.isNotEmpty() } == true
    }

    internal fun ipMap(): Map<String, String> = synchronized(lock) {
        val out = HashMap<String, String>()
        scan?.domains?.forEach { d ->
            if (d.ok && d.ip.isNotEmpty()) out[d.domain.lowercase()] = d.ip
        }
        val gh = out["github.com"]
        if (gh != null) out["www.github.com"] = gh
        out
    }

    fun scan(onComplete: ((Boolean) -> Unit)? = null) {
        synchronized(lock) {
            if (scanning) return
            scanning = true
        }
        io.execute {
            var ok = false
            try {
                val baseMirrors = synchronized(lock) { buildMirrors(customMirrors.toList(), emptyList()) }
                val mirrorFuture = io.submit<List<Mirror>> { checkMirrors(baseMirrors) }
                val result = performScan()
                val checked = try {
                    mirrorFuture.get(25, TimeUnit.SECONDS)
                } catch (_: Throwable) {
                    baseMirrors
                }
                synchronized(lock) {
                    scan = result
                    mirrors = applyMirrorResults(buildMirrorsLocked(), checked)
                    scanning = false
                    saveSnapshotLocked()
                }
                val okDomains = result.domains.filter { it.ok && it.ip.isNotEmpty() }
                val mOk = synchronized(lock) { mirrors.count { it.ok } }
                val mTotal = synchronized(lock) { mirrors.size }
                ok = okDomains.isNotEmpty()
                if (ok) {
                    val fastest = okDomains.minOfOrNull { it.latencyMs } ?: 0
                    emitEvent(
                        "线路优选完成",
                        "${okDomains.size}/${result.domains.size} 个域名可用 · 最快 $fastest ms · $mOk/$mTotal 个镜像可用",
                        "success",
                    )
                } else {
                    emitEvent("未找到可用线路", "所有候选 IP 均未通过验证，请检查网络后重试。", "warn")
                }
            } catch (t: Throwable) {
                synchronized(lock) { scanning = false }
                emitEvent("测速失败", shortError(t), "error")
            }
            if (onComplete != null) postMain { onComplete(ok) }
        }
    }

    fun saveCustomMirrors(text: String): String {
        try {
            val lines = text.split('\n').map { it.trim() }.filter { it.isNotEmpty() && !it.startsWith("#") }
            val out = ArrayList<String>()
            for (line in lines) {
                val normalized = normalizeMirrorTemplate(line)
                if (!out.contains(normalized)) out.add(normalized)
                if (out.size > 8) return "自定义镜像最多 8 个，请精简后再保存。"
            }
            synchronized(lock) {
                customMirrors = out
                mirrors = buildMirrorsLocked()
                saveSnapshotLocked()
            }
            scan()
            return ""
        } catch (t: Throwable) {
            return t.message ?: "镜像地址无效"
        }
    }
}
