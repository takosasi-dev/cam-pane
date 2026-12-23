// link の純粋な部品(枠・メッセージ・Base64・ペアリングの番号)の単体テスト。
// 共有の docs/test-vectors の frames.json・pairing.json があればそれを、無ければテストの中の写し(src/test/resources)を読む。
// frames.json の写しは PC 担当の生成スクリプトの出力と同じバイト列(2026-11-25 に照合)。
package io.github.takosasidev.campane.link

import org.json.JSONArray
import org.json.JSONObject
import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Assert.fail
import org.junit.Test
import java.io.ByteArrayInputStream
import java.io.ByteArrayOutputStream
import java.io.EOFException
import java.io.File
import java.net.ProtocolException
import java.nio.ByteBuffer
import java.util.Random

class LinkTest {
    // ---- FrameCodec ----

    @Test
    fun encodeWritesTypeAndBigEndianLength() {
        assertEquals("1100000003010203", Hex.of(FrameCodec.encode(0x11, byteArrayOf(1, 2, 3))))
        assertEquals("1200000000", Hex.of(FrameCodec.encode(0x12, ByteArray(0))))
    }

    @Test
    fun readsFramesBackToBackThenNullAtEnd() {
        val out = ByteArrayOutputStream()
        FrameCodec.write(out, 0x31, Messages.pong(42, 43))
        FrameCodec.write(out, 0x12, ByteArray(0))
        val input = ByteArrayInputStream(out.toByteArray())
        val a = FrameCodec.read(input)!!
        assertEquals(0x31, a.type)
        assertEquals(16, a.payload.size)
        val b = FrameCodec.read(input)!!
        assertEquals(0x12, b.type)
        assertEquals(0, b.payload.size)
        assertNull(FrameCodec.read(input))
    }

    @Test(expected = EOFException::class)
    fun endInsideFrameIsEof() {
        FrameCodec.read(ByteArrayInputStream(Hex.parse("110000000501")))
    }

    @Test
    fun lengthOverLimitThrowsWithoutReadingPayload() {
        // ヘッダーだけ(中身は無い)。中身を読みに行けば EOFException になるので、FrameTooLarge が出れば読んでいない(INV-8)
        try {
            FrameCodec.read(ByteArrayInputStream(Hex.parse("1100400001")))
            fail()
        } catch (e: FrameTooLargeException) {
            assertEquals(FrameCodec.MAX_PAYLOAD + 1L, e.length)
        }
        try {
            FrameCodec.read(ByteArrayInputStream(Hex.parse("11FFFFFFFF")))
            fail()
        } catch (e: FrameTooLargeException) {
            assertEquals(0xFFFF_FFFFL, e.length)
        }
    }

    @Test(expected = EOFException::class)
    fun lengthExactlyAtLimitIsAccepted() {
        FrameCodec.read(ByteArrayInputStream(Hex.parse("1100400000"))) // 上限ちょうどは受ける(中身が無いので EOF)
    }

    @Test
    fun frameVectors() {
        val cases = JSONArray(vector("frames.json"))
        assertTrue(cases.length() >= 8)
        val seen = HashSet<Int>()
        for (i in 0 until cases.length()) {
            val c = cases.getJSONObject(i)
            val name = c.getString("name")
            if (c.has("headerHex")) {
                val tooLarge = c.optBoolean("tooLarge")
                try {
                    FrameCodec.read(ByteArrayInputStream(Hex.parse(c.getString("headerHex"))))
                    fail(name)
                } catch (e: FrameTooLargeException) {
                    assertTrue(name, tooLarge)
                } catch (e: EOFException) {
                    assertFalse(name, tooLarge)
                }
                continue
            }
            val type = c.getInt("type")
            val payload = Hex.parse(c.getString("payloadHex"))
            val encoded = Hex.parse(c.getString("encodedHex"))
            assertArrayEquals(name, encoded, FrameCodec.encode(type, payload))
            val back = FrameCodec.read(ByteArrayInputStream(encoded))!!
            assertEquals(name, type, back.type)
            assertArrayEquals(name, payload, back.payload)
            checkPayload(name, type, payload)
            seen += type
        }
        // CamPane の映像のメッセージが全部入っている
        for (t in listOf(MessageType.HELLO, MessageType.STREAM_CONFIG, MessageType.VIDEO_FRAME, MessageType.REQUEST_KEYFRAME, MessageType.STATS, MessageType.NOTICE)) {
            assertTrue("type $t", t in seen)
        }
    }

