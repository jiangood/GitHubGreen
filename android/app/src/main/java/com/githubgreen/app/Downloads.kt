package com.githubgreen.app

import android.content.ContentValues
import android.content.Intent
import android.net.Uri
import android.os.Environment
import android.provider.MediaStore
import java.io.IOException
import java.io.InputStream
import java.io.OutputStream
import java.net.HttpURLConnection
import java.net.URL
import java.net.URLConnection
import java.net.URLDecoder
import java.util.UUID
import java.util.concurrent.atomic.AtomicBoolean

private data class DlCandidate(val url: String, val name: String)

internal fun normalizeUserUrl(rawInput: String): String {
    var raw = rawInput.trim().trim('"', '\'')
    if (raw.isEmpty()) throw IllegalArgumentException("请输入 GitHub 链接")
    if (!raw.contains("://")) raw = "https://$raw"
    val url = try { URL(raw) } catch (_: Exception) { throw IllegalArgumentException("链接格式不正确") }
    if (url.protocol != "http" && url.protocol != "https") throw IllegalArgumentException("仅支持 http/https 链接")
    if (url.host.isNullOrEmpty()) throw IllegalArgumentException("链接格式不正确")
    if (url.userInfo != null) throw IllegalArgumentException("请勿在链接中包含账号或 Token")
    return url.toString()
}

internal fun isGitHubHost(host: String): Boolean {
    val h = host.lowercase().trimEnd('.')
    return h == "github.com" || h == "www.github.com" || h.endsWith(".github.com") || h.endsWith(".githubusercontent.com")
}

