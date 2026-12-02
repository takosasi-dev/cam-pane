// 接続と映す流れ(Activity の外に 1 つだけ持つ): ペアリング、「映す」で Hello から StreamConfig・VideoFrame まで、Ping への Pong、
// RequestKeyframe・Stats・Notice(stop) の受け、送りの待ち行列(SendQueue)、カメラの開け閉め(Caster が止める口を 1 つにする)。
// つなぐのは「映す」を押したときだけ。映している途中で切れたら、カメラを閉じてホームへ戻る(自動でつなぎ直さない)。画面の状態は [ui]。
package io.github.takosasidev.campane

import android.content.Context
import android.net.ConnectivityManager
import android.os.Build
import android.os.Handler
import android.os.Looper
import android.os.SystemClock
import android.view.Surface
import android.view.WindowManager
import androidx.annotation.StringRes
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import io.github.takosasidev.campane.camera.CameraEncoder
import io.github.takosasidev.campane.camera.CameraInfo
import io.github.takosasidev.campane.camera.CastParams
import io.github.takosasidev.campane.camera.Choices
import io.github.takosasidev.campane.camera.Devices
import io.github.takosasidev.campane.camera.EncodedStream
import io.github.takosasidev.campane.camera.PreviewTarget
import io.github.takosasidev.campane.camera.VideoSize
import io.github.takosasidev.campane.link.Attempt
import io.github.takosasidev.campane.link.Base64Codec
import io.github.takosasidev.campane.link.ConnectOrder
import io.github.takosasidev.campane.link.Discovery
import io.github.takosasidev.campane.link.FingerprintMismatchException
import io.github.takosasidev.campane.link.HelloMsg
import io.github.takosasidev.campane.link.Ipv4
import io.github.takosasidev.campane.link.LinkSocket
import io.github.takosasidev.campane.link.MessageType
import io.github.takosasidev.campane.link.Messages
import io.github.takosasidev.campane.link.PROTOCOL_VERSION
import io.github.takosasidev.campane.link.PairChallengeMsg
import io.github.takosasidev.campane.link.PairRequestMsg
import io.github.takosasidev.campane.link.PairStore
import io.github.takosasidev.campane.link.PairingCode
import io.github.takosasidev.campane.link.PcEntry
import io.github.takosasidev.campane.link.ReasonMsg
import io.github.takosasidev.campane.link.Route
import io.github.takosasidev.campane.link.StreamConfigMsg
import java.io.EOFException
import java.net.InetAddress
import java.net.ProtocolException
import java.net.SocketTimeoutException
import java.security.SecureRandom
import java.util.concurrent.Executors
import java.util.concurrent.ScheduledFuture
import java.util.concurrent.TimeUnit
import java.util.concurrent.atomic.AtomicInteger
import java.util.concurrent.atomic.AtomicLong
import kotlin.concurrent.thread

enum class Screen { HOME, PAIRING, CAST, SETTINGS }

/** 文言はリソースの番号と引数で持ち、画面で文字にする。 */
class UiText(@StringRes val id: Int, vararg val args: Any)

data class UiState(
    val screen: Screen = Screen.HOME,
    val pcs: List<PcEntry> = emptyList(),
    /** つないでいる途中(ホームのボタンを「やめる」にする)。 */
    val busy: Boolean = false,
    val message: UiText? = null,
    val pairCode: String? = null,
    /** 帯「送信中 → {PC 名}」の PC 名。 */
    val pcName: String = "",
    /** 映す画面でカメラが止まっている理由(null なら送信中)。 */
    val castMessage: UiText? = null,
    val cameraCount: Int = 0,
    val hasFlash: Boolean = false,
    val torch: Boolean = false,
    /** 選べる大きさ(D-3)と選んでいる物。1 段下げて開いたときは開けた物に替える。 */
    val sizes: List<VideoSize> = emptyList(),
    val size: VideoSize? = null,
    val fps: Int = Choices.DEFAULT_FPS,
    /** プレビューの絵を回す角度(画面がファインダーの四隅を絵の矩形に合わせるためだけに読む)。 */
    val rotation: Int = 0,
    /** 診断の重ね表示(保存する)。 */
    val showOverlay: Boolean = false,
    val sentFps: Int = 0,
    val dropped: Int = 0,
    val pcShown: Int = 0,
    val pcDropped: Int = 0,
    val pcErrors: Int = 0,
)