    /** 中身を読めるか、端末が送る物は同じ値の JSON・同じバイト列を作れるかを確かめる(JSON はバイトではなく値で比べる)。 */
    private fun checkPayload(name: String, type: Int, payload: ByteArray) {
        val text = String(payload, Charsets.UTF_8)
        when (type) {
            MessageType.HELLO -> {
                val o = JSONObject(text)
                assertEquals(name, APP_ID, o.getString("app"))
                val hello = HelloMsg(
                    o.getInt("protocolVersion"), o.getString("deviceId"), if (o.has("token")) o.getString("token") else null,
                    o.getString("deviceName"), o.getString("appVersion"),
                )
                assertSameJson(name, o, Messages.toJson(hello))
            }
            MessageType.PAIR_REQUEST -> {
                val o = JSONObject(text)
                val m = PairRequestMsg(o.getInt("protocolVersion"), o.getString("deviceId"), o.getString("deviceName"), o.getString("clientNonce"))
                assertSameJson(name, o, Messages.toJson(m))
            }
            MessageType.STREAM_CONFIG -> {
                val o = JSONObject(text)
                val m = StreamConfigMsg(
                    o.getInt("width"), o.getInt("height"), o.getInt("fps"), o.getString("profile"),
                    o.getString("sps"), o.getString("pps"), o.getString("camera"), o.getInt("rotationDegrees"),
                )
                assertEquals(name, 7, Base64Codec.decode(m.sps)[0].toInt() and 0x1F) // 開始コードの無い SPS の NAL
                assertEquals(name, 8, Base64Codec.decode(m.pps)[0].toInt() and 0x1F)
                assertTrue(name, m.profile in setOf("baseline", "main", "high"))
                assertTrue(name, m.camera in setOf("back", "front"))
                assertSameJson(name, o, Messages.toJson(m))
            }
            MessageType.VIDEO_FRAME -> {
                val b = ByteBuffer.wrap(payload)
                val seq = b.int.toLong() and 0xFFFF_FFFFL
                val key = b.get().toInt() and 1 != 0
                val data = payload.copyOfRange(Messages.VIDEO_HEADER, payload.size)
                assertArrayEquals(name, payload, Messages.videoFrame(seq, key, b.long, b.long, data))
                assertTrue(name, Hex.of(data.copyOf(4)) == "00000001" || Hex.of(data.copyOf(3)) == "000001") // Annex B
            }
            MessageType.REQUEST_KEYFRAME -> assertEquals(name, 0, payload.size)
            MessageType.STATS -> Messages.parseStats(payload).let { assertTrue(name, it.shown >= 0 && it.dropped >= 0 && it.decoderErrors >= 0) }
            MessageType.NOTICE -> assertEquals(name, "stop", Messages.parseNotice(payload).kind)
            MessageType.HELLO_ACK -> Messages.parseHelloAck(payload).let { assertEquals(name, it.ok, it.reason == null) }
            MessageType.PAIR_CHALLENGE -> assertEquals(name, 16, Base64Codec.decode(Messages.parsePairChallenge(payload).serverNonce).size)
            MessageType.PAIR_ACCEPT -> assertEquals(name, 32, Base64Codec.decode(Messages.parsePairAccept(payload).token).size)
            MessageType.PAIR_REJECT, MessageType.BYE -> {
                val r = Messages.parseReason(payload)
                assertTrue(name, r.reason in Messages.REASONS)
                assertSameJson(name, JSONObject(text), Messages.toJson(r))
            }
            MessageType.PING -> Messages.parsePing(payload)
            MessageType.PONG -> {
                val b = ByteBuffer.wrap(payload)
                assertArrayEquals(name, payload, Messages.pong(b.long, b.long))
            }
        }
    }

