// LAN の部品の単体テスト: 探索の文字(CAMPANE-)、つなぎ方の順(TabSpan FR-6)、IPv4 の形、PC の行の保存の形、link の依存。
// UDP を実際に送らない(純粋な関数だけ)。
package io.github.takosasidev.campane.link

import org.json.JSONObject
import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Test
import java.io.File

class LanTest {
    private val known = setOf("pc-a")

    private fun reply(text: String) = text.toByteArray(Charsets.US_ASCII).let { DiscoveryProtocol.parseReply(it, it.size, known) }

    // ---- 探索 ----

    @Test
    fun queryIsOneAsciiLine() {
        assertEquals("CAMPANE-DISCOVER 1 0f8c-uuid", String(DiscoveryProtocol.query("0f8c-uuid"), Charsets.US_ASCII))
    }

    @Test
    fun replyFromKnownPcIsAccepted() {
        assertEquals(HereReply("pc-a", 47817), reply("CAMPANE-HERE 1 pc-a 47817"))
        assertEquals(HereReply("pc-a", 1), reply("CAMPANE-HERE 1 pc-a 1\r\n"))
        assertEquals(HereReply("pc-a", 65535), reply("CAMPANE-HERE 1 pc-a 65535\n"))
    }

    @Test
    fun replyFromUnknownPcIsDropped() {
        assertNull(reply("CAMPANE-HERE 1 pc-b 47817"))
    }

    @Test
    fun malformedRepliesAreDropped() {
        listOf(
            "", "CAMPANE-HERE", "CAMPANE-HERE 1 pc-a", "CAMPANE-HERE 2 pc-a 47817", "CAMPANE-DISCOVER 1 pc-a",
            "CAMPANE-HERE 1 pc-a 0", "CAMPANE-HERE 1 pc-a 65536", "CAMPANE-HERE 1 pc-a -1", "CAMPANE-HERE 1 pc-a 4781x",
            "CAMPANE-HERE 1 pc-a 47817 extra", "CAMPANE-HERE  1 pc-a 47817", "campane-here 1 pc-a 47817",
            "CAMPANE-HERE 1 pc-a 0000047817", "CAMPANE-HERE 1 pc-a\t47817",
        ).forEach { assertNull(it, reply(it)) }
        val nonAscii = "CAMPANE-HERE 1 pc-a 47817".toByteArray(Charsets.US_ASCII).also { it[15] = 0xE3.toByte() } // pc-a の p
        assertNull(DiscoveryProtocol.parseReply(nonAscii, nonAscii.size, known + "�c-a"))
    }

    @Test
    fun datagramOver512BytesIsDropped() {
        val ok = "CAMPANE-HERE 1 pc-a 47817".toByteArray(Charsets.US_ASCII)
        val big = ok.copyOf(DiscoveryProtocol.MAX_DATAGRAM + 1)
        assertNull(DiscoveryProtocol.parseReply(big, big.size, known))
        // 受けた長さだけを読む(バッファの残りは見ない)
        assertEquals(HereReply("pc-a", 47817), DiscoveryProtocol.parseReply(big, ok.size, known))
    }

    @Test
    fun searchTimingIsThreeSendsThenOneSecond() {
        assertEquals(3, Discovery.SEND_COUNT)
        assertEquals(500L, Discovery.SEND_INTERVAL_MS)
        assertEquals(1_000L, Discovery.WAIT_AFTER_LAST_MS)
    }

    // ---- つなぎ方の順 ----

    private fun pc(id: String, port: Int = 47817, last: String? = null, manual: String? = null) =
        PcEntry(id, id, "FP", "TOKEN", port = port, lastHost = last, manualHost = manual)

    @Test
    fun orderIsUsbThenLastThenManualThenDiscover() {
        val plan = ConnectOrder.plan(listOf(pc("a", last = "192.168.1.20", manual = "192.168.1.30")), lan = true)
        assertEquals(
            listOf(
                Attempt(Route.USB, "127.0.0.1", 47817),
                Attempt(Route.LAST, "192.168.1.20", 47817, setOf("a")),
                Attempt(Route.MANUAL, "192.168.1.30", 47817, setOf("a")),
                Attempt(Route.DISCOVER, null, 47817),
            ),
            plan,
        )
    }

    @Test
    fun allPcsLastAddressesComeBeforeManualOnes() {
        val plan = ConnectOrder.plan(listOf(pc("a", manual = "10.0.0.1"), pc("b", last = "10.0.0.2")), lan = true)
        assertEquals(listOf(Route.USB, Route.LAST, Route.MANUAL, Route.DISCOVER), plan.map { it.route })
        assertEquals("10.0.0.2", plan[1].host)
        assertEquals(setOf("b"), plan[1].owners)
    }

    @Test
    fun withoutLanOnlyUsb() {
        assertEquals(listOf(Attempt(Route.USB, "127.0.0.1", 47817)), ConnectOrder.plan(listOf(pc("a", last = "10.0.0.2")), lan = false))
    }

