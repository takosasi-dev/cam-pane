// 映す大きさ・向き・フレームレートの範囲・ビットレートの決め方と、プレビューの矩形と回し方(Android に触らない純粋な関数)。
// 大きさの候補は決まった段(1920x1080・1280x720・640x480)のうち、カメラが出せてエンコーダーが受ける物(D-3)。
// 向きは Camera2 の SENSOR_ORIENTATION の式(背面は sensor - 画面の回転、前面は sensor + 画面の回転)。実機で未確認。
package io.github.takosasidev.campane.camera

data class VideoSize(val width: Int, val height: Int) {
    val pixels: Long get() = width.toLong() * height

    override fun toString() = "${width}x$height"
}

/** 縦横比を保って収めた矩形(左下か左上かは呼ぶ側の座標の決まりのまま。中央に置くのでどちらでも同じ)。 */
data class Fit(val x: Int, val y: Int, val width: Int, val height: Int)

object Choices {
    val LADDER = listOf(VideoSize(1920, 1080), VideoSize(1280, 720), VideoSize(640, 480))
    val DEFAULT = VideoSize(1280, 720)
    const val DEFAULT_FPS = 30

    /** カメラが出せて([cameraSizes])、エンコーダーがその fps で受ける([encoderOk])段。大きい順。 */
    fun candidates(cameraSizes: Collection<VideoSize>, fps: Int, encoderOk: (VideoSize, Int) -> Boolean): List<VideoSize> =
        LADDER.filter { it in cameraSizes && encoderOk(it, fps) }

    /** 1280x720 があればそれ、無ければそれより小さい最初の物、それも無ければ一番小さい物。 */
    fun preferred(candidates: List<VideoSize>): VideoSize? =
        candidates.firstOrNull { it == DEFAULT } ?: candidates.firstOrNull { it.pixels < DEFAULT.pixels } ?: candidates.lastOrNull()

    /** [chosen] とそれより下の段(開けなければ 1 段ずつ下げる。§10)。 */
    fun fromDown(candidates: List<VideoSize>, chosen: VideoSize): List<VideoSize> {
        val i = candidates.indexOf(chosen)
        return if (i < 0) candidates.filter { it.pixels <= chosen.pixels } else candidates.drop(i)
    }

    /** 絵を時計回りに何度回して見るべきか(0・90・180・270)。[displayDegrees] は Display.getRotation を度にした物。 */
    fun rotation(sensorOrientation: Int, front: Boolean, displayDegrees: Int): Int =
        if (front) (sensorOrientation + displayDegrees) % 360 else (sensorOrientation - displayDegrees + 360) % 360

    /** 上限が [fps] の範囲のうち、下限が一番高い物([下限, 上限])。古い HAL の 1000 倍の値も受ける。無ければ null。 */
    fun fpsRange(ranges: List<Pair<Int, Int>>, fps: Int): Pair<Int, Int>? =
        ranges.filter { it.second == fps || it.second == fps * 1000 }.maxByOrNull { it.first }

    /** ponytail: 1280x720 で 4 Mbps(probe で通った値)を画素の数で伸ばすだけ。Q-4 で決まったら差し替える。 */
    fun bitrate(size: VideoSize): Int = (4_000_000L * size.pixels / DEFAULT.pixels).coerceIn(1_000_000L, 8_000_000L).toInt()

    /** 回した後の大きさ(90・270 は幅と高さが入れ替わる)。 */
    fun rotated(size: VideoSize, degrees: Int): VideoSize = if (degrees == 90 || degrees == 270) VideoSize(size.height, size.width) else size

    /** [view] の中に [video] を縦横比を保って中央に収める。映像の大きさが分からないときは全体。 */
    fun fit(viewWidth: Int, viewHeight: Int, video: VideoSize): Fit {
        if (viewWidth <= 0 || viewHeight <= 0) return Fit(0, 0, 0, 0)
        if (video.width <= 0 || video.height <= 0) return Fit(0, 0, viewWidth, viewHeight)
        return if (viewWidth.toLong() * video.height <= viewHeight.toLong() * video.width) {
            val h = (viewWidth.toLong() * video.height / video.width).toInt()
            Fit(0, (viewHeight - h) / 2, viewWidth, h)
        } else {
            val w = (viewHeight.toLong() * video.width / video.height).toInt()
            Fit((viewWidth - w) / 2, 0, w, viewHeight)
        }
    }

    /**
     * 絵を時計回りに [degrees] 回して描くときの、四隅(画面の左下・右下・左上・右上の順)に当てるテクスチャの座標(s, t)。
     * テクスチャの (0, 0) は絵の左下。SurfaceTexture の変換の行列はこの後に掛ける。
     */
    fun texCoords(degrees: Int): FloatArray = when (degrees) {
        90 -> floatArrayOf(1f, 0f, 1f, 1f, 0f, 0f, 0f, 1f)
        180 -> floatArrayOf(1f, 1f, 0f, 1f, 1f, 0f, 0f, 0f)
        270 -> floatArrayOf(0f, 1f, 0f, 0f, 1f, 1f, 1f, 0f)
        else -> floatArrayOf(0f, 0f, 1f, 0f, 0f, 1f, 1f, 1f)
    }
}
