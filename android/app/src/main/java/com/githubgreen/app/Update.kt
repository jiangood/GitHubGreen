package com.githubgreen.app

import org.json.JSONObject
import java.io.IOException
import java.net.HttpURLConnection
import java.net.URL

data class UpdateInfo(
    val latestVersion: String = "",
    val releaseUrl: String = "",
    val apkUrl: String = "",
    val notes: String = "",
    val hasUpdate: Boolean = false,
    val error: String = "",
)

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
    put("error", u.error)
    put("currentVersion", VERSION)
}

/** Checks the latest public GitHub Release for a newer APK asset. */
internal fun Engine.checkForUpdate() {
    io.execute {
        try {
            val conn = URL("https://api.github.com/repos/$GITHUB_REPOSITORY/releases/latest").openConnection() as HttpURLConnection
            try {
                conn.connectTimeout = 7000
                conn.readTimeout = 8000
                conn.setRequestProperty("Accept", "application/vnd.github+json")
                conn.setRequestProperty("User-Agent", "GitHubGreen/${VERSION} Android")
                if (conn.responseCode != 200) throw IOException("HTTP ${conn.responseCode}")
                val body = conn.inputStream.bufferedReader(Charsets.UTF_8).use { it.readText() }
                val root = JSONObject(body)
                val latest = root.optString("tag_name", "").trim().removePrefix("v")
                if (latest.isEmpty()) throw IOException("无版本信息")
                val assets = root.optJSONArray("assets")?.objects() ?: emptyList()
                val apk = assets.firstOrNull { it.optString("name", "").endsWith("-android.apk") }
                val apkUrl = apk?.optString("browser_download_url", "") ?: ""
                val newer = apkUrl.isNotEmpty() && isNewer(latest, VERSION)
                updateInfo = UpdateInfo(
                    latestVersion = latest,
                    releaseUrl = root.optString("html_url", ""),
                    apkUrl = apkUrl,
                    notes = root.optString("body", ""),
                    hasUpdate = newer,
                )
            } finally {
                conn.disconnect()
            }
        } catch (_: Throwable) {
            // Silent on startup/background check; UI keeps working without update info.
        }
    }
}

internal const val GITHUB_REPOSITORY = "jiangood/GitHubGreen"
