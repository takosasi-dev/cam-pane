// 画面の記号(24x24 の升に線と塗りで描いた ImageVector)。material-icons-extended は入れない(依存を足さない)。
// 色は Icon の tint が決める(ここでは黒で描く)。線は 2 の太さ、端と角は丸める。
package io.github.takosasidev.campane

import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.SolidColor
import androidx.compose.ui.graphics.StrokeCap
import androidx.compose.ui.graphics.StrokeJoin
import androidx.compose.ui.graphics.vector.ImageVector
import androidx.compose.ui.graphics.vector.PathBuilder
import androidx.compose.ui.graphics.vector.path
import androidx.compose.ui.unit.dp

object Glyph {
    /** 止める: 角の丸い四角(塗り)。 */
    val Stop = icon("stop") {
        solid {
            moveTo(8f, 6f); horizontalLineTo(16f)
            quadTo(18f, 6f, 18f, 8f); verticalLineTo(16f)
            quadTo(18f, 18f, 16f, 18f); horizontalLineTo(8f)
            quadTo(6f, 18f, 6f, 16f); verticalLineTo(8f)
            quadTo(6f, 6f, 8f, 6f); close()
        }
    }

    /** 映す: ビデオカメラ(箱とレンズの台形)。 */
    val Camera = icon("camera") { line { videoCamera() } }

    /** カメラが止まっている: ビデオカメラに斜線。 */
    val CameraOff = icon("camera_off") {
        line {
            videoCamera()
            moveTo(3f, 3f); lineTo(21f, 21f)
        }
    }

    /** カメラの切り替え: 写真機の形の中に、回る 2 本の矢。 */
    val SwitchCamera = icon("switch_camera") {
        line {
            moveTo(4f, 7f); horizontalLineTo(7f); lineTo(8.5f, 5f); horizontalLineTo(15.5f); lineTo(17f, 7f); horizontalLineTo(20f)
            quadTo(21f, 7f, 21f, 8f); verticalLineTo(18f); quadTo(21f, 19f, 20f, 19f); horizontalLineTo(4f)
            quadTo(3f, 19f, 3f, 18f); verticalLineTo(8f); quadTo(3f, 7f, 4f, 7f); close()
            // 中心 (12, 13)・半径 3.5 の円を 2 つの弧に分け、それぞれの終わりに矢じり
            moveTo(8.5f, 13f); arcTo(3.5f, 3.5f, 0f, false, true, 15.03f, 11.25f)
            moveTo(15.5f, 9.5f); lineTo(15.03f, 11.25f); lineTo(13.28f, 10.78f)
            moveTo(15.5f, 13f); arcTo(3.5f, 3.5f, 0f, false, true, 8.97f, 14.75f)
            moveTo(8.5f, 16.5f); lineTo(8.97f, 14.75f); lineTo(10.72f, 15.22f)
        }
    }

    /** ライト(消えている): 稲妻の輪郭。 */
    val Light = icon("light") { line { bolt() } }

    /** ライト(点いている): 稲妻の塗り。点いているかは形でも分かるように、輪郭と塗りで分ける。 */
    val LightOn = icon("light_on") {
        solid { bolt() }
        line { bolt() }
    }

    /** 追加: 十字。 */
    val Add = icon("add") {
        line {
            moveTo(12f, 5f); verticalLineTo(19f)
            moveTo(5f, 12f); horizontalLineTo(19f)
        }
    }

    /** 設定: 3 本のつまみ(歯車より少ない線で描ける)。 */
    val Settings = icon("settings") {
        line {
            moveTo(4f, 6f); horizontalLineTo(7f); moveTo(11f, 6f); horizontalLineTo(20f)
            moveTo(4f, 12f); horizontalLineTo(13f); moveTo(17f, 12f); horizontalLineTo(20f)
            moveTo(4f, 18f); horizontalLineTo(6f); moveTo(10f, 18f); horizontalLineTo(20f)
            circle(9f, 6f, 2f)
            circle(15f, 12f, 2f)
            circle(8f, 18f, 2f)
        }
    }

    /** PC: 画面と台。 */
    val Pc = icon("pc") {
        line {
            moveTo(5f, 4f); horizontalLineTo(19f); quadTo(21f, 4f, 21f, 6f); verticalLineTo(14f)
            quadTo(21f, 16f, 19f, 16f); horizontalLineTo(5f); quadTo(3f, 16f, 3f, 14f); verticalLineTo(6f)
            quadTo(3f, 4f, 5f, 4f); close()
            moveTo(12f, 16f); verticalLineTo(20f)
            moveTo(8f, 20f); horizontalLineTo(16f)
        }
    }

    /** 済んだ: チェック。 */
    val Check = icon("check") {
        line {
            moveTo(5f, 12.5f); lineTo(10f, 17.5f); lineTo(19f, 7f)
        }
    }

    /** 問題あり: 三角に「!」。 */
    val Warning = icon("warning") {
        line {
            moveTo(12f, 3.5f); lineTo(21.5f, 20f); horizontalLineTo(2.5f); close()
            moveTo(12f, 9.5f); verticalLineTo(14f)
            moveTo(12f, 17f); verticalLineTo(17.01f)
        }
    }

    /** もう一度: 一周しかけの矢。 */
    val Retry = icon("retry") {
        line {
            moveTo(18.06f, 8.5f); arcTo(7f, 7f, 0f, true, true, 12f, 5f)
            moveTo(10f, 2.8f); lineTo(12.2f, 5f); lineTo(10f, 7.2f)
        }
    }
}

private fun icon(name: String, block: ImageVector.Builder.() -> Unit): ImageVector =
    ImageVector.Builder(name, 24.dp, 24.dp, 24f, 24f).apply(block).build()

private val INK = SolidColor(Color.Black)

private fun ImageVector.Builder.line(draw: PathBuilder.() -> Unit) = path(
    stroke = INK, strokeLineWidth = 2f, strokeLineCap = StrokeCap.Round, strokeLineJoin = StrokeJoin.Round, pathBuilder = draw,
)

private fun ImageVector.Builder.solid(draw: PathBuilder.() -> Unit) = path(fill = INK, pathBuilder = draw)

private fun PathBuilder.videoCamera() {
    moveTo(5f, 7f); horizontalLineTo(13f); quadTo(15f, 7f, 15f, 9f); verticalLineTo(15f)
    quadTo(15f, 17f, 13f, 17f); horizontalLineTo(5f); quadTo(3f, 17f, 3f, 15f); verticalLineTo(9f)
    quadTo(3f, 7f, 5f, 7f); close()
    moveTo(15f, 10.5f); lineTo(20f, 8f); verticalLineTo(16f); lineTo(15f, 13.5f); close()
}

private fun PathBuilder.bolt() {
    moveTo(13.5f, 2f); lineTo(5f, 13.5f); horizontalLineTo(11.5f); lineTo(10.5f, 22f)
    lineTo(19f, 10f); horizontalLineTo(12.5f); close()
}

private fun PathBuilder.circle(cx: Float, cy: Float, r: Float) {
    moveTo(cx - r, cy)
    arcTo(r, r, 0f, true, true, cx + r, cy)
    arcTo(r, r, 0f, true, true, cx - r, cy)
}
