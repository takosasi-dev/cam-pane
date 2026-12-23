// PC への TLS 1.2 の接続 1 本。ペアリング済みなら、握手の中で証明書の DER の SHA-256 を覚えた指紋と比べ、
// 合わなければ何も送らずに閉じる(FingerprintMismatchException)。ペアリングの時だけ証明書を受け入れて DER を控える。
// 送りの待ち行列は接続ごとに持つ: 相手が読まずに送りが詰まっても、読む側と次の接続を待たせない。無通信も接続ごとに見張る。
package io.github.takosasidev.campane.link

import android.annotation.SuppressLint
import java.io.BufferedInputStream
import java.io.BufferedOutputStream
import java.io.Closeable
import java.io.FilterInputStream
import java.io.IOException
import java.net.InetAddress
import java.net.InetSocketAddress
import java.net.Socket
import java.net.SocketTimeoutException
import java.security.cert.CertificateException
import java.security.cert.X509Certificate
import java.util.concurrent.Executors
import java.util.concurrent.RejectedExecutionException
import java.util.concurrent.atomic.AtomicInteger
import java.util.concurrent.locks.ReentrantLock
import javax.net.ssl.SSLContext
import javax.net.ssl.SSLSocket
import javax.net.ssl.X509TrustManager
import kotlin.concurrent.thread
import kotlin.concurrent.withLock

/** 相手の証明書が、覚えたどの指紋とも合わなかった。 */
class FingerprintMismatchException : IOException("server certificate does not match the paired fingerprint")

class LinkSocket private constructor(private val raw: Socket, private val tls: SSLSocket, val certDer: ByteArray, silenceMs: Int) : Closeable {
    /** 相手の証明書の DER の SHA-256(16 進の大文字)。 */
    val fingerprint: String = Hex.of(sha256(certDer))
    /** 何も届いていない間の刻みの数(見張りが足し、届くたびに 0 に戻る)。 */
    private val quiet = AtomicInteger()
    @Volatile private var silent = false
    private val input = BufferedInputStream(object : FilterInputStream(tls.inputStream) {
        override fun read(b: ByteArray, off: Int, len: Int): Int = super.read(b, off, len).also { quiet.set(0) }
    }, 64 * 1024)
    private val output = BufferedOutputStream(tls.outputStream, 64 * 1024)
    /** 待った順に渡す: 映像を送り続けていても、Pong が後回しにされ続けない(PC は 5 秒 Pong が無いと切る)。 */
    private val writeLock = ReentrantLock(true)
    private val outbox = Executors.newSingleThreadExecutor { r -> Thread(r, "CamPaneOutbox").apply { isDaemon = true } }

    init {
        // 読みの時間切れ(soTimeout)には頼れない: Android 7 の TLS は、別のスレッドが送るたびに待ちを測り直すので、送り続けている間は切れたと分からない。
        // 時計でなく刻みで数えるのは、端末が止まっていた間の分を無通信に入れないため。
        thread(isDaemon = true, name = "CamPaneWatch") {
            while (!outbox.isShutdown) {
                Thread.sleep(silenceMs / 10L)
                if (quiet.incrementAndGet() > 10) {
                    silent = true
                    close()
                }
            }
        }
    }

    /** 次の枠。流れが終わったら null。[connect] の readTimeoutMs の間、何も届かなければ SocketTimeoutException(接続はもう閉じている)。 */
    fun read(): Frame? {
        val frame = try {
            FrameCodec.read(input)
        } catch (e: IOException) {
            if (silent) null else throw e
        }
        return frame ?: if (silent) throw SocketTimeoutException() else null
    }

    /**
     * その場で送る(枠が混ざらないよう 1 つのロックを通す)。相手が読まない間は戻らないので、メインスレッドと読む側のスレッドからは [post] を使う。
     * 映像は、待たされる間に溜まった分を捨てて枚数を決めるので、専用のスレッドからこれを使う。
     */
    fun send(type: Int, payload: ByteArray = EMPTY) {
        writeLock.withLock { FrameCodec.write(output, type, payload) }
    }