internal fun sanitizeFilename(input: String): String {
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

internal fun filenameFromUrl(canonicalUrl: String): String {
    val path = runCatching { URL(canonicalUrl).path }.getOrDefault("")
    if (path.isEmpty() || path.endsWith("/")) return "github-download"
    val seg = path.substringAfterLast('/')
    val decoded = runCatching { URLDecoder.decode(seg.replace("+", "%2B"), "UTF-8") }.getOrDefault(seg)
    return sanitizeFilename(decoded)
}

private fun buildDownloadCandidates(rawUrl: String, choice: String, mirrors: List<Mirror>): List<DlCandidate> {
    val direct = DlCandidate(rawUrl, "直连")
    val host = runCatching { URL(rawUrl).host }.getOrNull() ?: ""
    if (host.isEmpty() || !isGitHubHost(host) || choice == "direct") return listOf(direct)
    val ordered = if (choice == "auto") {
        mirrors.filter { it.ok }.sortedBy { it.latencyMs }
    } else {
        mirrors.filter { it.id == choice }
    }
    return ordered.map { DlCandidate(it.template.replace("{url}", rawUrl), it.name) } + direct
}

internal fun Engine.startDownload(rawInput: String, mirrorInput: String): String {
    val raw = try { normalizeUserUrl(rawInput) } catch (t: Throwable) { return t.message ?: "链接无效" }
    val choice = mirrorInput.ifEmpty { "auto" }
    val mirrorsSnap = synchronized(lock) { mirrors.toList() }
    if (choice != "auto" && choice != "direct" && mirrorsSnap.none { it.id == choice }) return "所选下载镜像不存在"
    val task = DownloadTask(
        id = "dl-" + System.currentTimeMillis().toString(36) + "-" + UUID.randomUUID().toString().take(6),
        url = raw,
        mirrorChoice = choice,
        filename = filenameFromUrl(raw),
    )
    synchronized(lock) { downloads.add(0, task) }
    cancelFlags[task.id] = AtomicBoolean(false)
    val detail = when (choice) {
        "auto" -> "自动选择最快可用镜像"
        "direct" -> "GitHub 直连"
        else -> "指定镜像"
    }
    emitEvent("已开始下载", "${task.filename} · $detail", "success")
    io.execute { executeDownload(task.id) }
    return ""
}

private fun executeDownload(taskId: String) {
    val flag = Engine.cancelFlags[taskId] ?: AtomicBoolean(false)
    var raw = ""
    var choice = "auto"
    synchronized(Engine.lock) {
        val t = Engine.downloads.firstOrNull { it.id == taskId } ?: return
        raw = t.url
        choice = t.mirrorChoice
    }
    val mirrorsSnap = synchronized(Engine.lock) { Engine.mirrors.toList() }
    val candidates = buildDownloadCandidates(raw, choice, mirrorsSnap)
    val errors = ArrayList<String>()
    for (cand in candidates) {
        if (flag.get()) {
            markCanceled(taskId)
            return
        }
        synchronized(Engine.lock) {
            Engine.downloads.firstOrNull { it.id == taskId }?.let {
                it.source = cand.name
                it.sourceUrl = cand.url
                it.total = 0
                it.done = 0
                it.speed = 0
            }
        }
        try {
            downloadOnce(taskId, cand, flag)
            finishTask(taskId, true, "")
            return
        } catch (t: Throwable) {
            if (flag.get()) {
                markCanceled(taskId)
                return
            }
            errors.add(cand.name + ": " + shortError(t))
        }
    }
    val last = errors.lastOrNull() ?: "没有可用通道"
    finishTask(taskId, false, "下载失败（${if (last.length > 150) last.take(150) + "…" else last}）")
}

private fun downloadOnce(taskId: String, cand: DlCandidate, flag: AtomicBoolean) {
    val initial = synchronized(Engine.lock) {
        Engine.downloads.firstOrNull { it.id == taskId } ?: return
    }
    val resolver = Engine.appContext!!.contentResolver
    var conn: HttpURLConnection? = null
    var uri: Uri? = null
    var input: InputStream? = null
    var out: OutputStream? = null
    var success = false
    try {
        val url = URL(cand.url)
        conn = (url.openConnection() as HttpURLConnection).apply {
            instanceFollowRedirects = true
            connectTimeout = 15000
            readTimeout = 30000
            requestMethod = "GET"
            setRequestProperty("User-Agent", "GitHubGreen/${Engine.VERSION} Android")
            setRequestProperty("Accept-Encoding", "identity")
        }
        Engine.activeConns[taskId] = conn
        val code = conn.responseCode
        if (code != 200 && code != 206) throw IOException("HTTP $code")
        val contentLength = conn.contentLengthLong.let { if (it > 0) it else 0L }
        val mime = conn.contentType?.substringBefore(';')?.trim()?.takeIf { it.isNotEmpty() }
            ?: URLConnection.guessContentTypeFromName(initial.filename)
            ?: "application/octet-stream"
        val values = ContentValues().apply {
            put(MediaStore.Downloads.DISPLAY_NAME, initial.filename)
            put(MediaStore.Downloads.MIME_TYPE, mime)
            put(MediaStore.Downloads.RELATIVE_PATH, Environment.DIRECTORY_DOWNLOADS + "/GitHubGreen")
            put(MediaStore.Downloads.IS_PENDING, 1)
        }
        uri = resolver.insert(MediaStore.Downloads.EXTERNAL_CONTENT_URI, values) ?: throw IOException("无法创建下载文件")
        out = resolver.openOutputStream(uri) ?: throw IOException("无法写入下载文件")
        input = conn.inputStream
        synchronized(Engine.lock) {
            Engine.downloads.firstOrNull { it.id == taskId }?.let {
                it.total = contentLength
                it.done = 0
                it.speed = 0
                it.uri = uri.toString()
                it.mime = mime
            }
        }
        val buf = ByteArray(64 * 1024)
        var done = 0L
        var lastTick = System.currentTimeMillis()
        var lastDone = 0L
        while (true) {
            if (flag.get()) throw IOException("已取消")
            val n = input.read(buf)
            if (n < 0) break
            out.write(buf, 0, n)
            done += n
            val now = System.currentTimeMillis()
            val elapsed = now - lastTick
            var speed: Long? = null
            if (elapsed >= 300) {
                speed = ((done - lastDone) * 1000L) / maxOf(1L, elapsed)
                lastTick = now
                lastDone = done
            }
            synchronized(Engine.lock) {
                Engine.downloads.firstOrNull { it.id == taskId }?.let {
                    it.done = done
                    if (speed != null) it.speed = speed
                }
            }
        }
        if (flag.get()) throw IOException("已取消")
        if (contentLength > 0 && done != contentLength) throw IOException("下载不完整（$done/$contentLength 字节）")
        runCatching { out.flush() }
        input.close(); input = null
        out.close(); out = null
        val doneValues = ContentValues().apply { put(MediaStore.Downloads.IS_PENDING, 0) }
        resolver.update(uri, doneValues, null, null)
        synchronized(Engine.lock) {
            Engine.downloads.firstOrNull { it.id == taskId }?.let {
                it.total = if (it.total > 0) it.total else done
                it.done = it.total
                it.uri = uri.toString()
                it.mime = mime
            }
        }
        success = true
    } finally {
        runCatching { input?.close() }
        runCatching { out?.close() }
        Engine.activeConns.remove(taskId)
        runCatching { conn?.disconnect() }
        if (!success && uri != null) {
            runCatching { resolver.delete(uri!!, null, null) }
        }
    }
}

private fun finishTask(taskId: String, success: Boolean, err: String) {
    var filename = "下载任务"
    var wasDone = false
    synchronized(Engine.lock) {
        val t = Engine.downloads.firstOrNull { it.id == taskId } ?: return
        filename = t.filename
        if (success) {
            t.status = "done"
            t.total = if (t.total > 0) t.total else t.done
            t.done = t.total
            t.speed = 0
            t.error = ""
            wasDone = true
        } else {
            t.status = "failed"
            t.speed = 0
            t.error = err
        }
        t.finishedAt = System.currentTimeMillis()
    }
    Engine.cancelFlags.remove(taskId)
    if (wasDone) Engine.emitEvent("下载完成", filename, "success")
    else Engine.emitEvent("下载失败", "$filename：$err", "error")
}

private fun markCanceled(taskId: String) {
    var filename = ""
    var found = false
    synchronized(Engine.lock) {
        val t = Engine.downloads.firstOrNull { it.id == taskId }
        if (t != null && t.status == "downloading") {
            t.status = "canceled"
            t.speed = 0
            t.error = ""
            t.finishedAt = System.currentTimeMillis()
            filename = t.filename
            found = true
        }
    }
    Engine.cancelFlags.remove(taskId)
    if (found) Engine.emitEvent("已取消下载", filename, "info")
}

internal fun Engine.cancelDownload(id: String): String {
    val flag = cancelFlags[id] ?: return ""
    flag.set(true)
    activeConns[id]?.let { runCatching { it.disconnect() } }
    return ""
}

internal fun Engine.retryDownload(id: String): String {
    var filename = ""
    synchronized(lock) {
        val t = downloads.firstOrNull { it.id == id } ?: return "下载任务不存在"
        if (t.status == "downloading") return "任务正在下载中"
        t.status = "downloading"
        t.total = 0
        t.done = 0
        t.speed = 0
        t.source = ""
        t.sourceUrl = ""
        t.error = ""
        t.uri = ""
        t.finishedAt = 0
        filename = t.filename
    }
    cancelFlags[id] = AtomicBoolean(false)
    io.execute { executeDownload(id) }
    emitEvent("已重新开始下载", filename, "success")
    return ""
}

internal fun Engine.removeDownload(id: String): String {
    cancelFlags[id]?.set(true)
    activeConns[id]?.let { runCatching { it.disconnect() } }
    synchronized(lock) { downloads.removeAll { it.id == id } }
    cancelFlags.remove(id)
    return ""
}

internal fun Engine.openDownload(id: String): String {
    val task = synchronized(lock) { downloads.firstOrNull { it.id == id } } ?: return "下载任务不存在"
    if (task.uri.isEmpty()) return "文件尚未下载完成"
    return try {
        val intent = Intent(Intent.ACTION_VIEW).apply {
            setDataAndType(Uri.parse(task.uri), task.mime)
            addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION or Intent.FLAG_ACTIVITY_NEW_TASK)
        }
        appContext!!.startActivity(intent)
        ""
    } catch (t: Throwable) {
        emitEvent("无法打开文件", "没有可打开此类型的应用：${task.filename}", "warn")
        shortError(t)
    }
}
