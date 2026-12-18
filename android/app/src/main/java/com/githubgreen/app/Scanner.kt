package com.githubgreen.app

import org.json.JSONObject
import java.io.BufferedInputStream
import java.io.ByteArrayOutputStream
import java.io.IOException
import java.io.InputStream
import java.net.ConnectException
import java.net.HttpURLConnection
import java.net.InetAddress
import java.net.InetSocketAddress
import java.net.Socket
import java.net.SocketTimeoutException
import java.net.URL
import java.net.URLEncoder
import java.net.UnknownHostException
import java.security.cert.CertificateException
import java.util.Collections
import java.util.concurrent.Callable
import java.util.concurrent.ConcurrentHashMap
import java.util.concurrent.Executors
import java.util.concurrent.TimeUnit
import java.util.concurrent.atomic.AtomicInteger
import javax.net.ssl.SNIHostName
import javax.net.ssl.SSLContext
import javax.net.ssl.SSLHandshakeException
import javax.net.ssl.SSLPeerUnverifiedException
import javax.net.ssl.SSLSocket

internal val coreDomains = listOf(
    "github.com",
    "api.github.com",
    "raw.githubusercontent.com",
    "gist.githubusercontent.com",
    "codeload.github.com",
    "objects.githubusercontent.com",
    "release-assets.githubusercontent.com",
    "github.githubassets.com",
    "avatars.githubusercontent.com",
    "camo.githubusercontent.com",
    "user-images.githubusercontent.com",
    "github.blog",
)

private val hostsSources = listOf(
    Triple("GitHub520 · jsDelivr", "https://cdn.jsdelivr.net/gh/521xueweihan/GitHub520@main/hosts", 0),
    Triple("GitHub520 · Fastly", "https://fastly.jsdelivr.net/gh/521xueweihan/GitHub520@main/hosts", 0),
    Triple("GitHub520 · gh-proxy.org", "https://gh-proxy.org/https://raw.githubusercontent.com/521xueweihan/GitHub520/main/hosts", 0),
    Triple("GitHub520 · gh-proxy.com", "https://gh-proxy.com/https://raw.githubusercontent.com/521xueweihan/GitHub520/main/hosts", 0),
)

private val dohSources = listOf(
    Triple("AliDNS", "https://dns.alidns.com/resolve?name=%s&type=A", 0),
    Triple("DNSPod", "https://doh.pub/dns-query?name=%s&type=A", 0),
    Triple("Cloudflare", "https://cloudflare-dns.com/dns-query?name=%s&type=A", 0),
    Triple("Google", "https://dns.google/resolve?name=%s&type=A", 0),
)

private val seedCandidates = mapOf(
    "github.com" to listOf(
        "140.82.112.3", "140.82.113.3", "140.82.114.3", "140.82.116.3",
        "20.27.177.113", "20.200.245.247", "20.201.28.151", "20.26.156.215",
        "20.29.134.23", "20.87.245.0",
    ),
    "api.github.com" to listOf("140.82.112.6", "140.82.113.6", "140.82.114.6", "140.82.116.6", "20.200.245.245"),
    "codeload.github.com" to listOf("140.82.112.9", "140.82.113.9", "140.82.114.9", "140.82.116.9"),
)

internal val coreDomainsSet: Set<String> = coreDomains.toSet()

private data class ProbeResult(
    val domain: String,
    val ip: String,
    val sources: List<String>,
    val ok: Boolean,
    val ms: Long,
    val err: String,
)

private data class ValidateResult(val ok: Boolean, val err: String)

private data class ProbeJob(val domain: String, val ip: String, val sources: List<String>)

internal fun isIpv4(value: String): Boolean {
    val parts = value.split('.')
    if (parts.size != 4) return false
    for (p in parts) {
        if (p.isEmpty() || p.length > 3) return false
        val n = p.toIntOrNull() ?: return false
        if (n !in 0..255) return false
    }
    return true
}

internal fun shortError(t: Throwable?): String {
    if (t == null) return ""
    return when (t) {
        is SocketTimeoutException -> "连接超时"
        is SSLHandshakeException, is SSLPeerUnverifiedException, is CertificateException -> "TLS 证书校验失败"
        is ConnectException -> "连接被拒绝"
        is UnknownHostException -> "域名解析失败"
        else -> {
            val msg = t.message ?: t.javaClass.simpleName
            when {
                msg.contains("timeout", ignoreCase = true) -> "连接超时"
                msg.contains("refused", ignoreCase = true) -> "连接被拒绝"
                msg.contains("reset", ignoreCase = true) -> "连接被重置"
                msg.contains("certificate", ignoreCase = true) || msg.contains("x509", ignoreCase = true) -> "TLS 证书校验失败"
                else -> if (msg.length > 70) msg.take(70) + "…" else msg
            }
        }
    }
}

