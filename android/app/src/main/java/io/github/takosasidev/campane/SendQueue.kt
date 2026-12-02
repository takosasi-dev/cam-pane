// 送りの待ち行列(エンコーダーのスレッドが入れ、送りのスレッドが出す)。StreamConfig は捨てず、VideoFrame より先に出る順のまま。
// 待ちの VideoFrame が limit を超えたら全部捨て、次のキーフレームまで差分を捨てる(TabSpan の FR-17 と同じ。§10「送信が詰まった」)。
// StreamConfig の後と最初は、キーフレームが来るまで差分を捨てる(PC が最初に受けるのはキーフレーム)。
package io.github.takosasidev.campane

import java.util.concurrent.LinkedBlockingDeque
import java.util.concurrent.TimeUnit

class SendQueue(private val limit: Int = 3) {
    /** [config] があれば StreamConfig の payload、無ければ VideoFrame の中身([data] は 1 アクセスユニット)。 */
    class Item(val config: ByteArray?, val seq: Long, val key: Boolean, val captureUs: Long, val data: ByteArray?)

    private val items = LinkedBlockingDeque<Item>()
    private var needKey = true
    private var dropped = 0

    @Synchronized
    fun offerConfig(payload: ByteArray) {
        needKey = true
        items.addLast(Item(payload, 0, false, 0, null))
    }

    /** 1 枚入れる。溜まりすぎて捨てたら真(呼ぶ側はキーフレームを頼む)。 */
    @Synchronized
    fun offerFrame(seq: Long, key: Boolean, captureUs: Long, data: ByteArray): Boolean {
        if (needKey && !key) {
            dropped++
            return false
        }
        needKey = false
        items.addLast(Item(null, seq, key, captureUs, data))
        val frames = items.count { it.config == null }
        if (frames <= limit) return false
        items.removeAll { it.config == null }
        dropped += frames
        needKey = true
        return true
    }

    /** 次の 1 つ。[timeoutMs] 待って無ければ null。 */
    fun take(timeoutMs: Long): Item? = items.pollFirst(timeoutMs, TimeUnit.MILLISECONDS)

    /** カメラを開き直すとき・セッションを終えるとき。 */
    @Synchronized
    fun clear() {
        items.clear()
        needKey = true
    }

    /** 前に呼んでから捨てた枚数。 */
    @Synchronized
    fun takeDropped(): Int = dropped.also { dropped = 0 }
}
