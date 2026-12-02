// キーフレームを頼む時を決める(D-4): 最初・PC の RequestKeyframe・送りの詰まり・前のキーフレームから 2 秒。
// 時刻は呼ぶ側が渡す(ミリ秒の単調な時計)。頼んだら retryMs の間は頼み直さない(エンコーダーへの頼みを毎回出さない)。
// どのスレッドから呼んでもよい。
package io.github.takosasidev.campane.camera

class KeyframeClock(private val intervalMs: Long = 2_000, private val retryMs: Long = 500) {
    private var pending = false
    private var lastKeyMs = -1L
    private var lastAskMs = Long.MIN_VALUE / 2

    /** PC の RequestKeyframe か、送りの詰まり。 */
    @Synchronized
    fun request() {
        pending = true
    }

    /** 今エンコーダーに同期フレームを頼むべきなら真(真を返したら retryMs の間は偽)。 */
    @Synchronized
    fun poll(nowMs: Long): Boolean {
        val due = pending || (lastKeyMs >= 0 && nowMs - lastKeyMs >= intervalMs)
        if (!due || nowMs - lastAskMs < retryMs) return false
        lastAskMs = nowMs
        return true
    }

    /** エンコーダーから 1 枚出た。最初の 1 枚がキーフレームでなければ頼む。 */
    @Synchronized
    fun onOutput(key: Boolean, nowMs: Long) {
        if (key) {
            lastKeyMs = nowMs
            pending = false
        } else if (lastKeyMs < 0) {
            pending = true
        }
    }
}