class Connector private constructor(context: Context) {
    private val app = context
    private val store = PairStore(context)
    private val prefs = context.getSharedPreferences("campane_app", Context.MODE_PRIVATE)
    private val connectivity = context.getSystemService(ConnectivityManager::class.java)
    private val main = Handler(Looper.getMainLooper())
    /** 1 秒の刻みと、閉じる前の Bye を受け持つ。 */
    private val worker = Executors.newSingleThreadScheduledExecutor()
    private val caster = Caster<CameraEncoder>()
    private val queue = SendQueue(BACKLOG_LIMIT)
    private val seq = AtomicLong()
    private val sent = AtomicInteger()
    private val cameras: List<CameraInfo> by lazy { Devices.cameras(app).also { AppLog.i("cameras ${it.map { c -> "${c.id}:${c.facing}${if (c.hasFlash) "+light" else ""}" }}") } }
    private val encoderOk by lazy { Devices.encoderSupport() }

    var ui by mutableStateOf(UiState(pcs = store.list(), showOverlay = prefs.getBoolean(KEY_OVERLAY, false)))
        private set

    /** 増やすと、走っている接続・ペアリングの流れは画面を触らずに抜ける。 */
    @Volatile private var gen = 0
    @Volatile private var socket: LinkSocket? = null
    /** HelloAck(ok) を受けた後だけ真(認証の前に映像を送らない)。 */
    @Volatile private var streaming = false
    // ここから下はメインスレッドだけが触る
    private var cameraIndex = 0
    private var preview: PreviewTarget? = null

    // ---- 画面から呼ぶ(メインスレッド) ----

    /** 「映す」(カメラの権限は画面の側で確かめ済み)。PC につなぎ、HelloAck(ok) でカメラを開く。 */
    fun cast() {
        val my = stopCurrent()
        ui = ui.copy(screen = Screen.HOME, busy = true, message = UiText(R.string.status_connecting), pcs = store.list())
        thread(name = "CamPaneLink") { sessionLoop(my) }
    }

    fun permissionDenied() {
        ui = ui.copy(message = UiText(R.string.cast_permission))
    }

    /** ホームの「やめる」・映す画面の「止める」と戻る。 */
    fun cancel() = castEvent(CastEvent.STOP_BUTTON)

    /**
     * 裏に回った・画面が消えた(onStop)。映す画面ならカメラとエンコーダーだけ閉じ、接続は残す(Bye を送らない。FR-3・AC-7)。
     * つなぐ途中なら止める(裏でつながってカメラを開かないように)。設定の画面(共有の画面を開いた時など)はそのまま。
     */
    fun onBackground() {
        when {
            ui.screen == Screen.PAIRING -> cancelPairing()
            ui.screen == Screen.CAST -> castEvent(CastEvent.BACKGROUND)
            ui.busy -> castEvent(CastEvent.STOP_BUTTON)
        }
    }

    fun startPairing() {
        val my = stopCurrent()
        ui = ui.copy(screen = Screen.PAIRING, busy = true, pairCode = null, message = UiText(R.string.pair_searching))
        thread(name = "CamPanePair") { pairLoop(my) }
    }

    fun cancelPairing() {
        stopCurrent()
        ui = ui.copy(screen = Screen.HOME, busy = false, message = null, pairCode = null, pcs = store.list())
    }

    /** 映す画面で止まっているとき(カメラを取られた・開けなかった)の「映す」。接続はそのまま。 */
    fun restartCamera() {
        if (ui.screen == Screen.CAST && streaming) startCamera()
    }

    /** 前面と背面を順に替える。ライトは消してから替える(§10)。 */
    fun switchCamera() {
        if (cameras.size < 2) return
        cameraIndex = (cameraIndex + 1) % cameras.size
        ui = ui.copy(torch = false)
        refreshChoices(keep = ui.size)
        if (caster.current != null) startCamera()
    }

    fun setSize(size: VideoSize) {
        if (size == ui.size) return
        ui = ui.copy(size = size)
        if (caster.current != null) startCamera()
    }