internal fun sourcePriority(name: String): Int = when {
    name.startsWith("GitHub520") -> 0
    name == "已知节点" -> 1
    name == "AliDNS" -> 2
    name == "DNSPod" -> 3
    name == "本机 DNS" -> 4
    name == "Cloudflare" -> 5
    name == "Google" -> 6
    else -> 7
}

internal fun httpGetText(rawUrl: String, maxBytes: Int, readTimeoutMs: Int = 6000, connectTimeoutMs: Int = 5000): String {
    val conn = URL(rawUrl).openConnection() as HttpURLConnection
    try {
        conn.instanceFollowRedirects = true
        conn.connectTimeout = connectTimeoutMs
        conn.readTimeout = readTimeoutMs
        conn.requestMethod = "GET"
        conn.setRequestProperty("User-Agent", "GitHubGreen/${Engine.VERSION} Android")
        val code = conn.responseCode
        if (code != 200) throw IOException("HTTP $code")
        conn.inputStream.use { input ->
            val out = ByteArrayOutputStream()
            val buf = ByteArray(16 * 1024)
            var total = 0
            while (true) {
                val n = input.read(buf)
                if (n < 0) break
                total += n
                if (total > maxBytes) throw IOException("响应内容过大")
                out.write(buf, 0, n)
            }
            return out.toString("UTF-8")
        }
    } finally {
        conn.disconnect()
    }
}

private fun parseHostsText(text: String): Map<String, List<String>> {
    val out = HashMap<String, MutableList<String>>()
    for (rawLine in text.split('\n')) {
        val line = rawLine.substringBefore('#').trim()
        if (line.isEmpty()) continue
        val fields = line.split(Regex("\\s+"))
        if (fields.size < 2 || !isIpv4(fields[0])) continue
        for (i in 1 until fields.size) {
            val host = fields[i].lowercase().trimEnd('.')
            if (host.isEmpty()) continue
            val list = out.getOrPut(host) { ArrayList() }
            if (!list.contains(fields[0])) list.add(fields[0])
        }
    }
    return out
}

private fun addCandidateLocked(list: MutableList<Candidate>, rawIp: String, source: String) {
    val ip = rawIp.trim()
    if (!isIpv4(ip)) return
    val existing = list.firstOrNull { it.ip == ip }
    if (existing != null) {
        existing.sources.add(source)
        return
    }
    if (list.size >= 32) return
    list.add(Candidate(ip, linkedSetOf(source)))
}

private fun wrapTls(raw: Socket, domain: String, timeoutMs: Int): SSLSocket {
    val ssl = SSLContext.getDefault().socketFactory.createSocket(raw, domain, 443, true) as SSLSocket
    val params = ssl.sslParameters
    params.endpointIdentificationAlgorithm = "HTTPS"
    params.serverNames = listOf(SNIHostName(domain))
    ssl.sslParameters = params
    ssl.soTimeout = timeoutMs
    return ssl
}

private fun tlsProbe(domain: String, ip: String): Pair<Long, String> {
    var raw: Socket? = null
    var ssl: SSLSocket? = null
    return try {
        val start = System.currentTimeMillis()
        raw = Socket()
        raw.connect(InetSocketAddress(ip, 443), 2200)
        ssl = wrapTls(raw, domain, 2400)
        ssl.startHandshake()
        Pair(maxOf(1L, System.currentTimeMillis() - start), "")
    } catch (t: Throwable) {
        Pair(-1L, shortError(t))
    } finally {
        runCatching { ssl?.close() }
        runCatching { raw?.close() }
    }
}

private fun readLine(input: InputStream, max: Int): String {
    val out = ByteArrayOutputStream()
    while (out.size() < max) {
        val b = input.read()
        if (b < 0) break
        if (b == '\n'.code) break
        if (b != '\r'.code) out.write(b)
    }
    return out.toString("ISO-8859-1")
}