    @Test
    fun duplicatesAndBadAddressesAreSkipped() {
        val plan = ConnectOrder.plan(
            listOf(pc("a", last = "10.0.0.2", manual = "10.0.0.2"), pc("b", last = "127.0.0.1", manual = "nope")),
            lan = true,
        )
        assertEquals(
            listOf(Attempt(Route.USB, "127.0.0.1", 47817), Attempt(Route.LAST, "10.0.0.2", 47817, setOf("a")), Attempt(Route.DISCOVER, null, 47817)),
            plan,
        )
    }

    /** PC の鍵が作り直されて組み直した後: 古い行と新しい行が同じアドレスを持つ。1 度の試しで、どちらの鍵でもつながる(番号が違えば別の口)。 */
    @Test
    fun oneAddressOfTwoPcsAcceptsEitherKey() {
        val plan = ConnectOrder.plan(
            listOf(pc("old", last = "10.0.0.2"), pc("new", manual = "10.0.0.2"), pc("other", port = 50000, last = "10.0.0.2")),
            lan = true,
        )
        assertEquals(
            listOf(
                Attempt(Route.USB, "127.0.0.1", 47817),
                Attempt(Route.LAST, "10.0.0.2", 47817, setOf("old", "new")), Attempt(Route.LAST, "10.0.0.2", 50000, setOf("other")),
                Attempt(Route.DISCOVER, null, 47817),
            ),
            plan,
        )
    }

    /** USB の口(端末側)と探す時の UDP はいつも 47817。PC の待ち受けの番号が変わっても、USB の口は PC 側が張り替える。覚えた番号は LAN の番地にだけ使う。 */
    @Test
    fun usbAndSearchUseTheFixedPortAndLanUsesTheRememberedOne() {
        val plan = ConnectOrder.plan(listOf(pc("b", port = 50000, last = "10.0.0.2", manual = "10.0.0.3"), pc("a")), lan = true)
        assertEquals(
            listOf(
                Attempt(Route.USB, "127.0.0.1", 47817),
                Attempt(Route.LAST, "10.0.0.2", 50000, setOf("b")), Attempt(Route.MANUAL, "10.0.0.3", 50000, setOf("b")),
                Attempt(Route.DISCOVER, null, 47817),
            ),
            plan,
        )
    }

    @Test
    fun noPcsNoAttempts() {
        assertEquals(emptyList<Attempt>(), ConnectOrder.plan(emptyList(), lan = true))
    }

    // ---- IPv4 ----

    @Test
    fun ipv4Accepted() {
        assertArrayEquals(byteArrayOf(192.toByte(), 168.toByte(), 1, 10), Ipv4.parse("192.168.1.10"))
        assertArrayEquals(byteArrayOf(0, 0, 0, 0), Ipv4.parse("0.0.0.0"))
        assertArrayEquals(byteArrayOf(-1, -1, -1, -1), Ipv4.parse("255.255.255.255"))
        assertEquals("10.0.0.5", Ipv4.normalize("  10.0.0.5 "))
    }

    @Test
    fun ipv4Rejected() {
        listOf("", "192.168.1", "192.168.1.10.5", "256.1.1.1", "1.2.3.-4", "a.b.c.d", "01.2.3.4", "1..2.3", "1.2.3.4:80", "pc.local", "1 .2.3.4", "１.2.3.4")
            .forEach { assertNull(it, Ipv4.parse(it)) }
    }

    // ---- 保存の形 ----

    @Test
    fun entryRoundTrips() {
        val e = PcEntry("id", "name", "FP", "TOK", pairedAt = 1_700_000_000_000, port = 50000, lastHost = "10.0.0.2", manualHost = null)
        assertEquals(e, PcEntry.fromJson(JSONObject(e.toJson().toString())))
        assertFalse(e.toJson().has("manualHost"))
    }

    /** PC のポートを変えていても、USB で 1 度つなげば、次に LAN でつなぐ番号が分かる(前の版の PC は言わないので、前のまま)。 */
    @Test
    fun whatIsRememberedAfterJoining() {
        val before = pc("a", last = "10.0.0.2", manual = "10.0.0.3")
        val ack = HelloAckMsg(true, null, "a", "PC", "0.1.0", port = 50000)
        assertEquals(before.copy(pcName = "PC", port = 50000), before.after(ack, null, LinkSocket.PORT))
        assertEquals(before.copy(pcName = "PC", port = 50001), before.copy(port = 50001).after(ack.copy(port = null), null, LinkSocket.PORT))
        assertEquals(before.copy(pcName = "PC", port = 47900, lastHost = "10.0.0.9"), before.after(ack, "10.0.0.9", 47900))
    }

    @Test
    fun v020EntryStillReads() {
        val old = JSONObject("""{"pcInstanceId":"id","pcName":"name","fingerprint":"FP","token":"TOK"}""")
        assertEquals(PcEntry("id", "name", "FP", "TOK", 0, LinkSocket.PORT, null, null), PcEntry.fromJson(old))
    }

    // ---- 依存(接続の部品はカメラと画面を知らない) ----

    @Test
    fun linkDependsOnNeitherCameraNorApp() {
        val gradle = File("build.gradle.kts").readText() // 単体テストは link のフォルダで動く
        assertFalse(gradle.contains("project(\":camera\")"))
        assertFalse(gradle.contains("project(\":app\")"))
    }

    @Test
    fun portIsCamPanes() {
        assertEquals(47817, LinkSocket.PORT)
    }
}