    /** 受け付けた順に別のスレッドで送る。送れなければ(閉じた後も)[onFail] を呼ぶ(呼ぶスレッドは決まっていない)。 */
    fun post(type: Int, payload: ByteArray = EMPTY, onFail: (() -> Unit)? = null) {
        try {
            outbox.execute {
                try {
                    send(type, payload)
                } catch (_: Exception) {
                    onFail?.invoke()
                }
            }
        } catch (_: RejectedExecutionException) {
            onFail?.invoke()
        }
    }

    /** 待っている送りと [last] を順に送ってから閉じる(詰まっていれば、読む側が無通信に気づいて閉じる)。 */
    fun finish(last: List<Pair<Int, ByteArray>>) {
        try {
            outbox.execute {
                try {
                    last.forEach { (type, payload) -> send(type, payload) }
                } catch (_: Exception) {
                    // もう切れている
                }
                close()
            }
        } catch (_: RejectedExecutionException) {
            // もう閉じている
        }
    }

    /** 読みや送りで待っている別のスレッドも起こすため、下の TCP から閉じる。待っていた送りは、失敗として返る。 */
    override fun close() {
        outbox.shutdown()
        try {
            raw.close()
        } catch (_: Exception) {
        }
        try {
            tls.close()
        } catch (_: Exception) {
        }
    }

    companion object {
        const val PORT = 47817
        private val EMPTY = ByteArray(0)
        private const val CONNECT_TIMEOUT_MS = 3_000
        val LOOPBACK: InetAddress = InetAddress.getByAddress(byteArrayOf(127, 0, 0, 1))

        /**
         * [host]:[port] へつなぐ(既定は 127.0.0.1。LAN でも TLS と指紋の照合は同じ)。[trusted] が null ならペアリング用
         * (証明書を受け入れる)、そうでなければ指紋(16 進)の集まりで、どれとも合わなければ FingerprintMismatchException。
         * [readTimeoutMs] は、握手の待ちと、つながった後の無通信の上限。
         */
        fun connect(port: Int, trusted: Set<String>?, readTimeoutMs: Int, host: InetAddress = LOOPBACK): LinkSocket {
            val trust = PinningTrustManager(trusted)
            val context = SSLContext.getInstance("TLSv1.2")
            context.init(null, arrayOf(trust), null)
            val raw = Socket()
            try {
                // 名前の解決を通さず、番地をそのまま使う
                raw.connect(InetSocketAddress(host, port), CONNECT_TIMEOUT_MS)
                raw.tcpNoDelay = true
                raw.soTimeout = readTimeoutMs
                val tls = context.socketFactory.createSocket(raw, host.hostAddress, port, true) as SSLSocket
                tls.enabledProtocols = arrayOf("TLSv1.2")
                try {
                    tls.startHandshake() // 明示で呼ぶ(getSession だけだと失敗が例外にならない)
                } catch (e: Exception) {
                    if (trust.mismatch) throw FingerprintMismatchException()
                    throw e
                }
                val der = trust.certDer ?: throw IOException("no server certificate")
                raw.soTimeout = 0 // ここからは LinkSocket が自分で見張る
                return LinkSocket(raw, tls, der, readTimeoutMs)
            } catch (e: Exception) {
                try {
                    raw.close()
                } catch (_: Exception) {
                }
                throw e
            }
        }
    }

    /** 相手の先頭の証明書の DER を控え、[trusted] があればその指紋と比べる。ホスト名は見ない(指紋で置き換える)。 */
    @SuppressLint("CustomX509TrustManager")
    private class PinningTrustManager(private val trusted: Set<String>?) : X509TrustManager {
        @Volatile var certDer: ByteArray? = null
        @Volatile var mismatch = false

        override fun checkClientTrusted(chain: Array<out X509Certificate>?, authType: String?) =
            throw CertificateException("client certificates are not used")

        override fun checkServerTrusted(chain: Array<out X509Certificate>?, authType: String?) {
            val der = chain?.firstOrNull()?.encoded ?: throw CertificateException("no certificate")
            certDer = der
            if (trusted != null && Hex.of(sha256(der)) !in trusted) {
                mismatch = true
                throw CertificateException("fingerprint mismatch")
            }
        }

        override fun getAcceptedIssuers(): Array<X509Certificate> = arrayOf()
    }
}
