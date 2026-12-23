// つなぎ方の順(FR-6): 127.0.0.1(USB) → 前回つながったアドレス → 手で入れたアドレス → 探索。PC ごとに覚えた値から決める。
// USB の口と探索の問い合わせ先はいつも LinkSocket.PORT(PC が待ち受けの番号を変えても、USB の口は PC 側が張り替え、探索の返事が新しい番号を教える)。
// 純粋な関数(ネットワークに触れない)。IPv4 の形の確かめと、名前の解決を通さないバイト列への変換もここに置く。
package io.github.takosasidev.campane.link

enum class Route { USB, LAST, MANUAL, DISCOVER }

/**
 * 試す 1 つ。[host] は IPv4 の文字列(DISCOVER は null)。[port] は TCP のポート(DISCOVER は UDP の問い合わせ先)。
 * [owners] は LAST・MANUAL のアドレスを覚えている PC の pcInstanceId(指紋はその PC の物だけで照合する)。
 * PC の鍵が作り直されて組み直すと、同じアドレスの行が 2 つになる。先の行の鍵だけで試すと、新しい行では無線でつながらない。
 */
data class Attempt(val route: Route, val host: String?, val port: Int, val owners: Set<String> = emptySet())

object ConnectOrder {
    const val LOOPBACK = "127.0.0.1"

    /** [lan] が偽(Wi-Fi などが無い)なら USB だけ。同じ「アドレスとポート」は 1 度だけ試す。 */
    fun plan(pcs: List<PcEntry>, lan: Boolean): List<Attempt> {
        if (pcs.isEmpty()) return emptyList()
        val usb = Attempt(Route.USB, LOOPBACK, LinkSocket.PORT)
        if (!lan) return listOf(usb)
        val known = LinkedHashMap<Pair<String, Int>, Attempt>()
        fun add(route: Route, host: String?, pc: PcEntry) {
            if (host == null || host == LOOPBACK || Ipv4.parse(host) == null) return
            val same = known[host to pc.port] ?: Attempt(route, host, pc.port)
            known[host to pc.port] = same.copy(owners = same.owners + pc.pcInstanceId)
        }
        pcs.forEach { add(Route.LAST, it.lastHost, it) }
        pcs.forEach { add(Route.MANUAL, it.manualHost, it) }
        return listOf(usb) + known.values + Attempt(Route.DISCOVER, null, LinkSocket.PORT)
    }
}

object Ipv4 {
    /** 「192.168.1.10」の形(前後の空白は許す、各桁 0〜255、先頭の 0 は不可)なら 4 バイト、違えば null。 */
    fun parse(text: String): ByteArray? {
        val parts = text.trim().split('.')
        if (parts.size != 4) return null
        val out = ByteArray(4)
        for ((i, p) in parts.withIndex()) {
            if (p.isEmpty() || p.length > 3 || !p.all { it in '0'..'9' } || (p.length > 1 && p[0] == '0')) return null
            val v = p.toInt()
            if (v > 255) return null
            out[i] = v.toByte()
        }
        return out
    }

    /** 形を整えた文字列(空白を除いた物)。形が違えば null。 */
    fun normalize(text: String): String? = if (parse(text) != null) text.trim() else null
}
