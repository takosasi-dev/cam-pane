// app の単体テスト: ログのファイル(TabSpan FR-28 と同じ決まり)、状態の見せ方(toneOf・ファインダーの四隅の矩形)、
// AC-8(manifest の権限が 3 行だけ・音の API の呼び出しが 0 件)、AC-9(HTTP のクライアントの使用が 0 件)。
package io.github.takosasidev.campane

import io.github.takosasidev.campane.camera.Fit
import io.github.takosasidev.campane.camera.VideoSize
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Rule
import org.junit.Test
import org.junit.rules.TemporaryFolder
import java.io.File
import java.io.RandomAccessFile
import java.util.TimeZone

class AppTest {
    @get:Rule val tmp = TemporaryFolder()

    private val utc = TimeZone.getTimeZone("UTC")
    private val day = 24L * 60 * 60 * 1000
    /** 2026-11-24 12:00 UTC */
    private val noon = 1_795_521_600_000L

    // ---- ログ ----

    @Test
    fun writesDatedFileWithLevelAndMessage() {
        val log = FileLog(tmp.root, { noon }, utc)
        log.write('I', "session started")
        assertEquals("2026-11-24 12:00:00.000 I session started\n", File(tmp.root, "campane-20261124.log").readText())
    }

    @Test
    fun over5MbSwitchesToNewFile() {
        val log = FileLog(tmp.root, { noon }, utc)
        val f = File(tmp.root, "campane-20261124.log")
        RandomAccessFile(f, "rw").use { it.setLength(FileLog.MAX_BYTES - 10) }
        log.write('I', "short")
        assertEquals(FileLog.MAX_BYTES - 10, File(tmp.root, "campane-20261124-1.log").length())
        assertTrue(f.readText().endsWith("I short\n"))
    }

    @Test
    fun startupDeletes15DaysOldAndKeeps14() {
        listOf("campane-20261109.log", "campane-20261109-1.log", "campane-20261110.log", "campane-20261124.log", "other.txt")
            .forEach { File(tmp.root, it).writeText("x") }
        FileLog(tmp.root, { noon }, utc).deleteOld()
        assertFalse(File(tmp.root, "campane-20261109.log").exists())
        assertFalse(File(tmp.root, "campane-20261109-1.log").exists())
        assertTrue(File(tmp.root, "campane-20261110.log").exists())
        assertTrue(File(tmp.root, "campane-20261124.log").exists())
        assertTrue(File(tmp.root, "other.txt").exists())
    }

    @Test
    fun dayChangeStartsNewFile() {
        var t = noon
        val log = FileLog(tmp.root, { t }, utc)
        log.write('I', "a")
        t += day
        log.write('W', "b")
        assertEquals(listOf("campane-20261124.log", "campane-20261125.log"), log.files().map { it.name })
    }

    // ---- 状態の見せ方 ----

    @Test
    fun toneFollowsMessage() {
        assertEquals(Tone.IDLE, toneOf(UiState()))
        assertEquals(Tone.BUSY, toneOf(UiState(busy = true, message = UiText(R.string.status_route_usb))))
        assertEquals(Tone.PROBLEM, toneOf(UiState(message = UiText(R.string.cast_permission))))
        assertEquals(Tone.PROBLEM, toneOf(UiState(message = UiText(R.string.cast_pc_stopped))))
        assertEquals(Tone.PROBLEM, toneOf(UiState(message = UiText(R.string.cast_not_connected))))
        assertEquals(Tone.OK, toneOf(UiState(screen = Screen.PAIRING, message = UiText(R.string.pair_done, "PC"))))
        // ホームのカードだけ: PC 側で止めたのは待機の形、本当の問題は問題のまま
        assertEquals(Tone.IDLE, cardTone(UiState(message = UiText(R.string.cast_pc_stopped))))
        assertEquals(Tone.PROBLEM, cardTone(UiState(message = UiText(R.string.cast_not_connected))))
        assertEquals(Tone.PROBLEM, cardTone(UiState(message = UiText(R.string.cast_open_failed))))
    }

    /** 操作が出ている間は、下のかぎ括弧を操作の帯の上へ逃がす。 */
    @Test
    fun finderBottomClearsControls() {
        val r = Fit(0, 80, 2560, 1440)
        assertEquals(1480f, finderBottom(r, 40f, null, 24f), 0f)
        assertEquals(1276f, finderBottom(r, 40f, 1300f, 24f), 0f)
        // 帯が低くて重ならないなら動かさない
        assertEquals(1480f, finderBottom(r, 40f, 1560f, 24f), 0f)
    }

    /** ファインダーの四隅は GL が絵を描く矩形に合わせる(dtab の 2560x1600 で)。 */
    @Test
    fun finderRectFollowsPreviewFit() {
        assertEquals(Fit(0, 80, 2560, 1440), finderRect(2560, 1600, VideoSize(1280, 720), 0))
        assertEquals(Fit(213, 0, 2133, 1600), finderRect(2560, 1600, VideoSize(640, 480), 180))
        // 90 度回すと縦長の絵になり、左右が空く
        assertEquals(Fit(830, 0, 900, 1600), finderRect(2560, 1600, VideoSize(1920, 1080), 90))
        // 大きさがまだ分からないときは画面全体
        assertEquals(Fit(0, 0, 2560, 1600), finderRect(2560, 1600, null, 0))
    }

    // ---- 検査(AC-8・AC-9) ----

    @Test
    fun AC8_manifestAsksOnlyThreePermissions() {
        val manifest = File("src/main/AndroidManifest.xml").readText() // 単体テストは app のフォルダで動く
        val permissions = Regex("<uses-permission[^>]*android:name=\"([^\"]+)\"").findAll(manifest).map { it.groupValues[1] }.toList()
        assertEquals(
            listOf("android.permission.INTERNET", "android.permission.ACCESS_NETWORK_STATE", "android.permission.CAMERA"),
            permissions,
        )
        // ライブラリのマニフェストも権限を足さない
        for (lib in listOf("../link", "../camera")) {
            assertFalse(lib, File("$lib/src/main/AndroidManifest.xml").readText().contains("uses-permission"))
        }
    }

    /** 端末側の本体のソース(probe を除く)。 */
    private fun sources(): List<File> = listOf("src/main", "../link/src/main", "../camera/src/main")
        .flatMap { File(it).walkTopDown().filter { f -> f.isFile && (f.extension == "kt" || f.extension == "xml") }.toList() }

    @Test
    fun AC8_noAudioApi() {
        val audio = Regex("""\b(AudioRecord|AudioTrack|MediaRecorder|MediaPlayer|SoundPool|AudioManager|RECORD_AUDIO|ToneGenerator|AAudio)\b""")
        val files = sources()
        assertTrue(files.size >= 15)
        files.forEach { assertFalse(it.path, audio.containsMatchIn(it.readText())) }
    }

    @Test
    fun AC9_noHttpClient() {
        val http = Regex("""\b(HttpURLConnection|HttpsURLConnection|OkHttp|okhttp3|HttpClient|URLConnection|openConnection|java\.net\.URL)\b""")
        sources().forEach { assertFalse(it.path, http.containsMatchIn(it.readText())) }
    }
}
