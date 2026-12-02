// Canvas で描く線画: この端末(タブレット)から PC の窓へカメラの絵が渡る図(ホームの空の状態とペアリングの探している間)と、
// 許可を待つ間の細い動く線。画像のファイルは使わない。動く物は描く段でだけ値を読む(作り直しをしない)。
// 映す画面では使わない(あちらは灯だけが動く)。
package io.github.takosasidev.campane

import androidx.compose.animation.core.LinearEasing
import androidx.compose.animation.core.RepeatMode
import androidx.compose.animation.core.animateFloat
import androidx.compose.animation.core.infiniteRepeatable
import androidx.compose.animation.core.rememberInfiniteTransition
import androidx.compose.animation.core.tween
import androidx.compose.foundation.Canvas
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.width
import androidx.compose.runtime.Composable
import androidx.compose.runtime.State
import androidx.compose.ui.Modifier
import androidx.compose.ui.geometry.CornerRadius
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.geometry.Size
import androidx.compose.ui.graphics.PathEffect
import androidx.compose.ui.graphics.StrokeCap
import androidx.compose.ui.graphics.drawscope.DrawScope
import androidx.compose.ui.graphics.drawscope.Stroke
import androidx.compose.ui.graphics.drawscope.clipRect
import androidx.compose.ui.unit.dp

/**
 * 左にこの端末(横向きのタブレット、画面にファインダーの四隅)、右に PC(画面の中に映像の窓)、間を点線でつなぐ。
 * [travelling] が真なら点線の上を青緑の点が左から右へ流れる(探している間)。偽なら真ん中に右向きの印。
 */
@Composable
fun LinkArt(travelling: Boolean, modifier: Modifier = Modifier) {
    val progress: State<Float>? = if (travelling) {
        rememberInfiniteTransition(label = "link").animateFloat(
            0f, 1f, infiniteRepeatable(tween(1600, easing = LinearEasing), RepeatMode.Restart), label = "linkDot",
        )
    } else {
        null
    }
    Canvas(modifier.fillMaxWidth().height(168.dp)) {
        val u = minOf(size.height / 168f, size.width / 600f)
        val cy = size.height / 2
        val tablet = Offset(size.width / 2 - 170 * u, cy)
        val pc = Offset(size.width / 2 + 170 * u, cy - 10 * u)
        drawTablet(tablet, u)
        drawPc(pc, u)
        // つなぐ点線(タブレットの右の縁から PC の左の縁まで)
        val from = Offset(tablet.x + 80 * u, cy)
        val to = Offset(pc.x - 86 * u, cy)
        drawLine(
            Palette.TextMuted.copy(alpha = 0.6f), from, to, 2.5f * u, StrokeCap.Round,
            PathEffect.dashPathEffect(floatArrayOf(2 * u, 9 * u)),
        )
        val p = progress?.value
        if (p != null) {
            // 流れる点(両端では薄く)
            val x = from.x + (to.x - from.x) * p
            val fade = minOf(p, 1 - p).coerceAtMost(0.15f) / 0.15f
            drawCircle(Palette.Accent.copy(alpha = 0.25f * fade), 11 * u, Offset(x, cy))
            drawCircle(Palette.Accent.copy(alpha = fade), 5 * u, Offset(x, cy))
        } else {
            val mx = (from.x + to.x) / 2
            val s = 7 * u
            drawLine(Palette.Accent, Offset(mx - s / 2, cy - s), Offset(mx + s / 2, cy), 3 * u, StrokeCap.Round)
            drawLine(Palette.Accent, Offset(mx - s / 2, cy + s), Offset(mx + s / 2, cy), 3 * u, StrokeCap.Round)
        }
    }
}

