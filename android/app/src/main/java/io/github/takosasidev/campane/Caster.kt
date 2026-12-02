// カメラ(とエンコーダー)を閉じる口を 1 つにまとめる(FR-3・INV-3・AC-7)。止める知らせが何度・どの順で来ても、閉じる呼び出しは 1 回。
// 知らせごとに、セッションを終えるか(ホームへ戻る)と、画面に出す文を決める(§9.4・§10)。メインスレッドからだけ呼ぶ。
// Android に触らないので、偽のカメラ(Closeable)で単体テストする。
package io.github.takosasidev.campane

import androidx.annotation.StringRes
import java.io.Closeable

enum class CastEvent {
    /** 映す画面で裏に回った・画面が消えた(onStop)。 */
    BACKGROUND,
    /** 「止める」・戻る。 */
    STOP_BUTTON,
    /** PC の Notice(stop)(PC 側で映像のウィンドウを閉じた)。 */
    PC_STOP,
    /** 接続が切れた・PC が Bye を送った。 */
    DISCONNECTED,
    /** 映している途中でカメラを取られた(電話やほかのアプリ)。 */
    CAMERA_LOST,
    CAMERA_OPEN_FAILED,
    /** どの大きさでもエンコーダーを開けなかった。 */
    NO_ENCODER,
}

/**
 * [endSession] が真ならセッションを閉じてホームへ([bye] が真なら閉じる前に Bye(user) を送る)。
 * 偽なら接続を残したまま(Bye を送らない)映す画面で [message] を出し「映す」を待つ。
 */
data class CastOutcome(val endSession: Boolean, val bye: Boolean, @StringRes val message: Int?)

class Caster<P : Closeable> {
    /** 開いているカメラ(無ければ null)。読むのはどのスレッドからでもよい。 */
    @Volatile var current: P? = null
        private set

    /** 前の物を閉じてから [p] を今の物にする(切り替え・大きさ・フレームレートの変更も同じ)。 */
    fun start(p: P) {
        stop()
        current = p
    }

    /** 開いていれば 1 回だけ閉じて真。開いていなければ何もしない。 */
    fun stop(): Boolean {
        val p = current ?: return false
        current = null
        p.close()
        return true
    }

    fun handle(e: CastEvent): CastOutcome {
        stop()
        return outcomeOf(e)
    }

    companion object {
        fun outcomeOf(e: CastEvent): CastOutcome = when (e) {
            CastEvent.STOP_BUTTON -> CastOutcome(true, true, null)
            CastEvent.PC_STOP -> CastOutcome(true, true, R.string.cast_pc_stopped)
            CastEvent.DISCONNECTED -> CastOutcome(true, false, R.string.cast_not_connected)
            // 裏に回った・画面が消えた: カメラとエンコーダーだけ閉じ、接続は残す(FR-3・AC-7。PC 側は 3 秒で「映像が届いていません」)。
            // 戻ったときは自動で開き直さず、文言と「映す」「止める」を出す
            CastEvent.BACKGROUND -> CastOutcome(false, false, R.string.cast_paused)
            // カメラだけの問題も接続を残す(Bye を送らない。§10)
            CastEvent.CAMERA_LOST -> CastOutcome(false, false, R.string.cast_camera_lost)
            CastEvent.CAMERA_OPEN_FAILED -> CastOutcome(false, false, R.string.cast_open_failed)
            CastEvent.NO_ENCODER -> CastOutcome(false, false, R.string.cast_no_encoder)
        }
    }
}