    private fun assertSameJson(name: String, expected: JSONObject, actual: ByteArray) {
        val a = JSONObject(String(actual, Charsets.UTF_8))
        assertTrue("$name: $expected != $a", sameJson(expected, a))
    }

    private fun sameJson(a: Any?, b: Any?): Boolean = when {
        a is JSONObject && b is JSONObject ->
            keysOf(a) == keysOf(b) && keysOf(a).all { sameJson(a.get(it), b.get(it)) }
        a is JSONArray && b is JSONArray -> a.length() == b.length() && (0 until a.length()).all { sameJson(a.get(it), b.get(it)) }
        a is Number && b is Number -> a.toLong() == b.toLong() && a.toDouble() == b.toDouble()
        else -> a == b
    }

    private fun keysOf(o: JSONObject): Set<String> = o.keys().asSequence().map { it as String }.toSet()

    // ---- Messages ----

    @Test
    fun helloHasAppAndNoScreenOrDecoder() {
        val hello = HelloMsg(1, "dev", null, "d-01J", "0.1.0")
        val o = JSONObject(String(Messages.toJson(hello), Charsets.UTF_8))
        assertEquals(setOf("protocolVersion", "deviceId", "deviceName", "appVersion", "app"), keysOf(o))
        assertEquals("campane", o.getString("app"))
        val withToken = JSONObject(String(Messages.toJson(hello.copy(token = "AAAA")), Charsets.UTF_8))
        assertEquals("AAAA", withToken.getString("token"))
    }

    @Test
    fun parsesHelloAckWithAndWithoutReason() {
        val ok = Messages.parseHelloAck("""{"ok":true,"pcInstanceId":"p","pcName":"PC","appVersion":"0.1.0","touchEnabled":false}""".toByteArray())
        assertTrue(ok.ok)
        assertNull(ok.reason)
        val ng = Messages.parseHelloAck("""{"ok":false,"reason":"version","pcInstanceId":"p","pcName":"PC","appVersion":"0.1.0","touchEnabled":false}""".toByteArray())
        assertEquals("version", ng.reason)
        // touchEnabled が無くても読める(CamPane は使わない)
        assertTrue(Messages.parseHelloAck("""{"ok":true,"pcInstanceId":"p","pcName":"PC","appVersion":"0.1.0"}""".toByteArray()).ok)
    }

