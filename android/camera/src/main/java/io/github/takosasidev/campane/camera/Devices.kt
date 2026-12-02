// 端末のカメラの一覧(向き・ライトの有無・センサーの向き・SurfaceTexture 向けに出せる大きさ)と、
// 既定の H.264 のエンコーダーが受ける大きさとフレームレートの問い合わせ。読めなければ空(または「受ける」)で返す。
package io.github.takosasidev.campane.camera

import android.content.Context
import android.graphics.SurfaceTexture
import android.hardware.camera2.CameraCharacteristics
import android.hardware.camera2.CameraManager
import android.media.MediaCodec

/** [facing] は StreamConfig の camera の値(back・front。外付けは back として扱う)。 */
class CameraInfo(val id: String, val facing: String, val hasFlash: Boolean, val sensorOrientation: Int, val sizes: List<VideoSize>)

object Devices {
    const val MIME = "video/avc"

    /** 背面が先。読めないカメラは飛ばす。 */
    fun cameras(context: Context): List<CameraInfo> {
        val manager = context.getSystemService(CameraManager::class.java) ?: return emptyList()
        val ids = try {
            manager.cameraIdList.toList()
        } catch (e: Exception) {
            return emptyList()
        }
        return ids.mapNotNull { id ->
            try {
                val c = manager.getCameraCharacteristics(id)
                val sizes = c.get(CameraCharacteristics.SCALER_STREAM_CONFIGURATION_MAP)
                    ?.getOutputSizes(SurfaceTexture::class.java)
                    ?.map { VideoSize(it.width, it.height) }
                    .orEmpty()
                CameraInfo(
                    id,
                    if (c.get(CameraCharacteristics.LENS_FACING) == CameraCharacteristics.LENS_FACING_FRONT) "front" else "back",
                    c.get(CameraCharacteristics.FLASH_INFO_AVAILABLE) == true,
                    c.get(CameraCharacteristics.SENSOR_ORIENTATION) ?: 0,
                    sizes,
                )
            } catch (e: Exception) {
                null
            }
        }.sortedBy { if (it.facing == "back") 0 else 1 }
    }

    /** 既定のエンコーダーが [VideoSize]・fps を受けるか。エンコーダーを調べられなければ全部「受ける」(開くときに 1 段下げる)。 */
    fun encoderSupport(): (VideoSize, Int) -> Boolean {
        val caps = try {
            val codec = MediaCodec.createEncoderByType(MIME)
            try {
                codec.codecInfo.getCapabilitiesForType(MIME).videoCapabilities
            } finally {
                codec.release()
            }
        } catch (e: Exception) {
            null
        }
        return { size, fps -> caps?.areSizeAndRateSupported(size.width, size.height, fps.toDouble()) ?: true }
    }
}
