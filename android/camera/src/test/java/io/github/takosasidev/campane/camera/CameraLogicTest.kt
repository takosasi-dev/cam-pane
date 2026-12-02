// camera の純粋な部品の単体テスト: 大きさの選び方(D-3・§10 の 1 段下げ)、向き、AE の範囲、プレビューの矩形と回し方、
// キーフレームの間隔(D-4)、Annex B(SPS・PPS の取り出しとキーフレームの頭への付け足し、プロファイルの名前)。
package io.github.takosasidev.campane.camera

import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

class CameraLogicTest {
    // dtab の背面(§8.1)の SurfaceTexture の大きさ
    private val dtab = listOf(
        3264 to 2448, 2448 to 2448, 3264 to 1840, 1920 to 1080, 1440 to 1080, 1536 to 864, 1280 to 960, 1280 to 720,
        960 to 720, 720 to 720, 720 to 480, 640 to 480, 736 to 414, 544 to 408, 400 to 400, 352 to 288, 320 to 240,
        208 to 144, 176 to 144,
    ).map { VideoSize(it.first, it.second) }

    // ---- 大きさ ----

    @Test
    fun candidatesAreLadderSizesBothSidesAccept() {
        assertEquals(Choices.LADDER, Choices.candidates(dtab, 30) { _, _ -> true })
        // エンコーダーが 1080p を受けない
        assertEquals(
            listOf(VideoSize(1280, 720), VideoSize(640, 480)),
            Choices.candidates(dtab, 30) { s, _ -> s.height < 1080 },
        )
        // カメラが 1280x720 を出せない
        assertEquals(listOf(VideoSize(640, 480)), Choices.candidates(listOf(VideoSize(640, 480), VideoSize(320, 240)), 30) { _, _ -> true })
        // fps がエンコーダーに渡る
        assertEquals(emptyList<VideoSize>(), Choices.candidates(dtab, 15) { _, fps -> fps == 30 })
    }

    @Test
    fun preferredIs720pThenNextSmaller() {
        assertEquals(VideoSize(1280, 720), Choices.preferred(Choices.LADDER))
        assertEquals(VideoSize(640, 480), Choices.preferred(listOf(VideoSize(1920, 1080), VideoSize(640, 480))))
        assertEquals(VideoSize(1920, 1080), Choices.preferred(listOf(VideoSize(1920, 1080))))
        assertNull(Choices.preferred(emptyList()))
    }

    @Test
    fun fallbackGoesDownOneStepAtATime() {
        assertEquals(Choices.LADDER, Choices.fromDown(Choices.LADDER, VideoSize(1920, 1080)))
        assertEquals(listOf(VideoSize(1280, 720), VideoSize(640, 480)), Choices.fromDown(Choices.LADDER, VideoSize(1280, 720)))
        assertEquals(listOf(VideoSize(640, 480)), Choices.fromDown(Choices.LADDER, VideoSize(640, 480)))
        // 候補に無い大きさなら、それ以下の物
        assertEquals(listOf(VideoSize(640, 480)), Choices.fromDown(Choices.LADDER, VideoSize(960, 720)))
    }

    @Test
    fun bitrateScalesWithPixels() {
        assertEquals(4_000_000, Choices.bitrate(VideoSize(1280, 720)))
        assertEquals(8_000_000, Choices.bitrate(VideoSize(1920, 1080))) // 9 Mbps は上限 8 で止める
        assertEquals(1_333_333, Choices.bitrate(VideoSize(640, 480)))
    }

    // ---- 向きと AE ----

    @Test
    fun rotationFollowsCamera2Formula() {
        // 背面 90°: 画面の回転 0 → 90、90 → 0、270 → 180
        assertEquals(90, Choices.rotation(90, front = false, displayDegrees = 0))
        assertEquals(0, Choices.rotation(90, front = false, displayDegrees = 90))
        assertEquals(180, Choices.rotation(90, front = false, displayDegrees = 270))
        // 前面 270°: 0 → 270、90 → 0、270 → 180
        assertEquals(270, Choices.rotation(270, front = true, displayDegrees = 0))
        assertEquals(0, Choices.rotation(270, front = true, displayDegrees = 90))
        assertEquals(180, Choices.rotation(270, front = true, displayDegrees = 270))
    }

    @Test
    fun fpsRangePicksHighestLowerWithMatchingUpper() {
        val dtabRanges = listOf(14 to 30, 30 to 30, 14 to 20, 20 to 20, 14 to 25, 25 to 25, 12 to 15, 15 to 15)
        assertEquals(30 to 30, Choices.fpsRange(dtabRanges, 30))
        assertEquals(15 to 15, Choices.fpsRange(dtabRanges, 15))
        assertEquals(15_000 to 30_000, Choices.fpsRange(listOf(15_000 to 30_000), 30)) // 古い HAL の 1000 倍
        assertNull(Choices.fpsRange(listOf(14 to 20), 30))
    }

    // ---- プレビュー ----

    @Test
    fun fitKeepsAspectAndCenters() {
        assertEquals(Fit(0, 0, 1280, 720), Choices.fit(1280, 720, VideoSize(1280, 720)))
        assertEquals(Fit(0, 60, 1920, 1080), Choices.fit(1920, 1200, VideoSize(1280, 720)))
        // 90 度回した 720x1280 を横長の画面へ: 左右に余白
        assertEquals(Fit(622, 0, 675, 1200), Choices.fit(1920, 1200, Choices.rotated(VideoSize(1280, 720), 90)))
        assertEquals(Fit(0, 0, 1000, 500), Choices.fit(1000, 500, VideoSize(0, 0)))
    }

