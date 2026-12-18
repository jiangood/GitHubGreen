package com.githubgreen.app

import org.json.JSONObject
import java.io.File
import java.io.FileOutputStream
import java.io.IOException
import java.net.HttpURLConnection
import java.net.URL
import java.security.MessageDigest
import java.util.concurrent.atomic.AtomicBoolean

data class UpdateInfo(
    val latestVersion: String = "",
    val releaseUrl: String = "",
    val apkUrl: String = "",
    val apkName: String = "",
    val checksumsUrl: String = "",
    val checksumsApiUrl: String = "",
    val notes: String = "",
    val hasUpdate: Boolean = false,
    /** idle | available | downloading | verifying | ready | error */
    val state: String = "idle",
    val progress: Int = 0,
    val done: Long = 0,
    val total: Long = 0,
    val speed: Long = 0,
    val error: String = "",
)

private val updateChecking = AtomicBoolean(false)
private val updateDownloading = AtomicBoolean(false)

private fun versionParts(v: String): Triple<Int, Int, Int> {
    val core = v.trim().removePrefix("v").substringBefore('-').substringBefore('+')
    val p = core.split('.')
    fun n(i: Int) = p.getOrNull(i)?.toIntOrNull() ?: 0
    return Triple(n(0), n(1), n(2))
}

private fun isNewer(latest: String, current: String): Boolean {
    val (lm, ln, lp) = versionParts(latest)
    val (cm, cn, cp) = versionParts(current)
    return when { lm != cm -> lm > cm; ln != cn -> ln > cn; else -> lp > cp }
}

internal fun Engine.updateJson(): JSONObject = JSONObject().apply {
    val u = updateInfo
    put("latestVersion", u.latestVersion)
    put("hasUpdate", u.hasUpdate)
    put("releaseUrl", u.releaseUrl)
    put("apkUrl", u.apkUrl)
    put("apkName", u.apkName)
    put("notes", u.notes)
    put("state", u.state)
    put("progress", u.progress)
    put("done", u.done)
    put("total", u.total)
    put("speed", u.speed)
    put("error", u.error)
    put("currentVersion", VERSION)
}

internal fun Engine.updateApkFile(apkName: String): File =
    File(appContext!!.filesDir, "updates/$apkName")

private fun Engine.updatesDir(): File = File(appContext!!.filesDir, "updates")

private fun updateConnection(url: String, accept: String? = null): HttpURLConnection =
    (URL(url).openConnection() as HttpURLConnection).apply {
        instanceFollowRedirects = true
        connectTimeout = 10000
        readTimeout = 20000
        requestMethod = "GET"
        setRequestProperty("User-Agent", "GitHubGreen/${Engine.VERSION} Android")
        setRequestProperty("Accept-Encoding", "identity")
        if (!accept.isNullOrEmpty()) setRequestProperty("Accept", accept)
    }

private fun updateCandidates(url: String): List<Pair<String, String>> {
    if (url.isEmpty()) return emptyList()
    return listOf("直连" to url)
}

private fun sanitizeFilename(input: String): String {
    var name = input.trim().map { ch ->
        if (ch.code < 32 || ch.code == 127 || ch in "<>:\"/\\|?*") '_' else ch
    }.joinToString("").trim().trimEnd('.', ' ')
    if (name.isEmpty() || name == "." || name == "..") return "github-download"
    if (name.length > 120) {
        val dot = name.lastIndexOf('.')
        val ext = if (dot > 0 && name.length - dot <= 12) name.substring(dot) else ""
        name = name.substring(0, 120 - ext.length) + ext
    }
    val base = name.substringBefore('.').uppercase()
    if (base in setOf("CON", "PRN", "AUX", "NUL") || Regex("^(COM|LPT)[1-9]$").matches(base)) name = "_$name"
    return name
}

private fun fetchUpdateText(url: String, apiAsset: Boolean): String {
    val conn = updateConnection(url, if (apiAsset) "application/octet-stream" else null)
    try {
        val code = conn.responseCode
        if (code != 200 && code != 206) throw IOException("HTTP $code")
        conn.inputStream.bufferedReader(Charsets.UTF_8).use { return it.readText() }
    } finally {
        runCatching { conn.disconnect() }
    }
}

private fun parseChecksum(sumsText: String, apkName: String): String? {
    for (rawLine in sumsText.lineSequence()) {
        val parts = rawLine.trim().split(Regex("\\s+"))
        if (parts.size >= 2 && parts[1].trimStart('*') == apkName && parts[0].length == 64) {
            return parts[0].lowercase()
        }
    }
    return null
}

