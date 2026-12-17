package com.githubgreen.app

import org.json.JSONArray
import org.json.JSONObject

data class Candidate(val ip: String, val sources: MutableSet<String> = linkedSetOf())

data class DomainResult(
    val domain: String,
    val ip: String = "",
    val fallbackIps: List<String> = emptyList(),
    val latencyMs: Long = 0,
    val source: String = "",
    val ok: Boolean = false,
    val tlsOnly: Boolean = false,
    val attempts: Int = 0,
    val error: String = "",
)

data class SourceStatus(
    val name: String,
    val ok: Boolean,
    val count: Int,
    val latencyMs: Long,
    val error: String = "",
)

data class ScanResult(
    val at: Long,
    val durationMs: Long,
    val domains: List<DomainResult>,
)

data class Mirror(
    val id: String,
    val name: String,
    val template: String,
    val builtin: Boolean,
    val ok: Boolean = false,
    val latencyMs: Long = 0,
    val testedAt: Long = 0,
    val error: String = "",
)

data class DownloadTask(
    val id: String,
    val url: String,
    val mirrorChoice: String,
    val filename: String,
    var status: String = "downloading",
    var total: Long = 0,
    var done: Long = 0,
    var speed: Long = 0,
    var source: String = "",
    var sourceUrl: String = "",
    var error: String = "",
    val createdAt: Long = System.currentTimeMillis(),
    var finishedAt: Long = 0,
    var uri: String = "",
    var mime: String = "application/octet-stream",
)

data class Event(val seq: Long, val title: String, val message: String, val type: String)

internal fun JSONObject.str(key: String): String = if (!has(key) || isNull(key)) "" else optString(key, "")
internal fun JSONObject.strOrNull(key: String): String? = if (!has(key) || isNull(key)) null else optString(key, "")
internal fun JSONObject.long(key: String): Long = if (!has(key) || isNull(key)) 0L else optLong(key, 0L)

internal fun JSONArray.objects(): List<JSONObject> {
    val out = ArrayList<JSONObject>(length())
    for (i in 0 until length()) optJSONObject(i)?.let { out.add(it) }
    return out
}

internal fun JSONArray.strings(): List<String> {
    val out = ArrayList<String>(length())
    for (i in 0 until length()) {
        val value = optString(i, "")
        if (value.isNotEmpty()) out.add(value)
    }
    return out
}

internal fun DomainResult.toJson(): JSONObject = JSONObject().apply {
    put("domain", domain)
    put("ip", ip)
    put("latencyMs", latencyMs)
    put("source", source)
    put("ok", ok)
    if (tlsOnly) put("tlsOnly", true)
    put("attempts", attempts)
    if (error.isNotEmpty()) put("error", error)
    if (fallbackIps.isNotEmpty()) put("fallbackIps", JSONArray().apply { fallbackIps.forEach { put(it) } })
}

internal fun domainFromJson(o: JSONObject): DomainResult = DomainResult(
    domain = o.str("domain"),
    ip = o.str("ip"),
    fallbackIps = o.optJSONArray("fallbackIps")?.strings() ?: emptyList(),
    latencyMs = o.long("latencyMs"),
    source = o.str("source"),
    ok = o.optBoolean("ok", false),
    tlsOnly = o.optBoolean("tlsOnly", false),
    attempts = o.optInt("attempts", 0),
    error = o.str("error"),
)

internal fun Mirror.toJson(): JSONObject = JSONObject().apply {
    put("id", id)
    put("name", name)
    put("template", template)
    put("builtin", builtin)
    put("ok", ok)
    put("latencyMs", latencyMs)
    put("testedAt", testedAt)
    if (error.isNotEmpty()) put("error", error)
}

internal fun mirrorFromJson(o: JSONObject): Mirror = Mirror(
    id = o.str("id"),
    name = o.str("name"),
    template = o.str("template"),
    builtin = o.optBoolean("builtin", false),
    ok = o.optBoolean("ok", false),
    latencyMs = o.long("latencyMs"),
    testedAt = o.long("testedAt"),
    error = o.str("error"),
)

internal fun DownloadTask.toJson(): JSONObject = JSONObject().apply {
    put("id", id)
    put("url", url)
    put("filename", filename)
    put("status", status)
    put("total", total)
    put("done", done)
    put("speed", speed)
    put("source", source)
    put("error", error)
    put("uri", uri)
    put("createdAt", createdAt)
    put("finishedAt", finishedAt)
}
