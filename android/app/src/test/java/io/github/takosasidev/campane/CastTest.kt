// 止める制御(Caster)と送りの待ち行列(SendQueue)の単体テスト。
// AC-7: 裏に回る知らせ・止めるボタン・Notice(stop)・切断のそれぞれの後に、偽のカメラを閉じる呼び出しが 1 回(裏に回ったときは Bye が 0 回)。
package io.github.takosasidev.campane

import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertSame
import org.junit.Assert.assertTrue
import org.junit.Test
import java.io.Closeable

class CastTest {
    /** 偽のカメラ: 閉じた回数を数える。 */
    private class FakeCamera : Closeable {
        var closes = 0
        override fun close() {
            closes++
        }
    }

    // ---- Caster(AC-7) ----

    /** 閉じた回数と、Connector.castEvent と同じ決まり(セッションを終えるときだけ、bye なら 1 回)で数えた Bye の回数。 */
    private fun after(vararg events: CastEvent): Pair<Int, Int> {
        val caster = Caster<FakeCamera>()
        val cam = FakeCamera()
        caster.start(cam)
        var connected = true
        var byes = 0
        events.forEach {
            val o = caster.handle(it)
            if (o.endSession && connected) {
                if (o.bye) byes++
                connected = false
            }
        }
        return cam.closes to byes
    }

    @Test
    fun AC7_backgroundClosesCameraOnceAndSendsNoBye() {
        assertEquals(1 to 0, after(CastEvent.BACKGROUND)) // 接続は残す(PC は 3 秒で「映像が届いていません」)
        assertEquals(1 to 0, after(CastEvent.BACKGROUND, CastEvent.BACKGROUND)) // 戻って何もせずまた裏へ
        assertEquals(1 to 0, after(CastEvent.DISCONNECTED))
    }

    @Test
    fun AC7_eachStopClosesTheCameraOnce() {
        assertEquals(1, after(CastEvent.STOP_BUTTON).first)
        assertEquals(1, after(CastEvent.PC_STOP).first)
        assertEquals(1, after(CastEvent.DISCONNECTED).first)
    }

    @Test
    fun AC7_stopsInARowStillCloseOnce() {
        // Notice(stop) の後に切断と onStop が続いても閉じるのは 1 回
        assertEquals(1, after(CastEvent.PC_STOP, CastEvent.DISCONNECTED, CastEvent.BACKGROUND, CastEvent.STOP_BUTTON).first)
        assertEquals(1, after(CastEvent.CAMERA_LOST, CastEvent.BACKGROUND).first)
        // 裏に回った後に戻って「止める」: カメラはもう閉じている、Bye は止めるの 1 回だけ
        assertEquals(1 to 1, after(CastEvent.BACKGROUND, CastEvent.STOP_BUTTON))
    }

    @Test
    fun restartClosesThePreviousCameraOnce() {
        val caster = Caster<FakeCamera>()
        val a = FakeCamera()
        val b = FakeCamera()
        caster.start(a)
        caster.start(b) // 切り替え・大きさ・フレームレート
        assertEquals(1, a.closes)
        assertSame(b, caster.current)
        caster.handle(CastEvent.STOP_BUTTON)
        assertEquals(1, a.closes)
        assertEquals(1, b.closes)
        assertNull(caster.current)
        assertFalse(caster.stop()) // もう何も開いていない
    }

    @Test
    fun outcomesFollowSpecTexts() {
        // セッションを終える(ホームへ)
        assertEquals(CastOutcome(true, true, null), Caster.outcomeOf(CastEvent.STOP_BUTTON))
        assertEquals(CastOutcome(true, true, R.string.cast_pc_stopped), Caster.outcomeOf(CastEvent.PC_STOP))
        assertEquals(CastOutcome(true, false, R.string.cast_not_connected), Caster.outcomeOf(CastEvent.DISCONNECTED))
        // 接続を残し、映す画面で文言と「映す」「止める」(Bye を送らない。FR-3・§10)
        assertEquals(CastOutcome(false, false, R.string.cast_paused), Caster.outcomeOf(CastEvent.BACKGROUND))
        assertEquals(CastOutcome(false, false, R.string.cast_camera_lost), Caster.outcomeOf(CastEvent.CAMERA_LOST))
        assertEquals(CastOutcome(false, false, R.string.cast_open_failed), Caster.outcomeOf(CastEvent.CAMERA_OPEN_FAILED))
        assertEquals(CastOutcome(false, false, R.string.cast_no_encoder), Caster.outcomeOf(CastEvent.NO_ENCODER))
    }

    // ---- SendQueue ----

    private val cfg = byteArrayOf(1)
    private fun frame(n: Int) = byteArrayOf(n.toByte())

    @Test
    fun configComesFirstAndDeltasWaitForKey() {
        val q = SendQueue(3)
        q.offerConfig(cfg)
        assertFalse(q.offerFrame(0, false, 0, frame(0))) // キーフレームの前の差分は捨てる
        assertFalse(q.offerFrame(1, true, 0, frame(1)))
        assertFalse(q.offerFrame(2, false, 0, frame(2)))
        assertArrayEquals(cfg, q.take(0)!!.config)
        assertEquals(1L, q.take(0)!!.seq)
        assertEquals(2L, q.take(0)!!.seq)
        assertNull(q.take(0))
        assertEquals(1, q.takeDropped())
        assertEquals(0, q.takeDropped())
    }

    @Test
    fun overflowDropsAllFramesKeepsConfigAndWaitsForKey() {
        val q = SendQueue(3)
        q.offerConfig(cfg)
        assertFalse(q.offerFrame(0, true, 0, frame(0)))
        assertFalse(q.offerFrame(1, false, 0, frame(1)))
        assertFalse(q.offerFrame(2, false, 0, frame(2)))
        assertTrue(q.offerFrame(3, false, 0, frame(3))) // 4 枚目で上限 3 を超えた → 全部捨ててキーフレームを頼む
        assertEquals(4, q.takeDropped())
        assertFalse(q.offerFrame(4, false, 0, frame(4))) // キーフレームまで差分は捨てる
        assertFalse(q.offerFrame(5, true, 0, frame(5)))
        assertArrayEquals(cfg, q.take(0)!!.config) // StreamConfig は残る
        val key = q.take(0)!!
        assertEquals(5L, key.seq)
        assertTrue(key.key)
        assertNull(q.take(0))
        assertEquals(1, q.takeDropped())
    }

    @Test
    fun clearEmptiesAndWaitsForKey() {
        val q = SendQueue(3)
        q.offerFrame(0, true, 0, frame(0))
        q.clear()
        assertNull(q.take(0))
        assertFalse(q.offerFrame(1, false, 0, frame(1)))
        assertNull(q.take(0))
    }
}