private fun httpsValidate(domain: String, ip: String): ValidateResult {
    var raw: Socket? = null
    var ssl: SSLSocket? = null
    return try {
        raw = Socket()
        raw.connect(InetSocketAddress(ip, 443), 2200)
        ssl = wrapTls(raw, domain, 2600)
        ssl.startHandshake()
        val out = ssl.outputStream
        val request = "GET / HTTP/1.1\r\nHost: $domain\r\nUser-Agent: GitHubGreen/${Engine.VERSION} Android\r\n" +
            "Accept-Encoding: identity\r\nRange: bytes=0-1023\r\nConnection: close\r\n\r\n"
        out.write(request.toByteArray(Charsets.US_ASCII))
        out.flush()
        val line = readLine(BufferedInputStream(ssl.inputStream), 400)
        val code = line.split(' ').getOrNull(1)?.toIntOrNull()
        if (code == null) ValidateResult(false, "无效 HTTP 响应")
        else if (code in 200..499 && code != 429) ValidateResult(true, "")
        else ValidateResult(false, "HTTPS 状态 $code")
    } catch (t: Throwable) {
        ValidateResult(false, shortError(t))
    } finally {
        runCatching { ssl?.close() }
        runCatching { raw?.close() }
    }
}

internal fun performScan(): ScanResult {
    val startedAt = System.currentTimeMillis()
    val cands = LinkedHashMap<String, MutableList<Candidate>>()
    coreDomains.forEach { cands[it] = ArrayList() }
    for ((domain, ips) in seedCandidates) {
        val list = cands[domain] ?: continue
        for (ip in ips) addCandidateLocked(list, ip, "已知节点")
    }
    val candLock = Any()
    val hostsStatus = Collections.synchronizedList(mutableListOf<SourceStatus>())
    val dohCounts = ConcurrentHashMap<String, AtomicInteger>()
    val dohErrors = ConcurrentHashMap<String, String>()
    val localCount = AtomicInteger(0)

    val collectPool = Executors.newFixedThreadPool(24)
    try {
        val tasks = ArrayList<Callable<Unit>>()
        for (def in hostsSources) {
            tasks.add(Callable<Unit> {
                val t0 = System.currentTimeMillis()
                try {
                    val text = httpGetText(def.second, 2 * 1024 * 1024)
                    val parsed = parseHostsText(text)
                    var count = 0
                    synchronized(candLock) {
                        for ((host, ips) in parsed) {
                            val list = cands[host] ?: continue
                            for (ip in ips) {
                                addCandidateLocked(list, ip, "GitHub520")
                                count++
                            }
                        }
                    }
                    hostsStatus.add(
                        SourceStatus(
                            def.first, count > 0, count, System.currentTimeMillis() - t0,
                            if (count > 0) "" else "内容中没有有效 IP 条目",
                        ),
                    )
                } catch (t: Throwable) {
                    hostsStatus.add(SourceStatus(def.first, false, 0, System.currentTimeMillis() - t0, shortError(t)))
                }
                Unit
            })
        }
        for (def in dohSources) {
            for (domain in coreDomains) {
                tasks.add(Callable<Unit> {
                    try {
                        val endpoint = def.second.replace("%s", URLEncoder.encode(domain, "UTF-8"))
                        val body = httpGetText(endpoint, 1 shl 20, readTimeoutMs = 4500)
                        val obj = JSONObject(body)
                        if (obj.optInt("Status", -1) != 0) throw IOException("DoH 状态码 ${obj.optInt("Status")}")
                        val answers = obj.optJSONArray("Answer")?.objects() ?: emptyList()
                        val ips: List<String> = answers.filter { it.optInt("type") == 1 }
                            .map { it.str("data").trim() }
                            .filter { isIpv4(it) }
                        if (ips.isEmpty()) throw IOException("没有 A 记录")
                        synchronized(candLock) {
                            val list = cands[domain]
                            if (list != null) {
                                for (ip in ips) addCandidateLocked(list, ip, def.first)
                            }
                        }
                        dohCounts.computeIfAbsent(def.first) { AtomicInteger(0) }.addAndGet(ips.size)
                    } catch (t: Throwable) {
                        dohErrors.putIfAbsent(def.first, shortError(t))
                    }
                    Unit
                })
            }
        }
        for (domain in coreDomains) {
            tasks.add(Callable<Unit> {
                try {
                    val addresses = InetAddress.getAllByName(domain)
                    val ips = addresses.map { it.hostAddress ?: "" }.filter { isIpv4(it) }
                    if (ips.isNotEmpty()) {
                        synchronized(candLock) {
                            val list = cands[domain]
                            if (list != null) {
                                for (ip in ips) addCandidateLocked(list, ip, "本机 DNS")
                            }
                        }
                        localCount.addAndGet(ips.size)
                    }
                } catch (_: Throwable) {
                }
                Unit
            })
        }
        collectPool.invokeAll(tasks, 16, TimeUnit.SECONDS)
    } finally {
        collectPool.shutdownNow()
    }

    val sources = ArrayList<SourceStatus>()
    synchronized(hostsStatus) { sources.addAll(hostsStatus) }
    for (def in dohSources) {
        val count = dohCounts[def.first]?.get() ?: 0
        sources.add(SourceStatus(def.first, count > 0, count, 0, if (count > 0) "" else (dohErrors[def.first] ?: "没有解析结果")))
    }
    sources.add(SourceStatus("本机 DNS", localCount.get() > 0, localCount.get(), 0, if (localCount.get() > 0) "" else "未返回可用 IPv4 地址"))

    // TLS probing.
    val jobs = ArrayList<ProbeJob>()
    for (domain in coreDomains) {
        val list = (cands[domain] ?: emptyList()).sortedWith(
            compareBy<Candidate> { c -> c.sources.minOfOrNull { sourcePriority(it) } ?: 99 }.thenBy { it.ip },
        ).take(20)
        for (c in list) jobs.add(ProbeJob(domain, c.ip, c.sources.toList()))
    }
    val verified = HashMap<String, MutableList<ProbeResult>>()
    val attempts = HashMap<String, Int>()
    val lastErr = HashMap<String, String>()
    val probePool = Executors.newFixedThreadPool(24)
    try {
        val futures = jobs.map { job ->
            probePool.submit(Callable {
                val (ms, err) = tlsProbe(job.domain, job.ip)
                ProbeResult(job.domain, job.ip, job.sources, ms >= 0, ms, err)
            })
        }
        for (f in futures) {
            val r = try { f.get(8, TimeUnit.SECONDS) } catch (_: Throwable) { continue }
            attempts[r.domain] = (attempts[r.domain] ?: 0) + 1
            if (!r.ok) {
                lastErr[r.domain] = r.err
                continue
            }
            verified.getOrPut(r.domain) { ArrayList() }.add(r)
        }
        verified.values.forEach { it.sortBy { r -> r.ms } }

        // HTTPS application-level validation of the fastest candidates.
        val valMap = ConcurrentHashMap<String, ValidateResult>()
        val valJobs = ArrayList<Pair<String, String>>()
        for (domain in coreDomains) {
            val limit = if (domain == "github.com" || domain == "api.github.com" || domain == "codeload.github.com") 8 else 4
            verified[domain]?.take(limit)?.forEach { valJobs.add(Pair(domain, it.ip)) }
        }
        val valFutures = valJobs.map { (domain, ip) ->
            probePool.submit(Callable {
                Pair("$domain|$ip", httpsValidate(domain, ip))
            })
        }
        for (f in valFutures) {
            try {
                val (key, res) = f.get(8, TimeUnit.SECONDS)
                valMap[key] = res
            } catch (_: Throwable) {
            }
        }

        val domains = ArrayList<DomainResult>()
        for (domain in coreDomains) {
            val list = verified[domain] ?: emptyList()
            val att = attempts[domain] ?: 0
            if (list.isEmpty()) {
                domains.add(
                    DomainResult(
                        domain = domain, attempts = att,
                        error = if (att == 0) "未获取到候选 IP" else "$att 个候选 IP 均不可用（${lastErr[domain] ?: "连接失败"}）",
                    ),
                )
                continue
            }
            val valid = list.filter { valMap["$domain|${it.ip}"]?.ok == true }
            val primary = valid.firstOrNull() ?: list.first()
            val tlsOnly = valid.isEmpty()
            val fallbacks = ArrayList<String>()
            val seen = hashSetOf(primary.ip)
            fun addFallback(ip: String) {
                if (fallbacks.size < 8 && ip.isNotEmpty() && seen.add(ip)) fallbacks.add(ip)
            }
            valid.forEach { addFallback(it.ip) }
            list.forEach { addFallback(it.ip) }
            (cands[domain] ?: emptyList()).forEach { addFallback(it.ip) }
            domains.add(
                DomainResult(
                    domain = domain,
                    ip = primary.ip,
                    fallbackIps = fallbacks,
                    latencyMs = maxOf(1L, primary.ms),
                    source = primary.sources.joinToString("+"),
                    ok = true,
                    tlsOnly = tlsOnly,
                    attempts = att,
                ),
            )
        }
        return ScanResult(
            at = System.currentTimeMillis(),
            durationMs = System.currentTimeMillis() - startedAt,
            domains = domains,
        )
    } finally {
        probePool.shutdownNow()
    }
}