    fun setFps(fps: Int) {
        if (fps == ui.fps) return
        ui = ui.copy(fps = fps)
        refreshChoices(keep = ui.size)
        if (caster.current != null) startCamera()
    }

    fun setTorch(on: Boolean) {
        ui = ui.copy(torch = on)
        caster.current?.setTorch(on)
    }

    /** 映す画面の SurfaceView の面(消えたら null)。 */
    fun previewChanged(surface: Surface?, width: Int, height: Int) {
        preview = surface?.let { PreviewTarget(it, width, height) }
        caster.current?.setPreview(preview)
    }

    fun setOverlay(on: Boolean) {
        prefs.edit().putBoolean(KEY_OVERLAY, on).apply()
        ui = ui.copy(showOverlay = on)
    }

    fun openSettings() {
        stopCurrent()
        ui = ui.copy(screen = Screen.SETTINGS, busy = false, message = null, pcs = store.list())
    }

    fun closeSettings() {
        ui = ui.copy(screen = Screen.HOME, busy = false, message = null, pcs = store.list())
    }

    /** 手で入れたアドレス。空なら消す。IPv4 の形でなければ偽を返し、保存しない。 */
    fun setManualHost(pcInstanceId: String, text: String): Boolean {
        val host = if (text.isBlank()) null else Ipv4.normalize(text) ?: return false
        store.update(pcInstanceId) { it.copy(manualHost = host) }
        ui = ui.copy(pcs = store.list())
        return true
    }

    /** 端末側の行(指紋とトークン)を消す(TabSpan FR-4)。 */
    fun unpair(pcInstanceId: String) {
        store.remove(pcInstanceId)
        AppLog.i("unpaired a PC")
        ui = ui.copy(pcs = store.list())
    }

    // ---- カメラ(メインスレッド) ----

    /** 止める知らせはすべてここを通る(閉じる呼び出しは Caster が 1 回にする)。[message] は断りの理由で上書きするとき。 */
    private fun castEvent(e: CastEvent, message: UiText? = null) {
        val closed = caster.handle(e)
        if (ui.screen == Screen.CAST) AppLog.i("cast stopped: $e")
        val text = message ?: closed.message?.let { UiText(it) }
        if (closed.endSession) {
            stopCurrent(bye = closed.bye)
            ui = ui.copy(screen = Screen.HOME, busy = false, message = text, pcs = store.list(), castMessage = null, torch = false)
        } else {
            queue.clear()
            ui = ui.copy(castMessage = text, torch = false)
        }
    }

    private fun refreshChoices(keep: VideoSize?) {
        val cam = cameras.getOrNull(cameraIndex)
        val sizes = cam?.let { Choices.candidates(it.sizes, ui.fps, encoderOk) }.orEmpty()
        val size = keep?.takeIf { it in sizes } ?: Choices.preferred(sizes)
        ui = ui.copy(cameraCount = cameras.size, hasFlash = cam?.hasFlash == true, sizes = sizes, size = size)
    }

    /** 今の選び方でカメラとエンコーダーを(開き直して)開く。StreamConfig を送り直し、キーフレームから始まる。 */
    private fun startCamera() {
        if (ui.sizes.isEmpty()) refreshChoices(keep = ui.size)
        val cam = cameras.getOrNull(cameraIndex)
        val size = ui.size
        if (cam == null) return castEvent(CastEvent.CAMERA_OPEN_FAILED)
        if (size == null) return castEvent(CastEvent.NO_ENCODER)
        queue.clear()
        val params = CastParams(
            cam.id, cam.facing, Choices.fromDown(ui.sizes, size), ui.fps, ui.torch && cam.hasFlash,
            Choices.rotation(cam.sensorOrientation, cam.facing == "front", displayDegrees()),
        )
        val sink = Sink()
        val pipe = CameraEncoder(app, params, sink, AppLog::i)
        sink.owner = pipe
        caster.start(pipe)
        pipe.setPreview(preview)
        pipe.start()
        ui = ui.copy(castMessage = null, rotation = params.rotationDegrees)
    }