    /** PC の待ち受けの番号は、言わない PC もある。番号に使えない値は、言わなかったのと同じ。 */
    @Test
    fun helloAckPort() {
        fun port(field: String) =
            Messages.parseHelloAck("""{"ok":true,"pcInstanceId":"p","pcName":"PC","appVersion":"0.2.0","touchEnabled":false$field}""".toByteArray()).port
        assertEquals(50000, port(""","port":50000"""))
        for (none in listOf("", ""","port":null""", ""","port":0""", ""","port":-1""", ""","port":65536""", ""","port":"x"""")) assertNull(none, port(none))
    }

    @Test
    fun missingFieldOrBrokenJsonIsProtocolException() {
        for (text in listOf("""{"ok":true}""", "not json", """{"token":1}""".substring(0, 5))) {
            try {
                Messages.parseHelloAck(text.toByteArray())
                fail(text)
            } catch (_: ProtocolException) {
            }
        }
        try {
            Messages.parseStats("""{"shown":1}""".toByteArray())
            fail()
        } catch (_: ProtocolException) {
        }
    }

    @Test
    fun streamConfigJsonUsesSpecKeys() {
        val m = StreamConfigMsg(1280, 720, 30, "baseline", "Z0LgMw==", "KO48gA==", "front", 270)
        val o = JSONObject(String(Messages.toJson(m), Charsets.UTF_8))
        assertEquals(setOf("width", "height", "fps", "profile", "sps", "pps", "camera", "rotationDegrees"), keysOf(o))
        assertEquals(270, o.getInt("rotationDegrees"))
        assertEquals("front", o.getString("camera"))
    }

    @Test
    fun statsAndNotice() {
        val s = Messages.parseStats("""{"shown":30,"dropped":2,"decoderErrors":1}""".toByteArray())
        assertEquals(StatsMsg(30, 2, 1), s)
        val n = Messages.parseNotice("""{"kind":"stop","value":null}""".toByteArray())
        assertEquals("stop", n.kind)
        assertNull(n.value)
    }

    @Test
    fun videoFrameHeaderIsBigEndian() {
        val p = Messages.videoFrame(0xFFFF_FFFEL, true, 100, 200, Hex.parse("00000001AABB"))
        assertEquals("FFFFFFFE" + "01" + "0000000000000064" + "00000000000000C8" + "00000001AABB", Hex.of(p))
        assertEquals("00", Hex.of(Messages.videoFrame(0, false, 0, 0, ByteArray(0)).copyOfRange(4, 5)))
    }

    @Test
    fun pingAndPong() {
        assertEquals(-5L, Messages.parsePing(ByteBuffer.allocate(8).putLong(-5).array()))
        assertEquals("0000000000000003" + "0000000000000004", Hex.of(Messages.pong(3, 4)))
        try {
            Messages.parsePing(ByteArray(7))
            fail()
        } catch (_: ProtocolException) {
        }
    }

    @Test
    fun reasonsMatchSpec() {
        assertEquals(13, Messages.REASONS.size)
        assertEquals("user", Messages.REASONS.last())
        assertEquals("shutdown", Messages.parseReason(Messages.toJson(ReasonMsg("shutdown"))).reason)
    }

    // ---- Base64 ----

    @Test
    fun base64MatchesJdk() {
        val r = Random(1)
        for (n in 0..40) {
            val bytes = ByteArray(n).also(r::nextBytes)
            val text = java.util.Base64.getEncoder().encodeToString(bytes)
            assertEquals(text, Base64Codec.encode(bytes))
            assertArrayEquals(bytes, Base64Codec.decode(text))
        }
        for (bad in listOf("A", "AB=C", "A*==", "ああああ")) {
            try {
                Base64Codec.decode(bad)
                fail(bad)
            } catch (_: ProtocolException) {
            }
        }
    }

    // ---- PairingCode ----

    @Test
    fun pairingCodeKnownValues() {
        // 期待値は Python の hashlib で別に計算した物(TabSpan と同じ計算)
        val cert = ByteArray(64) { it.toByte() }
        val c1 = ByteArray(16) { it.toByte() }
        val s1 = ByteArray(16) { (it + 16).toByte() }
        assertEquals("456957", PairingCode.compute(cert, "11111111-2222-3333-4444-555555555555", c1, s1))
        val cert2 = Hex.parse("30820100") + ByteArray(200) { 0xAB.toByte() }
        assertEquals("567297", PairingCode.compute(cert2, "dev-あ", ByteArray(16) { -1 }, ByteArray(16)))
    }

    @Test
    fun pairingVectors() {
        val cases = JSONArray(vector("pairing.json"))
        assertTrue(cases.length() >= 3)
        for (i in 0 until cases.length()) {
            val c = cases.getJSONObject(i)
            val code = PairingCode.compute(
                Hex.parse(c.getString("certDerHex")), c.getString("deviceId"),
                Hex.parse(c.getString("clientNonceHex")), Hex.parse(c.getString("serverNonceHex")),
            )
            assertEquals(c.toString(), c.getString("code"), code)
        }
    }

    /** 共有の物(テストの作業フォルダは android/link)が無ければ、テストの中の写しを読む。 */
    private fun vector(name: String): String {
        val shared = File("../../docs/test-vectors/$name")
        if (shared.isFile) return shared.readText()
        return javaClass.getResourceAsStream("/$name")!!.use { String(it.readBytes(), Charsets.UTF_8) }
    }
}
