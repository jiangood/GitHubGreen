package com.githubgreen.app

import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.content.Intent
import android.net.ConnectivityManager
import android.net.Network
import android.net.VpnService
import android.os.Build
import android.os.ParcelFileDescriptor
import java.io.FileInputStream
import java.io.FileOutputStream
import java.net.DatagramPacket
import java.net.DatagramSocket
import java.net.Inet4Address
import java.net.InetAddress
import java.net.InetSocketAddress
import java.util.concurrent.Executors
import java.util.concurrent.atomic.AtomicBoolean

/**
 * DNS-only VpnService. Only the virtual DNS server address is routed into the
 * TUN device, so ordinary TCP/UDP traffic bypasses the VPN completely. GitHub
 * domains are answered locally with optimized IPs; every other query is
 * forwarded to a protected upstream DNS socket.
 */
class GGVpnService : VpnService() {

    companion object {
        const val ACTION_START = "com.githubgreen.app.action.START"
        const val ACTION_STOP = "com.githubgreen.app.action.STOP"
        const val VPN_ADDRESS = "10.111.222.1"
        const val VPN_DNS = "10.111.222.2"
        const val CHANNEL_ID = "githubgreen_vpn"
        const val NOTIFICATION_ID = 1001
        private val PUBLIC_UPSTREAMS = listOf("223.5.5.5", "119.29.29.29", "8.8.8.8", "1.1.1.1")

        @Volatile
        var running: Boolean = false
    }

    private var tun: ParcelFileDescriptor? = null
    private val stopped = AtomicBoolean(false)
    private var worker: Thread? = null
    private var upstreamPool = Executors.newFixedThreadPool(6)
    private val writeLock = Any()
    @Volatile
    private var upstreamServers: List<String> = PUBLIC_UPSTREAMS

    /** Captures the current network's DNS servers before the VPN takes over. */
    private fun captureUnderlyingDns() {
        val out = LinkedHashSet<String>()
        try {
            val cm = getSystemService(ConnectivityManager::class.java)
            val network: Network? = cm.activeNetwork
            if (network != null) {
                val lp = cm.getLinkProperties(network)
                if (lp != null) {
                    for (addr in lp.dnsServers) {
                        if (addr is Inet4Address) {
                            addr.hostAddress?.let { out.add(it) }
                        }
                    }
                }
            }
        } catch (_: Throwable) {
        }
        out.addAll(PUBLIC_UPSTREAMS)
        upstreamServers = out.toList()
    }

    override fun onCreate() {
        super.onCreate()
        upstreamPool = Executors.newFixedThreadPool(6)
    }

    override fun onStartCommand(intent: Intent?, flags: Int, startId: Int): Int {
        if (intent?.action == ACTION_STOP) {
            stopVpn()
            return START_NOT_STICKY
        }
        if (running) return START_STICKY

        startForeground(NOTIFICATION_ID, buildNotification())
        captureUnderlyingDns()
        if (!establishTun()) {
            cleanup()
            Engine.emitEvent("DNS 加速开启失败", "无法创建本地 VPN 接口，请检查是否已有其他 VPN 正在运行。", "error")
            stopSelf()
            return START_NOT_STICKY
        }
        stopped.set(false)
        running = true
        worker = Thread({ dnsLoop() }, "githubgreen-dns").also { it.start() }
        val routes = Engine.ipMap().size
        Engine.emitEvent(
            "DNS 加速已开启",
            if (routes > 0) "已接管 $routes 个 GitHub 域名解析；建议关闭系统「私人 DNS」与浏览器安全 DNS。" else "尚未测速，请先返回应用点击重新测速；其他域名 DNS 不受影响。",
            "success",
        )
        return START_STICKY
    }

    private fun establishTun(): Boolean {
        return try {
            val builder = Builder()
                .setSession("GitHubGreen")
                .setMtu(1500)
                .addAddress(VPN_ADDRESS, 32)
                .addDnsServer(VPN_DNS)
                .addRoute(VPN_DNS, 32)
                .setBlocking(true)
            try {
                builder.addDisallowedApplication(packageName)
            } catch (_: Throwable) {
            }
            val fd = builder.establish() ?: return false
            tun = fd
            true
        } catch (_: Throwable) {
            false
        }
    }