    /** エンコーダーのスレッドから呼ばれる。閉じた後(切り替えの前の物)の知らせは捨てる。 */
    private inner class Sink : CameraEncoder.Sink {
        @Volatile var owner: CameraEncoder? = null

        private fun live() = owner != null && caster.current === owner

        override fun onConfig(stream: EncodedStream) {
            if (!live()) return
            seq.set(0) // seq は StreamConfig ごとに 0 から
            queue.offerConfig(
                Messages.toJson(
                    StreamConfigMsg(
                        stream.width, stream.height, stream.fps, stream.profile,
                        Base64Codec.encode(stream.sps), Base64Codec.encode(stream.pps), stream.camera, stream.rotationDegrees,
                    ),
                ),
            )
            AppLog.i("stream ${stream.width}x${stream.height}@${stream.fps} ${stream.profile} ${stream.camera} rot ${stream.rotationDegrees}")
            val opened = VideoSize(stream.width, stream.height)
            main.post { if (live() && ui.size != opened) ui = ui.copy(size = opened) }
        }

        override fun onFrame(key: Boolean, captureUs: Long, data: ByteArray) {
            if (!live()) return
            if (queue.offerFrame(seq.getAndIncrement(), key, captureUs, data)) owner?.requestKeyframe()
        }

        override fun onFailure(failure: CameraEncoder.Failure) {
            main.post {
                if (!live()) return@post
                castEvent(
                    when (failure) {
                        CameraEncoder.Failure.CAMERA_OPEN -> CastEvent.CAMERA_OPEN_FAILED
                        CameraEncoder.Failure.CAMERA_LOST -> CastEvent.CAMERA_LOST
                        CameraEncoder.Failure.ENCODER -> CastEvent.NO_ENCODER
                    },
                )
            }
        }
    }

    @Suppress("DEPRECATION")
    private fun displayDegrees(): Int = when (app.getSystemService(WindowManager::class.java)?.defaultDisplay?.rotation) {
        Surface.ROTATION_90 -> 90
        Surface.ROTATION_180 -> 180
        Surface.ROTATION_270 -> 270
        else -> 0
    }

    // ---- 接続 ----

    private fun sessionLoop(my: Int) {
        val since = SystemClock.elapsedRealtime()
        while (alive(my)) {
            if (SystemClock.elapsedRealtime() - since > GIVE_UP_MS) return endSession(my, UiText(R.string.status_not_found))
            val pcs = store.list()
            if (pcs.isEmpty()) return endSession(my, null)
            val result = runRound(my, pcs)
            // 映し始めた後に切れたら、つなぎ直さずにホームへ(カメラは「映す」を押したときだけ開く)
            if (result.stop || result.streamed) return endSession(my, result.message)
            result.message?.let { m -> update(my) { it.copy(message = m) } }
            sleep(RETRY_MS)
        }
    }

    /** 読みのスレッドから: カメラを閉じてホームへ([message] が null なら「PC とつながっていません」)。 */
    private fun endSession(my: Int, message: UiText?) {
        main.post { if (alive(my)) castEvent(CastEvent.DISCONNECTED, message) }
    }

    private class Outcome(val stop: Boolean, val message: UiText?, val streamed: Boolean)

    /** つなぎ方の順(USB → 前回 → 手入力 → 探索)に 1 巡試す。どれかでつながったら、そのセッションの終わりまで戻らない。 */
    private fun runRound(my: Int, pcs: List<PcEntry>): Outcome {
        var mismatch = false
        for (a in ConnectOrder.plan(pcs, lanAvailable())) {
            if (!alive(my)) break
            update(my) { it.copy(message = UiText(routeText(a.route))) }
            val opened = try {
                open(my, a, pcs)
            } catch (e: FingerprintMismatchException) {
                // USB は相手が adb の先の PC と決まっているので、鍵が変わった(止める)。LAN は古いアドレスかもしれないので続ける
                AppLog.w("server certificate does not match the paired PC (${a.route})")
                if (a.route == Route.USB) return Outcome(true, UiText(R.string.reason_key_changed), false)
                mismatch = true
                null
            } ?: continue
            return runSession(my, opened, pcs)
        }
        return Outcome(false, if (mismatch) UiText(R.string.reason_key_changed) else null, false)
    }

    /** [lanHost] は LAN でつないだ時の相手の IPv4(USB は null)。 */
    private class Opened(val sock: LinkSocket, val lanHost: String?, val port: Int)

