// カメラ 1 つ → SurfaceTexture → OpenGL ES(GlBridge)→ エンコーダーの入力の面、の経路で H.264 を作り続ける(probe を写した物。
// dtab はカメラをエンコーダーの面へ直接向けると 1 枚も出ない)。出力は 1 バッファ = 1 アクセスユニットのまま Sink へ渡し、
// キーフレームには SPS・PPS を前に付ける。start() で専用のスレッドを起こす。close() はどのスレッドからでも何度でもよい。
package io.github.takosasidev.campane.camera

import android.Manifest
import android.annotation.SuppressLint
import android.content.Context
import android.content.pm.PackageManager
import android.hardware.camera2.CameraCaptureSession
import android.hardware.camera2.CameraCharacteristics
import android.hardware.camera2.CameraDevice
import android.hardware.camera2.CameraManager
import android.hardware.camera2.CaptureRequest
import android.media.MediaCodec
import android.media.MediaCodecInfo
import android.media.MediaCodecInfo.CodecProfileLevel
import android.media.MediaFormat
import android.os.Bundle
import android.os.Handler
import android.os.HandlerThread
import android.os.SystemClock
import android.util.Range
import android.view.Surface
import java.io.Closeable
import java.util.concurrent.CountDownLatch
import java.util.concurrent.TimeUnit
import java.util.concurrent.atomic.AtomicBoolean

/** [sizes] は選んだ大きさとそれより下の段(上から順に試す)。[facing] は back・front。 */
class CastParams(
    val cameraId: String,
    val facing: String,
    val sizes: List<VideoSize>,
    val fps: Int,
    val torch: Boolean,
    val rotationDegrees: Int,
)

/** StreamConfig の中身。[sps]・[pps] は開始コードなしの NAL。 */
class EncodedStream(
    val width: Int, val height: Int, val fps: Int, val profile: String,
    val sps: ByteArray, val pps: ByteArray, val camera: String, val rotationDegrees: Int,
)