private fun Engine.fetchExpectedChecksum(info: UpdateInfo): String {
    var last: Throwable? = null
    if (info.checksumsApiUrl.isNotEmpty()) {
        try {
            val text = fetchUpdateText(info.checksumsApiUrl, apiAsset = true)
            parseChecksum(text, info.apkName)?.let { return it }
            last = IOException("SHA256SUMS.txt 中没有 ${info.apkName} 的校验值")
        } catch (t: Throwable) {
            last = t
        }
    }
    for ((_, url) in updateCandidates(info.checksumsUrl)) {
        try {
            val text = fetchUpdateText(url, apiAsset = false)
            parseChecksum(text, info.apkName)?.let { return it }
            last = IOException("SHA256SUMS.txt 中没有 ${info.apkName} 的校验值")
        } catch (t: Throwable) {
            last = t
        }
    }
    throw IOException("无法获取更新校验信息：${shortError(last)}")
}

private fun sha256Hex(file: File): String {
    val md = MessageDigest.getInstance("SHA-256")
    file.inputStream().use { input ->
        val buf = ByteArray(64 * 1024)
        while (true) {
            val n = input.read(buf)
            if (n < 0) break
            md.update(buf, 0, n)
        }
    }
    return md.digest().joinToString("") { "%02x".format(it) }
}

private fun Engine.downloadApkFile(url: String, part: File, info: UpdateInfo) {
    val conn = updateConnection(url)
    try {
        val code = conn.responseCode
        if (code != 200 && code != 206) throw IOException("HTTP $code")
        val total = conn.contentLengthLong.takeIf { it > 0 } ?: 0L
        var done = 0L
        var lastTick = System.currentTimeMillis()
        var lastDone = 0L
        var lastPublish = 0L
        var speed = 0L
        conn.inputStream.use { input ->
            FileOutputStream(part).use { output ->
                val buf = ByteArray(64 * 1024)
                while (true) {
                    val n = input.read(buf)
                    if (n < 0) break
                    output.write(buf, 0, n)
                    done += n
                    val now = System.currentTimeMillis()
                    if (now - lastTick >= 400) {
                        speed = ((done - lastDone) * 1000L) / maxOf(1L, now - lastTick)
                        lastTick = now
                        lastDone = done
                    }
                    if (now - lastPublish >= 200 || (total > 0 && done >= total)) {
                        lastPublish = now
                        val pct = if (total > 0) ((done * 100L) / total).toInt().coerceIn(0, 100) else 0
                        updateInfo = updateInfo.copy(
                            state = "downloading",
                            progress = pct,
                            done = done,
                            total = total,
                            speed = speed,
                            error = "",
                        )
                    }
                }
            }
        }
        if (total > 0 && done != total) throw IOException("下载不完整（$done/$total 字节）")
        updateInfo = updateInfo.copy(
            state = "downloading",
            progress = 100,
            done = done,
            total = if (total > 0) total else done,
            speed = 0,
        )
    } finally {
        runCatching { conn.disconnect() }
    }
}

private const val UPDATE_CHECK_INTERVAL_MS = 6L * 60L * 60L * 1000L

internal fun Engine.checkForUpdateIfDue() {
    val now = System.currentTimeMillis()
    if (now - lastUpdateCheckAt < UPDATE_CHECK_INTERVAL_MS) return
    checkForUpdate()
}

