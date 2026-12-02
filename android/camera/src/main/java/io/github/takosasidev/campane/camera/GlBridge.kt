// GL 経由の経路(probe の GlBridge を写した物): カメラ → SurfaceTexture(OES)→ EGL14 でエンコーダーの入力の Surface に描く。
// 同じ絵を、画面のプレビューの Surface にも縦横比を保ち rotationDegrees だけ回して描く(プレビューの失敗で圧縮を止めない)。
// GL の文脈は専用のスレッド 1 本。release() は何度呼んでもよく、どのスレッドからでもよい(GL のスレッドで片付け、上限つきで待つ)。
package io.github.takosasidev.campane.camera

import android.graphics.SurfaceTexture
import android.opengl.EGL14
import android.opengl.EGLConfig
import android.opengl.EGLContext
import android.opengl.EGLDisplay
import android.opengl.EGLExt
import android.opengl.EGLSurface
import android.opengl.GLES11Ext
import android.opengl.GLES20
import android.os.Handler
import android.os.HandlerThread
import android.view.Surface
import java.nio.ByteBuffer
import java.nio.ByteOrder
import java.nio.FloatBuffer
import java.util.concurrent.CountDownLatch
import java.util.concurrent.TimeUnit
import java.util.concurrent.atomic.AtomicBoolean

/** 画面のプレビューの描き先。[width]・[height] は Surface の画素。 */
class PreviewTarget(val surface: Surface, val width: Int, val height: Int)