class CameraEncoder(
    private val context: Context,
    private val params: CastParams,
    private val sink: Sink,
    private val log: (String) -> Unit,
) : Closeable {

    /** 呼ばれるのはエンコーダーのスレッドから。 */
    interface Sink {
        /** 最初の 1 回だけ(VideoFrame より前)。 */
        fun onConfig(stream: EncodedStream)

        /** [captureUs] は System.nanoTime / 1000 の時計。[data] は 1 アクセスユニット丸ごとの Annex B。 */
        fun onFrame(key: Boolean, captureUs: Long, data: ByteArray)

        /** close() の後には呼ばない。 */
        fun onFailure(failure: Failure)
    }

    enum class Failure { CAMERA_OPEN, CAMERA_LOST, ENCODER }

    private class Fail(val failure: Failure, message: String) : Exception(message)

    private class Opened(val codec: MediaCodec, val input: Surface, val cameraSurface: Surface, val size: VideoSize)

    private companion object {
        /** プロセスで 1 つ: 経路は同時に 1 本だけ動かす。 */
        val ONE_AT_A_TIME = Any()
    }

    @Volatile private var closed = false
    @Volatile private var lost = false
    @Volatile private var camera: CameraDevice? = null
    @Volatile private var bridge: GlBridge? = null
    @Volatile private var session: CameraCaptureSession? = null
    @Volatile private var request: CaptureRequest.Builder? = null
    @Volatile private var torch = params.torch
    @Volatile private var preview: PreviewTarget? = null
    private var hasFlash = false
    private val keys = KeyframeClock()
    private val thread = HandlerThread("CamPaneCamera").apply { start() }
    private val handler = Handler(thread.looper)

    fun start() {
        Thread(::run, "CamPaneEncoder").start()
    }

    /** カメラを閉じ、プレビューを外し、GL の片付けを頼む。エンコーダーの片付けはエンコーダーのスレッドの最後で行う。 */
    override fun close() {
        if (closed) return
        closed = true
        try {
            camera?.close()
        } catch (e: Exception) {
            log("camera close: $e")
        }
        bridge?.let {
            it.setPreview(null) // 次に開く物が同じ SurfaceView に描けるよう、先に手を離す
            it.release(wait = false)
        }
    }

    /** 次の 1 枚をキーフレームにする(PC の RequestKeyframe・送りの詰まり)。 */
    fun requestKeyframe() = keys.request()

    fun setTorch(on: Boolean) {
        torch = on
        handler.post { repeat() }
    }

    fun setPreview(target: PreviewTarget?) {
        preview = target
        bridge?.setPreview(target)
    }

    /**
     * 開き直し(切り替え・大きさ・フレームレート)では、前の経路の片付け(finally)が終わってから次を始める
     * (TOPAZ が 2 本同時に開けるかは確かめていない。開けないと「この大きさは駄目」と読んで 1 段下げてしまうため)。
     */
    private fun run() = synchronized(ONE_AT_A_TIME) { runAlone() }

    private fun runAlone() {
        var opened: Opened? = null
        try {
            val manager = context.getSystemService(CameraManager::class.java) ?: throw Fail(Failure.CAMERA_OPEN, "no CameraManager")
            val chars = try {
                manager.getCameraCharacteristics(params.cameraId)
            } catch (e: Exception) {
                throw Fail(Failure.CAMERA_OPEN, "characteristics: $e")
            }
            hasFlash = chars.get(CameraCharacteristics.FLASH_INFO_AVAILABLE) == true
            for (size in params.sizes) {
                if (closed) return
                try {
                    opened = openEncoder(size)
                    break
                } catch (e: Exception) {
                    log("encoder $size could not start: $e")
                }
            }
            val o = opened ?: throw Fail(Failure.ENCODER, "no size could start (${params.sizes})")
            if (closed) return // 閉じた後にカメラを開きにいかない(同じ ID を開く次の経路を切断させないため)
            val cam = openCamera(manager)
            session = createSession(cam, o.cameraSurface)
            val ranges = chars.get(CameraCharacteristics.CONTROL_AE_AVAILABLE_TARGET_FPS_RANGES)?.map { it.lower to it.upper }.orEmpty()
            val fps = Choices.fpsRange(ranges, params.fps)
            request = cam.createCaptureRequest(CameraDevice.TEMPLATE_RECORD).apply {
                addTarget(o.cameraSurface)
                if (fps != null) set(CaptureRequest.CONTROL_AE_TARGET_FPS_RANGE, Range(fps.first, fps.second))
            }
            handler.post { repeat() }
            log("camera ${params.cameraId} ${params.facing} ${o.size}@${params.fps} ae=${fps ?: "default"} rot=${params.rotationDegrees}")
            drain(o.codec, o.size)
        } catch (e: Fail) {
            if (!closed) {
                log("cast failed: ${e.failure} ${e.message}")
                sink.onFailure(e.failure)
            }
        } catch (e: Exception) {
            if (!closed) {
                log("cast failed: $e")
                sink.onFailure(if (camera == null) Failure.CAMERA_OPEN else Failure.CAMERA_LOST)
            }
        } finally {
            try {
                camera?.close()
            } catch (e: Exception) {
                log("camera close: $e")
            }
            camera = null
            bridge?.let { if (!it.release()) log("GL release did not finish in 2 s") }
            bridge = null
            try {
                session?.close()
            } catch (e: Exception) {
                // カメラを閉じた後は投げることがある
            }
            session = null
            opened?.let {
                try {
                    it.codec.stop()
                } catch (e: Exception) {
                    // 始まる前に落ちたときは IllegalStateException。release はする
                }
                it.codec.release()
                it.input.release()
            }
            thread.quitSafely()
        }
    }

    /** エンコーダーを作って始め、GL の橋を用意する。どこかで駄目なら作った物を片付けて投げる(呼ぶ側が 1 段下げる)。 */
    private fun openEncoder(size: VideoSize): Opened {
        val codec = createEncoder(size)
        var input: Surface? = null
        try {
            input = codec.createInputSurface()
            codec.start()
            val b = GlBridge(input, size.width, size.height, params.rotationDegrees, log)
            bridge = b
            val cameraSurface = b.start()
            b.setPreview(preview)
            if (closed) b.release(wait = false)
            return Opened(codec, input, cameraSurface, size)
        } catch (e: Exception) {
            bridge?.release()
            bridge = null
            try {
                codec.stop()
            } catch (_: Exception) {
            }
            codec.release()
            input?.release()
            throw e
        }
    }

    /** probe と同じ: Main を頼み、configure で断られたら Baseline。B フレームは使わない。 */
    private fun createEncoder(size: VideoSize): MediaCodec {
        val probe = MediaCodec.createEncoderByType(Devices.MIME)
        val name = probe.name
        val caps = try {
            probe.codecInfo.getCapabilitiesForType(Devices.MIME)
        } finally {
            probe.release()
        }
        val want = if (size.height >= 1080) CodecProfileLevel.AVCLevel4 else if (size.height >= 720) CodecProfileLevel.AVCLevel31 else CodecProfileLevel.AVCLevel3
        for (profile in listOf(CodecProfileLevel.AVCProfileMain, CodecProfileLevel.AVCProfileBaseline)) {
            val max = caps.profileLevels.filter { it.profile == profile }.maxOfOrNull { it.level }
            if (max == null && profile == CodecProfileLevel.AVCProfileMain) continue
            val format = MediaFormat.createVideoFormat(Devices.MIME, size.width, size.height).apply {
                setInteger(MediaFormat.KEY_COLOR_FORMAT, MediaCodecInfo.CodecCapabilities.COLOR_FormatSurface)
                setInteger(MediaFormat.KEY_BIT_RATE, Choices.bitrate(size))
                setInteger(MediaFormat.KEY_FRAME_RATE, params.fps)
                setInteger(MediaFormat.KEY_I_FRAME_INTERVAL, 2)
                setInteger(MediaFormat.KEY_PROFILE, profile)
                setInteger(MediaFormat.KEY_LEVEL, if (max == null) want else minOf(want, max))
                // KEY_MAX_B_FRAMES は API 29 なので文字で入れる(古い端末は知らない鍵を無視する)。
                setInteger("max-bframes", 0)
            }
            val codec = MediaCodec.createByCodecName(name)
            try {
                codec.configure(format, null, null, MediaCodec.CONFIGURE_FLAG_ENCODE)
                log("encoder $name $size profile=$profile")
                return codec
            } catch (e: Exception) {
                codec.release()
                log("encoder $name refused profile $profile: $e")
            }
        }
        throw IllegalStateException("Main も Baseline も configure できなかった")
    }

    // 権限の宣言は app のマニフェスト(このライブラリは宣言を持たない)。実行時の確かめはすぐ下で行う
    @SuppressLint("MissingPermission")
    private fun openCamera(manager: CameraManager): CameraDevice {
        if (context.checkSelfPermission(Manifest.permission.CAMERA) != PackageManager.PERMISSION_GRANTED) {
            throw Fail(Failure.CAMERA_OPEN, "no CAMERA permission")
        }
        val latch = CountDownLatch(1)
        var device: CameraDevice? = null
        var error = ""
        val gaveUp = AtomicBoolean(false)
        try {
            manager.openCamera(params.cameraId, object : CameraDevice.StateCallback() {
                override fun onOpened(d: CameraDevice) {
                    if (closed || gaveUp.get()) {
                        d.close()
                    } else {
                        device = d
                        camera = d
                    }
                    latch.countDown()
                }

                // 開いた後に来たら「途中で取られた」(電話やほかのアプリ。§10)
                override fun onDisconnected(d: CameraDevice) {
                    d.close()
                    if (latch.count == 0L) lost = true else error = "disconnected"
                    latch.countDown()
                }

                override fun onError(d: CameraDevice, code: Int) {
                    d.close()
                    if (latch.count == 0L) lost = true else error = "onError $code"
                    latch.countDown()
                }
            }, handler)
        } catch (e: Exception) {
            throw Fail(Failure.CAMERA_OPEN, "openCamera: $e")
        }
        if (!latch.await(5, TimeUnit.SECONDS)) {
            gaveUp.set(true)
            throw Fail(Failure.CAMERA_OPEN, "camera did not open in 5 s")
        }
        return device ?: throw Fail(Failure.CAMERA_OPEN, "camera did not open: $error")
    }

    @Suppress("DEPRECATION") // createCaptureSession(List) は API 30 で非推奨だが、API 24 で使えるのはこれ
    private fun createSession(cam: CameraDevice, surface: Surface): CameraCaptureSession {
        val latch = CountDownLatch(1)
        var result: CameraCaptureSession? = null
        try {
            cam.createCaptureSession(listOf(surface), object : CameraCaptureSession.StateCallback() {
                override fun onConfigured(s: CameraCaptureSession) {
                    result = s
                    latch.countDown()
                }

                override fun onConfigureFailed(s: CameraCaptureSession) {
                    latch.countDown()
                }
            }, handler)
        } catch (e: Exception) {
            throw Fail(Failure.CAMERA_OPEN, "createCaptureSession: $e")
        }
        if (!latch.await(5, TimeUnit.SECONDS)) throw Fail(Failure.CAMERA_OPEN, "session did not configure in 5 s")
        return result ?: throw Fail(Failure.CAMERA_OPEN, "onConfigureFailed")
    }

    /** カメラのスレッドで: 繰り返しの撮影を(ライトの値を入れて)出し直す。 */
    private fun repeat() {
        val s = session ?: return
        val b = request ?: return
        if (closed) return
        try {
            if (hasFlash) b.set(CaptureRequest.FLASH_MODE, if (torch) CaptureRequest.FLASH_MODE_TORCH else CaptureRequest.FLASH_MODE_OFF)
            s.setRepeatingRequest(b.build(), null, handler)
        } catch (e: Exception) {
            if (!closed) log("setRepeatingRequest: $e")
        }
    }

    /** 閉じるまで出力を引く。設定(SPS・PPS)が揃ったら 1 度 onConfig、その後の 1 バッファを 1 枚として onFrame。 */
    private fun drain(codec: MediaCodec, size: VideoSize) {
        val info = MediaCodec.BufferInfo()
        var sps: ByteArray? = null
        var pps: ByteArray? = null
        var announced = false
        val syncFrame = Bundle().apply { putInt(MediaCodec.PARAMETER_KEY_REQUEST_SYNC_FRAME, 0) }
        while (!closed) {
            if (lost) throw Fail(Failure.CAMERA_LOST, "camera was taken")
            if (keys.poll(SystemClock.elapsedRealtime())) codec.setParameters(syncFrame)
            val index = codec.dequeueOutputBuffer(info, 10_000)
            if (index == MediaCodec.INFO_OUTPUT_FORMAT_CHANGED) {
                val f = codec.outputFormat
                for (key in listOf("csd-0", "csd-1")) {
                    val buf = f.getByteBuffer(key) ?: continue
                    val bytes = ByteArray(buf.remaining()).also { buf.duplicate().get(it) }
                    val (s, p) = AnnexB.parameterSets(bytes)
                    sps = s ?: sps
                    pps = p ?: pps
                }
            } else if (index >= 0) {
                try {
                    val buffer = codec.getOutputBuffer(index)
                    if (buffer != null && info.size > 0) {
                        val bytes = ByteArray(info.size)
                        buffer.position(info.offset)
                        buffer.limit(info.offset + info.size)
                        buffer.get(bytes)
                        if (info.flags and MediaCodec.BUFFER_FLAG_CODEC_CONFIG != 0) {
                            val (s, p) = AnnexB.parameterSets(bytes)
                            sps = s ?: sps
                            pps = p ?: pps
                        } else if (announced) {
                            val key = info.flags and MediaCodec.BUFFER_FLAG_KEY_FRAME != 0
                            keys.onOutput(key, SystemClock.elapsedRealtime())
                            val data = if (key && !AnnexB.startsWithSps(bytes)) AnnexB.withParameterSets(sps!!, pps!!, bytes) else bytes
                            sink.onFrame(key, info.presentationTimeUs, data)
                        }
                    }
                } finally {
                    codec.releaseOutputBuffer(index, false)
                }
            }
            val s = sps
            val p = pps
            if (!announced && s != null && p != null && !closed) {
                announced = true
                sink.onConfig(
                    EncodedStream(size.width, size.height, params.fps, AnnexB.profileName(s), s, p, params.facing, params.rotationDegrees),
                )
            }
        }
    }
}
