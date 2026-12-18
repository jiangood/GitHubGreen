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

data class Event(val seq: Long, val title: String, val message: String, val type: String)

internal fun JSONObject.str(key: String): String = if (!has(key) || isNull(key)) "" else optString(key, "")
internal fun JSONObject.long(key: String): Long = if (!has(key) || isNull(key)) 0L else optLong(key, 0L)

internal fun JSONArray.objects(): List<JSONObject> {
    val out = ArrayList<JSONObject>(length())
    for (i in 0 until length()) optJSONObject(i)?.let { out.add(it) }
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
    fallbackIps = (0 until (o.optJSONArray("fallbackIps")?.length() ?: 0)).mapNotNull { i ->
        o.optJSONArray("fallbackIps")?.optString(i, "")?.takeIf { it.isNotEmpty() }
    },
    latencyMs = o.long("latencyMs"),
    source = o.str("source"),
    ok = o.optBoolean("ok", false),
    tlsOnly = o.optBoolean("tlsOnly", false),
    attempts = o.optInt("attempts", 0),
    error = o.str("error"),
)