    private fun open(my: Int, a: Attempt, pcs: List<PcEntry>): Opened? = try {
        when (a.route) {
            Route.USB -> Opened(LinkSocket.connect(a.port, pcs.map { it.fingerprint }.toSet(), SILENCE_MS), null, a.port)
            Route.LAST, Route.MANUAL -> {
                val pc = pcs.first { it.pcInstanceId == a.pcInstanceId }
                val host = InetAddress.getByAddress(Ipv4.parse(a.host!!))
                Opened(LinkSocket.connect(a.port, setOf(pc.fingerprint), SILENCE_MS, host), a.host, a.port)
            }
            Route.DISCOVER -> Discovery.search(a.port, store.deviceId, pcs.map { it.pcInstanceId }.toSet()) { alive(my) }?.let { f ->
                val pc = pcs.first { it.pcInstanceId == f.pcInstanceId }
                AppLog.i("found PC at ${f.host.hostAddress}:${f.tcpPort}")
                Opened(LinkSocket.connect(f.tcpPort, setOf(pc.fingerprint), SILENCE_MS, f.host), f.host.hostAddress, f.tcpPort)
            }
        }
    } catch (e: FingerprintMismatchException) {
        throw e
    } catch (e: Exception) {
        AppLog.i("connect failed (${a.route}): ${e.javaClass.simpleName}")
        null
    }

    private fun runSession(my: Int, opened: Opened, pcs: List<PcEntry>): Outcome {
        val sock = opened.sock
        if (!alive(my)) {
            sock.close()
            return Outcome(false, null, false)
        }
        socket = sock
        val pc = pcs.first { it.fingerprint == sock.fingerprint }
        var streamed = false
        var tick: ScheduledFuture<*>? = null
        try {
            sock.send(MessageType.HELLO, Messages.toJson(HelloMsg(PROTOCOL_VERSION, store.deviceId, pc.token, Build.MODEL, BuildConfig.VERSION_NAME)))
            while (true) {
                val frame = sock.read() ?: return Outcome(false, null, streamed)
                when (frame.type) {
                    MessageType.HELLO_ACK -> {
                        val ack = Messages.parseHelloAck(frame.payload)
                        if (!ack.ok) return refused(ack.reason, ack.appVersion, pc, streamed)
                        streamed = true
                        streaming = true
                        if (ack.pcName != pc.pcName || opened.port != pc.port || (opened.lanHost != null && opened.lanHost != pc.lastHost)) {
                            store.update(pc.pcInstanceId) { it.copy(pcName = ack.pcName, port = opened.port, lastHost = opened.lanHost ?: it.lastHost) }
                        }
                        AppLog.i("session started (${if (opened.lanHost == null) "USB" else "LAN ${opened.lanHost}"})")
                        thread(name = "CamPaneSend") { sendLoop(my, sock) }
                        tick = startTick(my)
                        main.post {
                            if (alive(my)) {
                                ui = ui.copy(
                                    screen = Screen.CAST, busy = false, message = null, pcName = ack.pcName, castMessage = null,
                                    sentFps = 0, dropped = 0, pcShown = 0, pcDropped = 0, pcErrors = 0,
                                )
                                startCamera()
                            }
                        }
                    }
                    MessageType.PING -> sock.send(MessageType.PONG, Messages.pong(Messages.parsePing(frame.payload), nowUs()))
                    MessageType.REQUEST_KEYFRAME -> if (streaming) caster.current?.requestKeyframe()
                    MessageType.STATS -> if (streaming) {
                        val s = Messages.parseStats(frame.payload)
                        update(my) { it.copy(pcShown = s.shown, pcDropped = s.dropped, pcErrors = s.decoderErrors) }
                    }
                    MessageType.NOTICE -> {
                        val n = Messages.parseNotice(frame.payload)
                        if (n.kind == "stop" && streaming) main.post { if (alive(my)) castEvent(CastEvent.PC_STOP) } else AppLog.i("skipped notice ${n.kind}")
                    }
                    MessageType.BYE -> return refused(Messages.parseReason(frame.payload).reason, null, pc, streamed)
                    else -> AppLog.i("skipped frame type ${frame.type}")
                }
            }
        } catch (e: SocketTimeoutException) {
            AppLog.i("no frame for ${SILENCE_MS / 1000} s")
            return Outcome(false, null, streamed)
        } catch (e: Exception) {
            // 枠が大きすぎる・JSON が壊れている・切れた: どれも閉じる
            if (alive(my)) AppLog.i("session ended: ${e.javaClass.simpleName}")
            return Outcome(false, null, streamed)
        } finally {
            tick?.cancel(false)
            sock.close()
            if (socket === sock) socket = null
            if (alive(my)) streaming = false
        }
    }

