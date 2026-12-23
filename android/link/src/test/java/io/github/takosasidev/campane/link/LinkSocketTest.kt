// LinkSocket を本物の TLS(127.0.0.1、その場で作る証明書)で確かめる: 送りが詰まっても読みと次の接続を待たせない、送っていても無通信に気づく、
// 閉じれば待っていた送りは失敗として返る、finish は順に送ってから閉じる、指紋が違えば断る、映像の間に Pong が割り込める。
package io.github.takosasidev.campane.link

import org.junit.AfterClass
import org.junit.Assert.assertEquals
import org.junit.Assert.assertThrows
import org.junit.Assert.assertTrue
import org.junit.BeforeClass
import org.junit.Test
import java.io.Closeable
import java.io.File
import java.io.IOException
import java.net.InetSocketAddress
import java.net.SocketTimeoutException
import java.nio.file.Files
import java.security.KeyStore
import java.util.concurrent.CountDownLatch
import java.util.concurrent.LinkedBlockingQueue
import java.util.concurrent.TimeUnit
import javax.net.ssl.KeyManagerFactory
import javax.net.ssl.SSLContext
import javax.net.ssl.SSLSocket
import kotlin.concurrent.thread

class LinkSocketTest {
    companion object {
        private const val PASS = "changeit"
        private lateinit var dir: File
        private lateinit var server: SSLContext
        private lateinit var fingerprint: String

        /** 試験の間だけ使う証明書を、JDK の keytool でその場に作る(鍵をリポジトリに置かない)。 */
        @BeforeClass
        @JvmStatic
        fun makeCertificate() {
            dir = Files.createTempDirectory("campane-link").toFile()
            val file = File(dir, "peer.p12")
            val tool = File(System.getProperty("java.home"), "bin/keytool").path
            val made = ProcessBuilder(
                tool, "-genkeypair", "-alias", "peer", "-keyalg", "RSA", "-keysize", "2048", "-dname", "CN=CamPane test", "-validity", "2",
                "-storetype", "PKCS12", "-keystore", file.path, "-storepass", PASS, "-keypass", PASS,
            ).redirectErrorStream(true).start()
            val out = made.inputStream.readBytes()
            assertEquals(String(out), 0, made.waitFor())
            val keys = KeyStore.getInstance("PKCS12").apply { file.inputStream().use { load(it, PASS.toCharArray()) } }
            fingerprint = Hex.of(sha256(keys.getCertificate("peer").encoded))
            val managers = KeyManagerFactory.getInstance(KeyManagerFactory.getDefaultAlgorithm()).apply { init(keys, PASS.toCharArray()) }
            server = SSLContext.getInstance("TLSv1.2").apply { init(managers.keyManagers, null, null) }
        }

        @AfterClass
        @JvmStatic
        fun removeCertificate() {
            dir.deleteRecursively()
        }
    }

    /** 1 本だけ受けて [block] を動かす相手。受けの窓を小さくして、読まない相手をすぐ詰まらせる。 */
    private class Peer(block: (SSLSocket) -> Unit) : Closeable {
        private val listener = server.serverSocketFactory.createServerSocket().apply {
            receiveBufferSize = 8 * 1024
            bind(InetSocketAddress(LinkSocket.LOOPBACK, 0))
        }
        val port: Int get() = listener.localPort

        init {
            thread(isDaemon = true) {
                try {
                    listener.accept().use { block(it as SSLSocket) }
                } catch (_: IOException) {
                    // 断られた・閉じられた
                }
            }
        }

        override fun close() = listener.close()
    }

    private fun connect(peer: Peer, readTimeoutMs: Int = 1_000) = LinkSocket.connect(peer.port, setOf(fingerprint), readTimeoutMs)

    @Test(timeout = 30_000)
    fun aStuckWriteDoesNotHoldUpReading() {
        val done = CountDownLatch(1)
        Peer { s ->
            // 読まずに送るだけの相手(眠った PC や、固まったアプリ)
            repeat(10) {
                FrameCodec.write(s.outputStream, 1, byteArrayOf(it.toByte()))
                Thread.sleep(30)
            }
            done.await()
        }.use { peer ->
            val sock = connect(peer)
            val gaveUp = CountDownLatch(1)
            repeat(20) { sock.post(9, ByteArray(1 shl 20)) }
            sock.post(9, ByteArray(1 shl 20)) { gaveUp.countDown() }
            repeat(10) { assertEquals(it, sock.read()!!.payload[0].toInt()) }
            assertThrows(SocketTimeoutException::class.java) { sock.read() }
            assertEquals("まだ詰まっている", 1L, gaveUp.count)
            sock.close()
            assertTrue("閉じれば、待っていた送りは失敗として返る", gaveUp.await(5, TimeUnit.SECONDS))
            done.countDown()
        }
    }

