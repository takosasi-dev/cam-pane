// H.264 の Annex B(開始コード 00 00 01 / 00 00 00 01 で区切った NAL)の読み書き。Android に触らない。
// エンコーダーの設定のバッファ(csd)から SPS・PPS を取り出し、キーフレームの頭に付け、SPS の profile_idc からプロファイルの名前を決める。
package io.github.takosasidev.campane.camera

object AnnexB {
    private val START = byteArrayOf(0, 0, 0, 1)
    const val SPS = 7
    const val PPS = 8
    private val HIGH = setOf(100, 110, 122, 244, 44, 118, 128)

    /** 開始コードを除いた NAL の並び。最初の開始コードの前のバイトは捨てる。 */
    fun nals(b: ByteArray): List<ByteArray> {
        val bounds = ArrayList<IntArray>() // [開始コードの頭, NAL の頭]
        var i = 0
        while (i + 2 < b.size) {
            if (b[i].toInt() == 0 && b[i + 1].toInt() == 0 && b[i + 2].toInt() == 1) {
                bounds += intArrayOf(if (i > 0 && b[i - 1].toInt() == 0) i - 1 else i, i + 3)
                i += 3
            } else {
                i++
            }
        }
        return bounds.mapIndexed { k, s -> b.copyOfRange(s[1], if (k + 1 < bounds.size) bounds[k + 1][0] else b.size) }
    }

    fun type(nal: ByteArray): Int = if (nal.isEmpty()) -1 else nal[0].toInt() and 0x1F

    /** 最初の SPS と PPS(開始コードなし。無ければ null)。 */
    fun parameterSets(b: ByteArray): Pair<ByteArray?, ByteArray?> {
        val n = nals(b)
        return n.firstOrNull { type(it) == SPS } to n.firstOrNull { type(it) == PPS }
    }

    /** 最初の NAL が SPS か(SPS・PPS を自分で頭に付けて出すエンコーダーもある)。 */
    fun startsWithSps(b: ByteArray): Boolean {
        for (i in 0 until b.size - 3) {
            if (b[i].toInt() == 0 && b[i + 1].toInt() == 0 && b[i + 2].toInt() == 1) return (b[i + 3].toInt() and 0x1F) == SPS
        }
        return false
    }

    /** キーフレームの 1 アクセスユニットの頭に SPS・PPS を付ける(契約: キーフレームの data には SPS・PPS を前に付ける)。 */
    fun withParameterSets(sps: ByteArray, pps: ByteArray, frame: ByteArray): ByteArray = START + sps + START + pps + frame

    /** StreamConfig の profile。頼んだ値ではなく SPS の実物で決める(TOPAZ は Main を頼んでも 66 を出す)。 */
    fun profileName(sps: ByteArray): String = when (if (sps.size > 1) sps[1].toInt() and 0xFF else 0) {
        in HIGH -> "high"
        77, 88 -> "main"
        else -> "baseline" // 66(Constrained Baseline を含む)と、知らない値
    }
}