    private fun refused(reason: String?, pcVersion: String?, pc: PcEntry, streamed: Boolean): Outcome {
        AppLog.i("refused: $reason")
        val text = when (reason) {
            // 一時的な断り: 理由を出したまま、つなぎを続ける(映し始めた後なら sessionLoop がホームへ戻す)
            "busy" -> return Outcome(false, UiText(R.string.reason_busy), streamed)
            "shutdown" -> return Outcome(false, null, streamed)
            "unpaired" -> {
                store.remove(pc.pcInstanceId)
                UiText(R.string.reason_auth)
            }
            "auth" -> UiText(R.string.reason_auth)
            "version" -> UiText(R.string.reason_version, pcVersion ?: "?", BuildConfig.VERSION_NAME)
            "blocked" -> UiText(R.string.reason_blocked)
            "decoder" -> UiText(R.string.reason_decoder)
            "user" -> UiText(R.string.cast_pc_stopped)
            else -> UiText(R.string.reason_other, reason ?: "?")
        }
        return Outcome(true, text, streamed)
    }

    /** 送りのスレッド: 待ち行列から出して送る(VideoFrame の sendUs はここで付ける)。切れたら読みの側が気づく。 */
    private fun sendLoop(my: Int, sock: LinkSocket) {
        try {
            while (alive(my) && streaming) {
                val item = queue.take(500) ?: continue
                val config = item.config
                if (config != null) {
                    sock.send(MessageType.STREAM_CONFIG, config)
                } else {
                    sock.send(MessageType.VIDEO_FRAME, Messages.videoFrame(item.seq, item.key, item.captureUs, nowUs(), item.data!!))
                    sent.incrementAndGet()
                }
            }
        } catch (e: Exception) {
            if (alive(my)) AppLog.i("send stopped: ${e.javaClass.simpleName}")
        }
    }

    /** 1 秒ごと: 重ね表示の送った枚数・捨てた枚数。 */
    private fun startTick(my: Int): ScheduledFuture<*> {
        sent.set(0)
        queue.takeDropped()
        return worker.scheduleWithFixedDelay({
            val fps = sent.getAndSet(0)
            val dropped = queue.takeDropped()
            update(my) { it.copy(sentFps = fps, dropped = it.dropped + dropped) }
        }, 1, 1, TimeUnit.SECONDS)
    }

    // ---- ペアリング ----