    /** 送り続けている間も、相手が黙ったら気づく(Android 7 の TLS の読み待ちは、送るたびに測り直されるので当てにしない)。 */
    @Test(timeout = 30_000)
    fun silenceIsNoticedEvenWhileSending() {
        Peer { s ->
            thread(isDaemon = true) {
                repeat(15) { // 上限の 1 秒より長く、少しずつ話してから黙る
                    FrameCodec.write(s.outputStream, 1, byteArrayOf(it.toByte()))
                    Thread.sleep(100)
                }
            }
            while (FrameCodec.read(s.inputStream) != null) Unit // 受けるだけは続ける
        }.use { peer ->
            val sock = connect(peer)
            val closed = CountDownLatch(1)
            thread(isDaemon = true) {
                while (closed.count > 0) {
                    sock.post(9, ByteArray(10)) { closed.countDown() }
                    Thread.sleep(20)
                }
            }
            repeat(15) { assertEquals(it, sock.read()!!.payload[0].toInt()) }
            val heard = System.nanoTime()
            assertThrows(SocketTimeoutException::class.java) { sock.read() }
            val waited = (System.nanoTime() - heard) / 1_000_000
            assertTrue("$waited ms で切った", waited >= 900)
            assertTrue("気づいたら、接続も閉じている", closed.await(5, TimeUnit.SECONDS))
        }
    }

    /** 接続ごとに立てる 2 本(送りの待ち行列と、無通信の見張り)のうち、まだ動いている物。 */
    private fun linkThreads() = Thread.getAllStackTraces().keys.filter { it.name == "CamPaneOutbox" || it.name == "CamPaneWatch" }.toSet()

    @Test(timeout = 30_000)
    fun finishSendsTheRestInOrderAndThenCloses() {
        val before = linkThreads()
        val seen = LinkedBlockingQueue<Int>()
        Peer { s ->
            try {
                while (true) seen += (FrameCodec.read(s.inputStream) ?: break).type
            } catch (_: IOException) {
                // 終わりの合図の無い閉じ方
            }
            seen += -1
        }.use { peer ->
            val sock = connect(peer, 10_000) // 無通信の見張りより先に、finish が閉じる
            sock.post(1)
            sock.post(2, byteArrayOf(7))
            sock.finish(listOf(3 to byteArrayOf(8), 4 to ByteArray(0)))
            assertEquals(listOf(1, 2, 3, 4, -1), List(5) { seen.poll(5, TimeUnit.SECONDS) })
            val refused = CountDownLatch(1)
            sock.post(5) { refused.countDown() }
            assertTrue("閉じた後の送りも失敗として返る", refused.await(5, TimeUnit.SECONDS))
            val until = System.nanoTime() + 5_000_000_000
            while ((linkThreads() - before).isNotEmpty() && System.nanoTime() < until) Thread.sleep(50)
            assertEquals("閉じた接続のスレッドが残っていない", emptySet<Thread>(), linkThreads() - before)
        }
    }

    @Test(timeout = 30_000)
    fun anotherCertificateIsRefusedBeforeAnythingIsSent() {
        val seen = LinkedBlockingQueue<Int>()
        Peer { s ->
            try {
                seen += FrameCodec.read(s.inputStream)?.type ?: -1
            } catch (_: IOException) {
                seen += -1
            }
        }.use { peer ->
            assertThrows(FingerprintMismatchException::class.java) { LinkSocket.connect(peer.port, setOf("00".repeat(32)), 1_000) }
            assertEquals(-1, seen.poll(5, TimeUnit.SECONDS))
        }
    }

    /** 映像を続けて送っていても、後から頼んだ小さい枠が数枚のうちに出る(Pong が 5 秒遅れると PC に切られる)。 */
    @Test(timeout = 30_000)
    fun aPostedFrameGetsInBetweenVideoFrames() {
        val seen = LinkedBlockingQueue<Int>()
        Peer { s ->
            try {
                while (true) seen += (FrameCodec.read(s.inputStream) ?: break).type
            } catch (_: IOException) {
                // 途中で閉じられた
            }
        }.use { peer ->
            val sock = connect(peer)
            thread(isDaemon = true) {
                try {
                    while (true) sock.send(MessageType.VIDEO_FRAME, ByteArray(64 * 1024))
                } catch (_: IOException) {
                    // 閉じた
                }
            }
            repeat(20) {
                assertEquals(MessageType.VIDEO_FRAME, seen.poll(5, TimeUnit.SECONDS))
                seen.clear()
                sock.post(MessageType.PONG)
                val before = generateSequence { seen.poll(5, TimeUnit.SECONDS) }.take(200).takeWhile { type -> type != MessageType.PONG }.count()
                assertTrue("Pong の前に映像が $before 枚", before < 50)
            }
            sock.close()
        }
    }
}