    @Test
    fun rotatedSwapsOnlyForQuarterTurns() {
        assertEquals(VideoSize(720, 1280), Choices.rotated(VideoSize(1280, 720), 270))
        assertEquals(VideoSize(1280, 720), Choices.rotated(VideoSize(1280, 720), 180))
    }

    /** 画面の四隅(左下・右下・左上・右上)が、絵のどの隅を写すか。 */
    private fun corners(deg: Int): List<Pair<Float, Float>> = Choices.texCoords(deg).toList().chunked(2).map { it[0] to it[1] }

    @Test
    fun texCoordsRotateClockwise() {
        val bl = 0f to 0f
        val br = 1f to 0f
        val tl = 0f to 1f
        val tr = 1f to 1f
        assertEquals(listOf(bl, br, tl, tr), corners(0))
        // 時計回り 90 度: 画面の左上には絵の左下、右上には絵の左上が来る
        assertEquals(listOf(br, tr, bl, tl), corners(90))
        assertEquals(listOf(tr, tl, br, bl), corners(180))
        // 時計回り 270 度(反時計回り 90 度): 画面の左上には絵の右上
        assertEquals(listOf(tl, bl, tr, br), corners(270))
    }

    // ---- キーフレーム(D-4) ----

    @Test
    fun keyframeEveryTwoSeconds() {
        val k = KeyframeClock()
        assertFalse(k.poll(0)) // 最初はエンコーダーがキーフレームを出すので頼まない
        k.onOutput(true, 0)
        assertFalse(k.poll(1_999))
        assertTrue(k.poll(2_000))
        assertFalse(k.poll(2_100)) // 頼んだ直後は頼み直さない
        assertTrue(k.poll(2_500)) // まだ出ていなければ 500 ms 後にもう一度
        k.onOutput(true, 2_533)
        assertFalse(k.poll(4_000))
        assertTrue(k.poll(4_533))
    }

    @Test
    fun keyframeOnRequestAndWhenFirstIsNotKey() {
        val k = KeyframeClock()
        k.onOutput(false, 0) // 最初の 1 枚がキーフレームでない
        assertTrue(k.poll(10))
        k.onOutput(true, 40)
        assertFalse(k.poll(100))
        k.request() // PC の RequestKeyframe
        assertTrue(k.poll(600))
        k.onOutput(false, 633)
        assertFalse(k.poll(700))
        assertTrue(k.poll(1_100)) // 出るまで頼み続ける
        k.onOutput(true, 1_133)
        assertFalse(k.poll(1_700))
    }

    // ---- Annex B ----

    private fun hex(s: String) = ByteArray(s.length / 2) { s.substring(it * 2, it * 2 + 2).toInt(16).toByte() }

    // dtab の実物(§8.1 の先頭 32 バイト): SPS・PPS・IDR の頭
    private val dtabHead = hex("000000016742e033ab402802dc800000000128ee3c800000000125b8200dffda")
    private val sps = hex("6742e033ab402802dc80")
    private val pps = hex("28ee3c80")

    @Test
    fun splitsNalsWithThreeAndFourByteStartCodes() {
        val n = AnnexB.nals(dtabHead)
        assertEquals(listOf(7, 8, 5), n.map { AnnexB.type(it) })
        assertArrayEquals(sps, n[0])
        assertArrayEquals(pps, n[1])
        assertEquals(listOf(1, 1), AnnexB.nals(hex("000001419a00000001419b")).map { AnnexB.type(it) })
        assertEquals(emptyList<ByteArray>(), AnnexB.nals(hex("0102")))
    }

    @Test
    fun parameterSetsFromCsd() {
        val (s, p) = AnnexB.parameterSets(dtabHead)
        assertArrayEquals(sps, s)
        assertArrayEquals(pps, p)
        // csd-0 と csd-1 が別々(probe の出力の形式: csd-0 14 バイト、csd-1 8 バイト)
        assertNull(AnnexB.parameterSets(hex("000000016742e033ab402802dc80")).second)
        assertNull(AnnexB.parameterSets(hex("0000000128ee3c80")).first)
    }

    @Test
    fun keyframeGetsParameterSetsInFront() {
        val idr = hex("0000000125b8200dffda0000000125b8")
        assertFalse(AnnexB.startsWithSps(idr))
        val out = AnnexB.withParameterSets(sps, pps, idr)
        assertEquals(listOf(7, 8, 5, 5), AnnexB.nals(out).map { AnnexB.type(it) }) // 2 スライスはそのまま 1 つの data に
        assertTrue(AnnexB.startsWithSps(out))
        assertTrue(AnnexB.startsWithSps(dtabHead))
    }

    @Test
    fun profileFromSpsNotFromRequest() {
        assertEquals("baseline", AnnexB.profileName(sps)) // 66(Main を頼んでも TOPAZ はこれ)
        assertEquals("main", AnnexB.profileName(hex("674d401f")))
        assertEquals("high", AnnexB.profileName(hex("67640028")))
        assertEquals("baseline", AnnexB.profileName(ByteArray(0)))
    }
}