    private fun pairLoop(my: Int) {
        val start = SystemClock.elapsedRealtime()
        var sock: LinkSocket? = null
        while (alive(my) && sock == null) {
            try {
                sock = LinkSocket.connect(LinkSocket.PORT, null, PAIR_TIMEOUT_MS)
            } catch (e: Exception) {
                if (SystemClock.elapsedRealtime() - start > PAIR_CONNECT_MS) {
                    update(my) { it.copy(busy = false, message = UiText(R.string.pair_no_connection)) }
                    return
                }
                sleep(1000)
            }
        }
        if (sock == null) return
        if (!alive(my)) {
            sock.close()
            return
        }
        socket = sock
        try {
            val deviceId = store.deviceId
            val nonce = ByteArray(16).also { SecureRandom().nextBytes(it) }
            sock.send(MessageType.PAIR_REQUEST, Messages.toJson(PairRequestMsg(PROTOCOL_VERSION, deviceId, Build.MODEL, Base64Codec.encode(nonce))))
            var challenge: PairChallengeMsg? = null
            while (alive(my)) {
                val frame = sock.read() ?: throw EOFException()
                when (frame.type) {
                    MessageType.PAIR_CHALLENGE -> {
                        val ch = Messages.parsePairChallenge(frame.payload)
                        challenge = ch
                        val code = PairingCode.compute(sock.certDer, deviceId, nonce, Base64Codec.decode(ch.serverNonce))
                        update(my) { it.copy(pairCode = code, message = null) }
                    }
                    MessageType.PAIR_ACCEPT -> {
                        val ch = challenge ?: throw ProtocolException("PairAccept before PairChallenge")
                        val token = Messages.parsePairAccept(frame.payload).token
                        store.save(PcEntry(ch.pcInstanceId, ch.pcName, sock.fingerprint, token, pairedAt = System.currentTimeMillis()))
                        AppLog.i("paired")
                        val pcs = store.list()
                        update(my) { it.copy(busy = false, pairCode = null, message = UiText(R.string.pair_done, ch.pcName), pcs = pcs) }
                        sock.close()
                        sleep(1000)
                        // TabSpan はここでつなぎ始めるが、CamPane はカメラを開くことになるのでホームへ戻るだけ(「映す」を待つ)
                        update(my) { it.copy(screen = Screen.HOME) }
                        return
                    }
                    MessageType.PAIR_REJECT, MessageType.BYE -> {
                        val reason = Messages.parseReason(frame.payload).reason
                        AppLog.i("pairing refused: $reason")
                        update(my) { it.copy(busy = false, pairCode = null, message = pairReasonText(reason)) }
                        return
                    }
                    else -> AppLog.i("skipped frame type ${frame.type}")
                }
            }
        } catch (e: Exception) {
            if (alive(my)) {
                AppLog.i("pairing failed: ${e.javaClass.simpleName}")
                update(my) { it.copy(busy = false, pairCode = null, message = UiText(R.string.pair_failed)) }
            }
        } finally {
            sock.close()
            if (socket === sock) socket = null
        }
    }

    private fun pairReasonText(reason: String) = UiText(
        when (reason) {
            "usb_only" -> R.string.pair_usb_only
            "not_accepting" -> R.string.pair_not_accepting
            "full" -> R.string.pair_full
            "busy" -> R.string.pair_busy
            else -> R.string.pair_denied
        },
    )

    // ---- 下回り ----

    /** 今の流れを止め、新しい世代の番号を返す。カメラを閉じ、映していて [bye] なら Bye(user) を送ってから閉じる。 */
    private fun stopCurrent(bye: Boolean = true): Int {
        val my = ++gen
        caster.stop()
        queue.clear()
        val s = socket
        val wasStreaming = streaming
        socket = null
        streaming = false
        if (s != null) {
            worker.execute {
                if (wasStreaming && bye) {
                    try {
                        s.send(MessageType.BYE, Messages.toJson(ReasonMsg("user")))
                    } catch (e: Exception) {
                        // もう切れている
                    }
                }
                s.close()
            }
        }
        return my
    }

    private fun alive(my: Int) = my == gen

    private fun update(my: Int, change: (UiState) -> UiState) {
        main.post { if (alive(my)) ui = change(ui) }
    }

    private fun routeText(route: Route) = when (route) {
        Route.USB -> R.string.status_route_usb
        Route.LAST -> R.string.status_route_last
        Route.MANUAL -> R.string.status_route_manual
        Route.DISCOVER -> R.string.status_route_search
    }

    /** つながっているネットワークがあるか(無ければ LAN の候補を飛ばす)。 */
    @Suppress("DEPRECATION")
    private fun lanAvailable(): Boolean = connectivity?.activeNetworkInfo?.isConnected == true

    private fun sleep(ms: Long) {
        try {
            Thread.sleep(ms)
        } catch (_: InterruptedException) {
        }
    }

    companion object {
        private const val KEY_OVERLAY = "showOverlay"
        private const val SILENCE_MS = 5_000
        private const val RETRY_MS = 2_000L
        private const val GIVE_UP_MS = 5 * 60_000L
        private const val PAIR_TIMEOUT_MS = 130_000 // PC の受け付け 120 秒より少し長く待つ
        private const val PAIR_CONNECT_MS = 10_000L
        /** TabSpan の backlogLimitFrames の既定と同じ。 */
        private const val BACKLOG_LIMIT = 3

        @Volatile private var instance: Connector? = null

        fun get(context: Context): Connector = instance ?: synchronized(this) {
            instance ?: Connector(context.applicationContext).also { instance = it }
        }

        /** 端末の単調な時計(captureUs・sendUs・Pong の t2 はすべてこれ)。 */
        fun nowUs() = System.nanoTime() / 1000
    }
}
