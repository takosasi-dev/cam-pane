// 枠の中身: 種類の番号、制御の JSON(キーは camelCase、null の項目は書かない)、VideoFrame・Ping・Pong のバイナリ。
// 端末が送る物は toJson / videoFrame / pong、受ける物は parseXxx。必須の項目が無い・型が違う・形が壊れている → ProtocolException。
// 映像は端末 → PC(TabSpan と逆)。Hello は TabSpan の物から screen と decoder を除き "app": "campane" を足した形(仕様書 §9.2)。
package io.github.takosasidev.campane.link

import org.json.JSONException
import org.json.JSONObject
import java.net.ProtocolException
import java.nio.ByteBuffer

object MessageType {
    const val HELLO = 0x01
    const val HELLO_ACK = 0x02
    const val PAIR_REQUEST = 0x03
    const val PAIR_CHALLENGE = 0x04
    const val PAIR_ACCEPT = 0x05
    const val PAIR_REJECT = 0x06
    const val STREAM_CONFIG = 0x10
    const val VIDEO_FRAME = 0x11
    const val REQUEST_KEYFRAME = 0x12
    const val STATS = 0x13
    const val PING = 0x30
    const val PONG = 0x31
    const val BYE = 0x3F
    const val NOTICE = 0x40
}

const val PROTOCOL_VERSION = 1

/** Hello の "app" の値。PC はこれが無い・違う Hello を reason=version で断る。 */
const val APP_ID = "campane"

data class HelloMsg(val protocolVersion: Int, val deviceId: String, val token: String?, val deviceName: String, val appVersion: String)
/**
 * touchEnabled は PC が形だけ残す(いつも false)ので読まない。
 * [port] は PC の待ち受けの番号(言わない PC もある)。USB の口の番号はいつも同じなので、LAN でつなぐ番号はここで知る。
 */
data class HelloAckMsg(
    val ok: Boolean, val reason: String?, val pcInstanceId: String, val pcName: String,
    val appVersion: String, val port: Int? = null,
)
data class PairRequestMsg(val protocolVersion: Int, val deviceId: String, val deviceName: String, val clientNonce: String)
data class PairChallengeMsg(val pcInstanceId: String, val pcName: String, val serverNonce: String)
data class PairAcceptMsg(val token: String)
data class ReasonMsg(val reason: String)

/** [sps] と [pps] は開始コードを除いた NAL の Base64。[profile] は baseline・main・high、[camera] は back・front。 */
data class StreamConfigMsg(
    val width: Int, val height: Int, val fps: Int, val profile: String,
    val sps: String, val pps: String, val camera: String, val rotationDegrees: Int,
)

/** PC から 1 秒ごと(端末の画面の診断に使う)。 */
data class StatsMsg(val shown: Int, val dropped: Int, val decoderErrors: Int)

/** [value] は JSON の値そのまま(null もある)。kind は今は "stop" だけ。 */
data class NoticeMsg(val kind: String, val value: Any?)

object Messages {
    /** Bye・HelloAck・PairReject の reason の値(TabSpan §9.3 と同じ)。 */
    val REASONS = arrayOf(
        "version", "auth", "busy", "blocked", "unpaired", "usb_only", "not_accepting",
        "full", "denied", "no_source", "decoder", "shutdown", "user",
    )

    /** VideoFrame の頭: [seq u32][flags u8][captureUs i64][sendUs i64]。 */
    const val VIDEO_HEADER = 4 + 1 + 8 + 8

    // ---- 端末が送る ----

    fun toJson(m: HelloMsg): ByteArray = JSONObject()
        .put("protocolVersion", m.protocolVersion)
        .put("deviceId", m.deviceId)
        .put("token", m.token) // null なら put は項目を消す(書かない)
        .put("deviceName", m.deviceName)
        .put("appVersion", m.appVersion)
        .put("app", APP_ID)
        .bytes()

    fun toJson(m: PairRequestMsg): ByteArray = JSONObject()
        .put("protocolVersion", m.protocolVersion)
        .put("deviceId", m.deviceId)
        .put("deviceName", m.deviceName)
        .put("clientNonce", m.clientNonce)
        .bytes()

    fun toJson(m: ReasonMsg): ByteArray = JSONObject().put("reason", m.reason).bytes()

    fun toJson(m: StreamConfigMsg): ByteArray = JSONObject()
        .put("width", m.width)
        .put("height", m.height)
        .put("fps", m.fps)
        .put("profile", m.profile)
        .put("sps", m.sps)
        .put("pps", m.pps)
        .put("camera", m.camera)
        .put("rotationDegrees", m.rotationDegrees)
        .bytes()

    /** [data] は 1 アクセスユニット丸ごとの Annex B(開始コード付き)。flags の bit0 = キーフレーム。 */
    fun videoFrame(seq: Long, key: Boolean, captureUs: Long, sendUs: Long, data: ByteArray): ByteArray =
        ByteBuffer.allocate(VIDEO_HEADER + data.size)
            .putInt(seq.toInt())
            .put(if (key) 1 else 0)
            .putLong(captureUs)
            .putLong(sendUs)
            .put(data)
            .array()

    fun pong(t1Us: Long, t2Us: Long): ByteArray = ByteBuffer.allocate(16).putLong(t1Us).putLong(t2Us).array()

    // ---- 端末が受ける ----

    fun parseHelloAck(p: ByteArray): HelloAckMsg = json(p) {
        HelloAckMsg(
            it.getBoolean("ok"), it.optStringOrNull("reason"), it.getString("pcInstanceId"), it.getString("pcName"),
            it.getString("appVersion"), it.optInt("port").takeIf { p -> p in 1..65535 },
        )
    }

    fun parsePairChallenge(p: ByteArray): PairChallengeMsg = json(p) {
        PairChallengeMsg(it.getString("pcInstanceId"), it.getString("pcName"), it.getString("serverNonce"))
    }

    fun parsePairAccept(p: ByteArray): PairAcceptMsg = json(p) { PairAcceptMsg(it.getString("token")) }

    /** PairReject と Bye。 */
    fun parseReason(p: ByteArray): ReasonMsg = json(p) { ReasonMsg(it.getString("reason")) }

    fun parseStats(p: ByteArray): StatsMsg = json(p) { StatsMsg(it.getInt("shown"), it.getInt("dropped"), it.getInt("decoderErrors")) }

    fun parseNotice(p: ByteArray): NoticeMsg = json(p) { NoticeMsg(it.getString("kind"), if (it.isNull("value")) null else it.get("value")) }

    fun parsePing(p: ByteArray): Long {
        if (p.size < 8) throw ProtocolException("Ping too short: ${p.size}")
        return ByteBuffer.wrap(p).long
    }

    private fun JSONObject.bytes() = toString().toByteArray(Charsets.UTF_8)

    private fun JSONObject.optStringOrNull(key: String): String? = if (isNull(key)) null else getString(key)

    private inline fun <T> json(p: ByteArray, read: (JSONObject) -> T): T = try {
        read(JSONObject(String(p, Charsets.UTF_8)))
    } catch (e: JSONException) {
        throw ProtocolException("bad json: ${e.message}")
    }
}