class GlBridge(
    private val encoderSurface: Surface,
    private val width: Int,
    private val height: Int,
    rotationDegrees: Int,
    private val log: (String) -> Unit,
) {
    private val thread = HandlerThread("CamPaneGl").apply { start() }
    private val handler = Handler(thread.looper)
    private val released = AtomicBoolean(false)
    private val releaseDone = CountDownLatch(1)
    private val previewTex = floats(*Choices.texCoords(rotationDegrees))
    private val previewVideo = Choices.rotated(VideoSize(width, height), rotationDegrees)

    // ここから下は GL のスレッドだけが触る。
    private var display: EGLDisplay = EGL14.EGL_NO_DISPLAY
    private var config: EGLConfig? = null
    private var context: EGLContext = EGL14.EGL_NO_CONTEXT
    private var eglSurface: EGLSurface = EGL14.EGL_NO_SURFACE
    private var texture: SurfaceTexture? = null
    private var cameraSurface: Surface? = null
    private var program = 0
    private var textureId = 0
    private val matrix = FloatArray(16)
    private var preview: PreviewTarget? = null
    private var previewEgl: EGLSurface = EGL14.EGL_NO_SURFACE
    private var previewFailed = false
    private var encoderFailed = false

    /** GL を用意し、カメラの出力先にする Surface を返す。5 秒で終わらなければ投げる。 */
    fun start(): Surface {
        val latch = CountDownLatch(1)
        var result: Surface? = null
        var error: Throwable? = null
        val posted = !released.get() && handler.post {
            try {
                result = setUp()
            } catch (t: Throwable) {
                error = t
            } finally {
                latch.countDown()
            }
        }
        if (!posted) throw IllegalStateException("GL のスレッドが止まっている")
        if (!latch.await(5, TimeUnit.SECONDS)) throw IllegalStateException("GL の用意が 5 秒で終わらなかった")
        error?.let { throw IllegalStateException("GL の用意に失敗: $it", it) }
        return result ?: throw IllegalStateException("GL の用意に失敗")
    }

    /**
     * プレビューの描き先を替える(null で外す)。外すときは GL のスレッドが手を離すまで 1 秒まで待つ
     * (SurfaceView の surfaceDestroyed から呼ぶので、消えた面に描かないように)。
     */
    fun setPreview(target: PreviewTarget?) {
        val done = CountDownLatch(1)
        val posted = !released.get() && handler.post {
            try {
                dropPreview()
                preview = target
                previewFailed = false
            } finally {
                done.countDown()
            }
        }
        if (posted && target == null) done.await(1, TimeUnit.SECONDS)
    }

    private fun setUp(): Surface {
        display = EGL14.eglGetDisplay(EGL14.EGL_DEFAULT_DISPLAY)
        check(display != EGL14.EGL_NO_DISPLAY) { "eglGetDisplay" }
        val version = IntArray(2)
        check(EGL14.eglInitialize(display, version, 0, version, 1)) { "eglInitialize ${eglError()}" }
        val attributes = intArrayOf(
            EGL14.EGL_RED_SIZE, 8, EGL14.EGL_GREEN_SIZE, 8, EGL14.EGL_BLUE_SIZE, 8, EGL14.EGL_ALPHA_SIZE, 8,
            EGL14.EGL_RENDERABLE_TYPE, EGL14.EGL_OPENGL_ES2_BIT,
            EGL_RECORDABLE_ANDROID, 1,
            EGL14.EGL_NONE,
        )
        val configs = arrayOfNulls<EGLConfig>(1)
        val count = IntArray(1)
        check(EGL14.eglChooseConfig(display, attributes, 0, configs, 0, 1, count, 0) && count[0] > 0) {
            "eglChooseConfig(EGL_RECORDABLE_ANDROID) ${eglError()}"
        }
        config = configs[0]
        context = EGL14.eglCreateContext(
            display, configs[0], EGL14.EGL_NO_CONTEXT, intArrayOf(EGL14.EGL_CONTEXT_CLIENT_VERSION, 2, EGL14.EGL_NONE), 0,
        )
        check(context != EGL14.EGL_NO_CONTEXT) { "eglCreateContext ${eglError()}" }
        eglSurface = EGL14.eglCreateWindowSurface(display, configs[0], encoderSurface, intArrayOf(EGL14.EGL_NONE), 0)
        check(eglSurface != EGL14.EGL_NO_SURFACE) { "eglCreateWindowSurface ${eglError()}" }
        check(EGL14.eglMakeCurrent(display, eglSurface, eglSurface, context)) { "eglMakeCurrent ${eglError()}" }

        program = buildProgram()
        val ids = IntArray(1)
        GLES20.glGenTextures(1, ids, 0)
        textureId = ids[0]
        GLES20.glBindTexture(GLES11Ext.GL_TEXTURE_EXTERNAL_OES, textureId)
        GLES20.glTexParameteri(GLES11Ext.GL_TEXTURE_EXTERNAL_OES, GLES20.GL_TEXTURE_MIN_FILTER, GLES20.GL_LINEAR)
        GLES20.glTexParameteri(GLES11Ext.GL_TEXTURE_EXTERNAL_OES, GLES20.GL_TEXTURE_MAG_FILTER, GLES20.GL_LINEAR)
        GLES20.glTexParameteri(GLES11Ext.GL_TEXTURE_EXTERNAL_OES, GLES20.GL_TEXTURE_WRAP_S, GLES20.GL_CLAMP_TO_EDGE)
        GLES20.glTexParameteri(GLES11Ext.GL_TEXTURE_EXTERNAL_OES, GLES20.GL_TEXTURE_WRAP_T, GLES20.GL_CLAMP_TO_EDGE)

        val st = SurfaceTexture(textureId)
        st.setDefaultBufferSize(width, height)
        st.setOnFrameAvailableListener({ drawFrame() }, handler)
        texture = st
        return Surface(st).also { cameraSurface = it }
    }

    private fun drawFrame() {
        val st = texture ?: return
        try {
            st.updateTexImage()
            st.getTransformMatrix(matrix)
            // 1) エンコーダーの面: 絵をそのまま(回さない。回すのは PC 側。rotationDegrees は StreamConfig で知らせる)
            GLES20.glViewport(0, 0, width, height)
            draw(QUAD_TEX)
            // 時刻は端末の単調な時計(System.nanoTime)。captureUs・sendUs・Pong の t2 と同じ時計にする
            EGLExt.eglPresentationTimeANDROID(display, eglSurface, System.nanoTime())
            if (!EGL14.eglSwapBuffers(display, eglSurface) && !encoderFailed) {
                encoderFailed = true
                log("GL: eglSwapBuffers(encoder) ${eglError()}")
            }
        } catch (e: Exception) {
            if (!encoderFailed) {
                encoderFailed = true
                log("GL: $e")
            }
        }
        drawPreview()
    }

    /** 2) プレビューの面: 縦横比を保って中央に、回して描く。失敗したら外して圧縮だけ続ける。 */
    private fun drawPreview() {
        val target = preview ?: return
        try {
            if (previewEgl == EGL14.EGL_NO_SURFACE) {
                if (previewFailed || !target.surface.isValid) return
                previewEgl = EGL14.eglCreateWindowSurface(display, config, target.surface, intArrayOf(EGL14.EGL_NONE), 0)
                if (previewEgl == EGL14.EGL_NO_SURFACE) {
                    previewFailed = true
                    log("GL: preview eglCreateWindowSurface ${eglError()}")
                    return
                }
            }
            if (!EGL14.eglMakeCurrent(display, previewEgl, previewEgl, context)) return
            GLES20.glViewport(0, 0, target.width, target.height)
            GLES20.glClearColor(0f, 0f, 0f, 1f)
            GLES20.glClear(GLES20.GL_COLOR_BUFFER_BIT)
            val r = Choices.fit(target.width, target.height, previewVideo)
            GLES20.glViewport(r.x, r.y, r.width, r.height)
            draw(previewTex)
            if (!EGL14.eglSwapBuffers(display, previewEgl)) {
                log("GL: preview eglSwapBuffers ${eglError()}")
                dropPreview()
                previewFailed = true
            }
        } catch (e: Exception) {
            log("GL: preview $e")
            dropPreview()
            previewFailed = true
        } finally {
            EGL14.eglMakeCurrent(display, eglSurface, eglSurface, context)
        }
    }

    private fun draw(tex: FloatBuffer) {
        GLES20.glUseProgram(program)
        GLES20.glActiveTexture(GLES20.GL_TEXTURE0)
        GLES20.glBindTexture(GLES11Ext.GL_TEXTURE_EXTERNAL_OES, textureId)
        GLES20.glUniformMatrix4fv(GLES20.glGetUniformLocation(program, "uTex"), 1, false, matrix, 0)
        val pos = GLES20.glGetAttribLocation(program, "aPos")
        val texAttr = GLES20.glGetAttribLocation(program, "aTex")
        GLES20.glEnableVertexAttribArray(pos)
        GLES20.glVertexAttribPointer(pos, 2, GLES20.GL_FLOAT, false, 0, QUAD_POS)
        GLES20.glEnableVertexAttribArray(texAttr)
        GLES20.glVertexAttribPointer(texAttr, 2, GLES20.GL_FLOAT, false, 0, tex)
        GLES20.glDrawArrays(GLES20.GL_TRIANGLE_STRIP, 0, 4)
    }

    private fun dropPreview() {
        if (previewEgl != EGL14.EGL_NO_SURFACE && display != EGL14.EGL_NO_DISPLAY) {
            EGL14.eglMakeCurrent(display, eglSurface, eglSurface, context)
            EGL14.eglDestroySurface(display, previewEgl)
        }
        previewEgl = EGL14.EGL_NO_SURFACE
    }

    /** GL のスレッドで全部片付けてスレッドを止める。wait なら 2 秒まで待ち、終わらなければ false。 */
    fun release(wait: Boolean = true): Boolean {
        if (released.compareAndSet(false, true)) {
            val posted = handler.post {
                try {
                    tearDown()
                } finally {
                    releaseDone.countDown()
                }
            }
            thread.quitSafely()
            if (!posted) releaseDone.countDown()
        }
        return !wait || releaseDone.await(2, TimeUnit.SECONDS)
    }

    private fun tearDown() {
        texture?.setOnFrameAvailableListener(null)
        cameraSurface?.release()
        texture?.release()
        texture = null
        if (display != EGL14.EGL_NO_DISPLAY) {
            dropPreview()
            if (program != 0) GLES20.glDeleteProgram(program)
            if (textureId != 0) GLES20.glDeleteTextures(1, intArrayOf(textureId), 0)
            EGL14.eglMakeCurrent(display, EGL14.EGL_NO_SURFACE, EGL14.EGL_NO_SURFACE, EGL14.EGL_NO_CONTEXT)
            if (eglSurface != EGL14.EGL_NO_SURFACE) EGL14.eglDestroySurface(display, eglSurface)
            if (context != EGL14.EGL_NO_CONTEXT) EGL14.eglDestroyContext(display, context)
            EGL14.eglReleaseThread()
            EGL14.eglTerminate(display)
        }
        display = EGL14.EGL_NO_DISPLAY
    }

    private fun buildProgram(): Int {
        val p = GLES20.glCreateProgram()
        GLES20.glAttachShader(p, shader(GLES20.GL_VERTEX_SHADER, VERTEX))
        GLES20.glAttachShader(p, shader(GLES20.GL_FRAGMENT_SHADER, FRAGMENT))
        GLES20.glLinkProgram(p)
        val ok = IntArray(1)
        GLES20.glGetProgramiv(p, GLES20.GL_LINK_STATUS, ok, 0)
        check(ok[0] != 0) { "glLinkProgram: ${GLES20.glGetProgramInfoLog(p)}" }
        return p
    }

    private fun shader(type: Int, source: String): Int {
        val s = GLES20.glCreateShader(type)
        GLES20.glShaderSource(s, source)
        GLES20.glCompileShader(s)
        val ok = IntArray(1)
        GLES20.glGetShaderiv(s, GLES20.GL_COMPILE_STATUS, ok, 0)
        check(ok[0] != 0) { "glCompileShader: ${GLES20.glGetShaderInfoLog(s)}" }
        return s
    }

    private fun eglError(): String = "0x${Integer.toHexString(EGL14.eglGetError())}"

    private companion object {
        // EGLExt.EGL_RECORDABLE_ANDROID は API 26 の定数なので値で書く(拡張の値は 0x3142)。
        const val EGL_RECORDABLE_ANDROID = 0x3142

        const val VERTEX = """
attribute vec4 aPos;
attribute vec4 aTex;
uniform mat4 uTex;
varying vec2 vTex;
void main() {
    gl_Position = aPos;
    vTex = (uTex * aTex).xy;
}
"""
        const val FRAGMENT = """
#extension GL_OES_EGL_image_external : require
precision mediump float;
varying vec2 vTex;
uniform samplerExternalOES sTex;
void main() {
    gl_FragColor = texture2D(sTex, vTex);
}
"""
        val QUAD_POS: FloatBuffer = floats(-1f, -1f, 1f, -1f, -1f, 1f, 1f, 1f)
        val QUAD_TEX: FloatBuffer = floats(*Choices.texCoords(0))

        fun floats(vararg v: Float): FloatBuffer =
            ByteBuffer.allocateDirect(v.size * 4).order(ByteOrder.nativeOrder()).asFloatBuffer().apply {
                put(v)
                position(0)
            }
    }
}
