package com.githubgreen.app

import java.io.ByteArrayOutputStream

/** Pure DNS/IPv4/UDP packet helpers used by the DNS-only VpnService. */
object DnsPacket {
    data class Query(
        val id: Int,
        val flags: Int,
        val domain: String,
        val qtype: Int,
        val qclass: Int,
        val questionEnd: Int,
    )

    data class UdpPacket(
        val srcIp: ByteArray,
        val dstIp: ByteArray,
        val srcPort: Int,
        val dstPort: Int,
        val payload: ByteArray,
    )

    private fun u16(buf: ByteArray, off: Int): Int = ((buf[off].toInt() and 0xff) shl 8) or (buf[off + 1].toInt() and 0xff)

    private fun putU16(buf: ByteArray, off: Int, value: Int) {
        buf[off] = ((value ushr 8) and 0xff).toByte()
        buf[off + 1] = (value and 0xff).toByte()
    }

    fun extractUdp(packet: ByteArray, length: Int): UdpPacket? {
        if (length < 28) return null
        if ((packet[0].toInt() and 0xf0) != 0x40) return null
        val ihl = (packet[0].toInt() and 0x0f) * 4
        if (ihl < 20 || ihl + 8 > length) return null
        if ((packet[9].toInt() and 0xff) != 17) return null
        val totalLen = u16(packet, 2)
        if (totalLen < ihl + 8 || totalLen > length) return null
        val srcPort = u16(packet, ihl)
        val dstPort = u16(packet, ihl + 2)
        val udpLen = u16(packet, ihl + 4)
        if (udpLen < 8 || ihl + udpLen > totalLen) return null
        val payloadLen = udpLen - 8
        return UdpPacket(
            srcIp = packet.copyOfRange(12, 16),
            dstIp = packet.copyOfRange(16, 20),
            srcPort = srcPort,
            dstPort = dstPort,
            payload = packet.copyOfRange(ihl + 8, ihl + 8 + payloadLen),
        )
    }

    fun parseQuery(payload: ByteArray): Query? {
        if (payload.size < 12) return null
        val id = u16(payload, 0)
        val flags = u16(payload, 2)
        if (u16(payload, 4) != 1) return null
        var off = 12
        val labels = ArrayList<String>()
        var guard = 0
        while (off < payload.size && guard++ < 128) {
            val len = payload[off].toInt() and 0xff
            if (len == 0) {
                off += 1
                break
            }
            if ((len and 0xc0) != 0 || len > 63 || off + 1 + len > payload.size) return null
            labels.add(String(payload, off + 1, len, Charsets.US_ASCII))
            off += 1 + len
        }
        if (labels.isEmpty() || off + 4 > payload.size) return null
        val qtype = u16(payload, off)
        val qclass = u16(payload, off + 2)
        return Query(id, flags, labels.joinToString(".").lowercase(), qtype, qclass, off + 4)
    }

    private fun baseResponse(queryPayload: ByteArray, q: Query, answerCount: Int, rcode: Int): ByteArrayOutputStream {
        val out = ByteArrayOutputStream()
        val rd = q.flags and 0x0100
        val flags = 0x8000 or 0x0080 or rd or (rcode and 0x0f)
        writeHeader(out, q.id, flags, 1, answerCount, 0, 0)
        out.write(queryPayload, 12, q.questionEnd - 12)
        return out
    }

    private fun writeHeader(out: ByteArrayOutputStream, id: Int, flags: Int, qd: Int, an: Int, ns: Int, ar: Int) {
        fun w(v: Int) { out.write((v ushr 8) and 0xff); out.write(v and 0xff) }
        w(id); w(flags); w(qd); w(an); w(ns); w(ar)
    }

    fun buildAnswer(queryPayload: ByteArray, q: Query, ip: String, ttl: Int = 60): ByteArray {
        val parts = ip.split('.')
        val octets = IntArray(4) { parts.getOrNull(it)?.toIntOrNull() ?: 0 }
        val out = baseResponse(queryPayload, q, 1, 0)
        out.write(0xC0); out.write(0x0C) // pointer to question name
        out.write(0x00); out.write(0x01) // TYPE A
        out.write(0x00); out.write(0x01) // CLASS IN
        out.write((ttl ushr 24) and 0xff); out.write((ttl ushr 16) and 0xff)
        out.write((ttl ushr 8) and 0xff); out.write(ttl and 0xff)
        out.write(0x00); out.write(0x04) // RDLENGTH
        octets.forEach { out.write(it and 0xff) }
        return out.toByteArray()
    }

    fun buildEmpty(queryPayload: ByteArray, q: Query): ByteArray = baseResponse(queryPayload, q, 0, 0).toByteArray()

    fun buildServFail(payload: ByteArray): ByteArray? {
        if (payload.size < 12) return null
        val out = ByteArrayOutputStream()
        val id = u16(payload, 0)
        val rd = u16(payload, 2) and 0x0100
        writeHeader(out, id, 0x8000 or 0x0080 or rd or 2, 1, 0, 0, 0)
        return out.toByteArray()
    }

    private fun ipChecksum(header: ByteArray, len: Int): Int {
        var sum = 0L
        var i = 0
        while (i + 1 < len) {
            sum += ((header[i].toInt() and 0xff) shl 8) or (header[i + 1].toInt() and 0xff)
            i += 2
        }
        if (i < len) sum += (header[i].toInt() and 0xff) shl 8
        while ((sum ushr 16) != 0L) sum = (sum and 0xffff) + (sum ushr 16)
        return (sum.inv() and 0xffff).toInt()
    }

    /** Builds an IPv4/UDP packet that answers the original DNS query packet. */
    fun wrapUdpResponse(queryPacket: ByteArray, queryLength: Int, dnsPayload: ByteArray): ByteArray {
        val ihl = (queryPacket[0].toInt() and 0x0f) * 4
        val udpOff = ihl
        val origSrcPort = u16(queryPacket, udpOff)
        val origDstPort = u16(queryPacket, udpOff + 2)
        val srcIp = queryPacket.copyOfRange(16, 20) // VPN DNS server
        val dstIp = queryPacket.copyOfRange(12, 16) // client
        val totalLen = 20 + 8 + dnsPayload.size
        val packet = ByteArray(totalLen)
        packet[0] = 0x45
        putU16(packet, 2, totalLen)
        putU16(packet, 4, 0)
        putU16(packet, 6, 0)
        packet[8] = 64
        packet[9] = 17
        System.arraycopy(srcIp, 0, packet, 12, 4)
        System.arraycopy(dstIp, 0, packet, 16, 4)
        putU16(packet, 10, ipChecksum(packet, 20))
        putU16(packet, 20, origDstPort)
        putU16(packet, 22, origSrcPort)
        putU16(packet, 24, 8 + dnsPayload.size)
        putU16(packet, 26, 0) // UDP checksum 0 is valid for IPv4
        System.arraycopy(dnsPayload, 0, packet, 28, dnsPayload.size)
        return packet
    }
}