internal fun Engine.checkForUpdate() {
    val currentState = updateInfo.state
    if (currentState == "downloading" || currentState == "verifying" || currentState == "ready") return
    if (!updateChecking.compareAndSet(false, true)) return
    lastUpdateCheckAt = System.currentTimeMillis()
    io.execute {
        try {
            val conn = updateConnection(
                "https://api.github.com/repos/$GITHUB_REPOSITORY/releases/latest",
                "application/vnd.github+json",
            )
            try {
                conn.readTimeout = 9000
                if (conn.responseCode != 200) throw IOException("HTTP ${conn.responseCode}")
                val body = conn.inputStream.bufferedReader(Charsets.UTF_8).use { it.readText() }
                val root = JSONObject(body)
                val latest = root.optString("tag_name", "").trim().removePrefix("v")
                if (latest.isEmpty()) throw IOException("无版本信息")
                val assets = root.optJSONArray("assets")?.objects() ?: emptyList()
                val apk = assets.firstOrNull { it.optString("name", "").endsWith("-android.apk") }
                val sums = assets.firstOrNull { it.optString("name", "") == "SHA256SUMS.txt" }
                val rawName = apk?.optString("name", "") ?: ""
                val apkName = if (rawName.isNotEmpty() && File(rawName).name == rawName) rawName else sanitizeFilename(rawName)
                val apkUrl = apk?.optString("browser_download_url", "") ?: ""
                val newer = apkUrl.isNotEmpty() && apkName.isNotEmpty() && isNewer(latest, VERSION)
                val existing = if (newer) updateApkFile(apkName).takeIf { it.isFile && it.length() > 0 } else null
                if (!newer) {
                    runCatching { updatesDir().listFiles()?.forEach { it.delete() } }
                }
                updateInfo = UpdateInfo(
                    latestVersion = latest,
                    releaseUrl = root.optString("html_url", ""),
                    apkUrl = apkUrl,
                    apkName = apkName,
                    checksumsUrl = sums?.optString("browser_download_url", "") ?: "",
                    checksumsApiUrl = sums?.optString("url", "") ?: "",
                    notes = root.optString("body", ""),
                    hasUpdate = newer,
                    state = when {
                        !newer -> "idle"
                        existing != null -> "ready"
                        else -> "available"
                    },
                    progress = if (existing != null) 100 else 0,
                    done = existing?.length() ?: 0,
                    total = existing?.length() ?: 0,
                )
                if (newer && existing == null) {
                    val err = startUpdateDownload()
                    if (err.isNotEmpty()) {
                        emitEvent("无法自动下载更新", err, "warn")
                    }
                }
            } finally {
                runCatching { conn.disconnect() }
            }
        } catch (_: Throwable) {
            // Silent on startup/background check; UI keeps working without update info.
        } finally {
            updateChecking.set(false)
        }
    }
}

internal fun Engine.startUpdateDownload(): String {
    val info = updateInfo
    if (!info.hasUpdate || info.apkUrl.isEmpty() || info.apkName.isEmpty()) return "当前没有可用更新"
    if (info.state == "ready") return ""
    if (info.state == "downloading" || info.state == "verifying") return ""
    if (info.checksumsApiUrl.isEmpty() && info.checksumsUrl.isEmpty()) return "缺少更新校验信息，无法安全更新"
    if (!updateDownloading.compareAndSet(false, true)) return ""
    updateInfo = info.copy(state = "downloading", progress = 0, done = 0, total = 0, speed = 0, error = "")
    io.execute {
        val dir = updatesDir()
        val part = File(dir, "${info.apkName}.part")
        try {
            dir.mkdirs()
            runCatching {
                dir.listFiles()?.forEach { f ->
                    if (f.name != info.apkName && f.name != part.name) f.delete()
                }
            }
            part.delete()
            val expected = fetchExpectedChecksum(info)
            val candidates = updateCandidates(info.apkUrl)
            if (candidates.isEmpty()) throw IOException("没有可用更新下载地址")
            var last: Throwable? = null
            var downloaded = false
            for ((name, url) in candidates) {
                try {
                    updateInfo = updateInfo.copy(state = "downloading", progress = 0, done = 0, total = 0, speed = 0, error = "")
                    downloadApkFile(url, part, info)
                    downloaded = true
                    break
                } catch (t: Throwable) {
                    last = t
                    runCatching { part.delete() }
                }
            }
            if (!downloaded) throw last ?: IOException("没有可用下载通道")
            val size = part.length()
            updateInfo = updateInfo.copy(state = "verifying", progress = 100, done = size, total = size, speed = 0)
            val actual = sha256Hex(part)
            if (!actual.equals(expected, ignoreCase = true)) {
                throw IOException("SHA-256 校验失败（期望 ${expected.take(12)}…，实际 ${actual.take(12)}…）")
            }
            val target = updateApkFile(info.apkName)
            if (target.exists()) target.delete()
            if (!part.renameTo(target)) {
                part.copyTo(target, overwrite = true)
                part.delete()
            }
            val readySize = target.length()
            updateInfo = updateInfo.copy(
                state = "ready",
                progress = 100,
                done = readySize,
                total = readySize,
                speed = 0,
                error = "",
            )
            emitEvent("更新包已下载并校验", "v${info.latestVersion} 已准备就绪，点击「立即安装」完成覆盖升级，数据与设置会保留。", "success")
        } catch (t: Throwable) {
            runCatching { part.delete() }
            val msg = shortError(t)
            updateInfo = updateInfo.copy(state = "error", progress = 0, speed = 0, error = msg)
            emitEvent("更新下载失败", msg, "error")
        } finally {
            updateDownloading.set(false)
        }
    }
    return ""
}

internal const val GITHUB_REPOSITORY = "jiangood/GitHubGreen"