    private fun buildNotification(): Notification {
        val manager = getSystemService(NotificationManager::class.java)
        val channel = NotificationChannel(CHANNEL_ID, "GitHub DNS 加速", NotificationManager.IMPORTANCE_LOW).apply {
            description = "保持 GitHub 域名解析加速在后台运行"
            setShowBadge(false)
        }
        manager.createNotificationChannel(channel)
        val pi = PendingIntent.getActivity(
            this, 0, Intent(this, MainActivity::class.java),
            PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE,
        )
        return Notification.Builder(this, CHANNEL_ID)
            .setSmallIcon(R.drawable.ic_stat_bolt)
            .setContentTitle("GitHubGreen 正在加速")
            .setContentText("GitHub 域名解析到优选 IP · 点击打开控制台")
            .setContentIntent(pi)
            .setOngoing(true)
            .setCategory(Notification.CATEGORY_SERVICE)
            .build()
    }

    private fun dnsLoop() {
        val fd = tun ?: return
        val input = FileInputStream(fd.fileDescriptor)
        val output = FileOutputStream(fd.fileDescriptor)
        val buf = ByteArray(32767)
        while (!stopped.get()) {
            val n = try {
                input.read(buf)
            } catch (_: Throwable) {
                if (stopped.get()) break else continue
            }
            if (n <= 0) continue
            val udp = DnsPacket.extractUdp(buf, n) ?: continue
            if (udp.dstPort != 53) continue
            val dstIp = try { InetAddress.getByAddress(udp.dstIp).hostAddress } catch (_: Throwable) { continue }
            if (dstIp != VPN_DNS) continue
            val query = DnsPacket.parseQuery(udp.payload) ?: continue
            val mapped = Engine.ipMap()[query.domain]
            val localDns: ByteArray? = when {
                mapped != null && query.qclass == 1 && query.qtype == 1 ->
                    DnsPacket.buildAnswer(udp.payload, query, mapped, 30)
                mapped != null && query.qclass == 1 && (query.qtype == 28 || query.qtype == 65) ->
                    DnsPacket.buildEmpty(udp.payload, query)
                else -> null
            }
            if (localDns != null) {
                writePacket(output, DnsPacket.wrapUdpResponse(buf, n, localDns))
            } else {
                val packetCopy = buf.copyOf(n)
                try {
                    upstreamPool.execute { forwardUpstream(packetCopy, n, udp.payload, output) }
                } catch (_: Throwable) {
                    // Executor is shutting down.
                }
            }
        }
    }

    private fun writePacket(output: FileOutputStream, packet: ByteArray) {
        synchronized(writeLock) {
            if (stopped.get()) return
            try {
                output.write(packet)
            } catch (_: Throwable) {
            }
        }
    }

    private fun forwardUpstream(queryPacket: ByteArray, queryLength: Int, query: ByteArray, output: FileOutputStream) {
        if (stopped.get()) return
        for (upstream in upstreamServers) {
            if (stopped.get()) return
            var socket: DatagramSocket? = null
            try {
                socket = DatagramSocket()
                protect(socket)
                socket.soTimeout = 2800
                socket.connect(InetSocketAddress(InetAddress.getByName(upstream), 53))
                socket.send(DatagramPacket(query, query.size))
                val respBuf = ByteArray(4096)
                val resp = DatagramPacket(respBuf, respBuf.size)
                socket.receive(resp)
                if (resp.length >= 12) {
                    val dns = respBuf.copyOf(resp.length)
                    writePacket(output, DnsPacket.wrapUdpResponse(queryPacket, queryLength, dns))
                    return
                }
            } catch (_: Throwable) {
                // Try the next upstream resolver.
            } finally {
                runCatching { socket?.close() }
            }
        }
        DnsPacket.buildServFail(query)?.let { fail ->
            writePacket(output, DnsPacket.wrapUdpResponse(queryPacket, queryLength, fail))
        }
    }

    private fun stopVpn() {
        val wasRunning = running
        stopped.set(true)
        running = false
        runCatching { tun?.close() }
        tun = null
        runCatching { upstreamPool.shutdownNow() }
        runCatching { worker?.interrupt() }
        worker = null
        runCatching { stopForeground(STOP_FOREGROUND_REMOVE) }
        runCatching { stopSelf() }
        if (wasRunning) {
            Engine.emitEvent("DNS 加速已关闭", "系统 DNS 已恢复为网络默认设置。", "info")
        }
    }

    private fun cleanup() {
        stopped.set(true)
        running = false
        runCatching { tun?.close() }
        tun = null
        runCatching { upstreamPool.shutdownNow() }
    }

    override fun onRevoke() {
        stopVpn()
        super.onRevoke()
    }

    override fun onDestroy() {
        cleanup()
        super.onDestroy()
    }
}