/** 横向きのタブレット(縁・画面・上のレンズ)と、画面の中のファインダーの四隅。 */
private fun DrawScope.drawTablet(c: Offset, u: Float) {
    val w = 160 * u
    val h = 108 * u
    val line = Stroke(2.5f * u)
    drawRoundRect(Palette.SurfaceAlt, Offset(c.x - w / 2, c.y - h / 2), Size(w, h), CornerRadius(14 * u))
    drawRoundRect(Palette.TextMuted, Offset(c.x - w / 2, c.y - h / 2), Size(w, h), CornerRadius(14 * u), line)
    val inset = 12 * u
    val sl = c.x - w / 2 + inset
    val st = c.y - h / 2 + inset
    val sr = c.x + w / 2 - inset
    val sb = c.y + h / 2 - inset
    drawRect(Palette.Bg, Offset(sl, st), Size(sr - sl, sb - st))
    // レンズ(上の縁の真ん中)
    drawCircle(Palette.Accent, 3 * u, Offset(c.x, c.y - h / 2 + inset / 2))
    // 画面の中のかぎ括弧
    val g = 10 * u
    val a = 14 * u
    val l = sl + g
    val t = st + g
    val r = sr - g
    val b = sb - g
    listOf(
        Triple(Offset(l, t), 1f, 1f), Triple(Offset(r, t), -1f, 1f),
        Triple(Offset(l, b), 1f, -1f), Triple(Offset(r, b), -1f, -1f),
    ).forEach { (o, dx, dy) ->
        drawLine(Palette.Text.copy(alpha = 0.8f), o, Offset(o.x + dx * a, o.y), 2 * u, StrokeCap.Round)
        drawLine(Palette.Text.copy(alpha = 0.8f), o, Offset(o.x, o.y + dy * a), 2 * u, StrokeCap.Round)
    }
}

/** PC の画面(台つき)と、その中の映像の窓(青緑の縁とレンズの丸)。 */
private fun DrawScope.drawPc(c: Offset, u: Float) {
    val w = 172 * u
    val h = 110 * u
    val line = Stroke(2.5f * u)
    val left = c.x - w / 2
    val top = c.y - h / 2
    drawRoundRect(Palette.SurfaceAlt, Offset(left, top), Size(w, h), CornerRadius(10 * u))
    drawRoundRect(Palette.TextMuted, Offset(left, top), Size(w, h), CornerRadius(10 * u), line)
    // 台
    drawLine(Palette.TextMuted, Offset(c.x, top + h), Offset(c.x, top + h + 18 * u), 2.5f * u, StrokeCap.Round)
    drawLine(Palette.TextMuted, Offset(c.x - 28 * u, top + h + 18 * u), Offset(c.x + 28 * u, top + h + 18 * u), 2.5f * u, StrokeCap.Round)
    // 映像の窓
    val ww = 92 * u
    val wh = 60 * u
    val wl = c.x - ww / 2
    val wt = c.y - wh / 2
    drawRoundRect(Palette.Bg, Offset(wl, wt), Size(ww, wh), CornerRadius(6 * u))
    drawRoundRect(Palette.Accent, Offset(wl, wt), Size(ww, wh), CornerRadius(6 * u), Stroke(2 * u))
    drawLine(Palette.Accent.copy(alpha = 0.5f), Offset(wl, wt + 10 * u), Offset(wl + ww, wt + 10 * u), 1.5f * u)
    drawCircle(Palette.Accent, 9 * u, Offset(c.x, wt + 35 * u), style = Stroke(2 * u))
    drawCircle(Palette.Accent, 3 * u, Offset(c.x, wt + 35 * u))
}

/** 許可を待つ間の細い線: 地の線の上を短い青緑の線が左から右へ流れる。 */
@Composable
fun WaitBar(modifier: Modifier = Modifier) {
    val t = rememberInfiniteTransition(label = "wait").animateFloat(
        0f, 1f, infiniteRepeatable(tween(1800, easing = LinearEasing), RepeatMode.Restart), label = "waitPos",
    )
    Canvas(modifier.width(200.dp).height(4.dp)) {
        val r = CornerRadius(size.height / 2)
        drawRoundRect(Palette.Border, cornerRadius = r)
        val seg = size.width * 0.3f
        val x = -seg + (size.width + seg) * t.value
        clipRect { drawRoundRect(Palette.Accent, Offset(x, 0f), Size(seg, size.height), r) }
    }
}
