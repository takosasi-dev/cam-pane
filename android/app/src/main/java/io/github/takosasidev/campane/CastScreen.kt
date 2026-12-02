// 映す画面(§9.4・ファインダー): 全面のプレビュー、絵の矩形の四隅のかぎ括弧、上の「送信中 → {PC 名}」の帯と明滅する灯、下に浮かぶ操作。
// 映像の上は平らな半透明の塗りだけ(影・ぼかし・グラデーションを置かない)。動き続けるのは灯だけで、それも 1 秒に約 12 回しか描き直さない。
// 止める・帯は消さない(FR-3・INV-3)。切り替え・ライト・大きさ・fps は 5 秒触らないと消え、プレビューを押すと出る。
package io.github.takosasidev.campane

import android.os.SystemClock
import android.view.SurfaceHolder
import android.view.SurfaceView
import androidx.compose.animation.AnimatedVisibility
import androidx.compose.animation.core.animateFloatAsState
import androidx.compose.animation.core.tween
import androidx.compose.animation.fadeIn
import androidx.compose.animation.fadeOut
import androidx.compose.foundation.Canvas
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.gestures.detectTapGestures
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.BoxWithConstraints
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.selection.selectable
import androidx.compose.foundation.selection.toggleable
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.Icon
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.State
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableFloatStateOf
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.layout.onSizeChanged
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.StrokeCap
import androidx.compose.ui.graphics.drawscope.DrawScope
import androidx.compose.ui.graphics.vector.ImageVector
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.compose.ui.viewinterop.AndroidView
import io.github.takosasidev.campane.camera.Choices
import io.github.takosasidev.campane.camera.Fit
import io.github.takosasidev.campane.camera.VideoSize
import kotlinx.coroutines.delay
import kotlin.math.PI
import kotlin.math.cos

/** 操作(止める以外)を出したままにする時間。 */
private const val CONTROLS_HIDE_MS = 5_000L
/** 灯の明滅の一周と、描き直す間隔(毎フレームにしない。dtab は映像の圧縮で手一杯)。 */
private const val LAMP_PERIOD_MS = 2_400L
private const val LAMP_STEP_MS = 80L

/**
 * ファインダーの四隅を置く矩形(画面の画素)。GL がプレビューを描くときと同じ式(回した大きさを縦横比を保って中央に)。
 * 大きさがまだ分からないときは画面全体。
 */
fun finderRect(viewWidth: Int, viewHeight: Int, size: VideoSize?, rotation: Int): Fit =
    if (size == null) Fit(0, 0, viewWidth, viewHeight) else Choices.fit(viewWidth, viewHeight, Choices.rotated(size, rotation))

@Composable
fun CastScreen(ui: UiState, connector: Connector) {
    BoxWithConstraints(Modifier.fillMaxSize().background(Color.Black)) {
        // プレビューは GL が縦横比を保って描く(余白は黒)。面が消えるときは GL が手を離すまで待つ
        AndroidView(
            factory = { context ->
                SurfaceView(context).apply {
                    holder.addCallback(object : SurfaceHolder.Callback {
                        override fun surfaceCreated(holder: SurfaceHolder) = Unit
                        override fun surfaceChanged(holder: SurfaceHolder, format: Int, width: Int, height: Int) =
                            connector.previewChanged(holder.surface, width, height)
                        override fun surfaceDestroyed(holder: SurfaceHolder) = connector.previewChanged(null, 0, 0)
                    })
                }
            },
            modifier = Modifier.fillMaxSize(),
        )
        val stopped = ui.castMessage
        if (stopped == null) {
            // 操作の出し入れ: 押すたびに [touched] を進めて、消えるまでの 5 秒を数え直す
            var shown by remember { mutableStateOf(true) }
            var touched by remember { mutableIntStateOf(0) }
            LaunchedEffect(shown, touched) {
                if (shown) {
                    delay(CONTROLS_HIDE_MS)
                    shown = false
                }
            }
            val toggleLabel = stringResource(R.string.cast_controls_toggle)
            Box(
                Modifier.fillMaxSize()
                    .clickable(onClickLabel = toggleLabel, indication = null, interactionSource = null) {
                        shown = !shown
                        touched++
                    },
            )
            val r = finderRect(constraints.maxWidth, constraints.maxHeight, ui.size, ui.rotation)
            // 操作が出ている間は、下の 2 つのかぎ括弧を操作の帯の上へ逃がす(帯の札に重ねない)。消えたら絵の矩形の位置へ戻す
            var controlsHeight by remember { mutableIntStateOf(0) }
            val density = LocalDensity.current
            val inset = with(density) { FINDER_INSET.toPx() }
            val controlsTop = if (shown && controlsHeight > 0) (constraints.maxHeight - controlsHeight).toFloat() else null
            val bottom = animateFloatAsState(
                finderBottom(r, inset, controlsTop, with(density) { 12.dp.toPx() }), tween(200), label = "finderBottom",
            )
            FinderCorners(r.x, r.y, r.width, bottom)
            SendingBand(ui.pcName, Modifier.align(Alignment.TopCenter).padding(top = 16.dp))
            if (ui.showOverlay) {
                DiagnosticsTag(
                    stringResource(R.string.overlay_format, ui.size?.toString() ?: "-", ui.fps, ui.sentFps, ui.dropped, ui.pcShown, ui.pcDropped, ui.pcErrors),
                    Modifier.align(Alignment.TopStart).padding(start = 80.dp, top = 80.dp),
                )
            }
            CastControls(
                ui, connector, shown, onUse = { touched++ },
                Modifier.align(Alignment.BottomCenter).onSizeChanged { controlsHeight = it.height },
            )
        } else {
            StoppedCard(text(stopped), connector)
        }
    }
}

/** 四隅を絵の矩形の内側へ寄せる幅。 */
private val FINDER_INSET = 20.dp

/**
 * 下のかぎ括弧の y(画素)。ふだんは絵の矩形の下から [inset] 上。操作が出ている間([controlsTop] が null でない)は、
 * 操作の帯の上端から [gap] 上より下へは置かない。
 */
fun finderBottom(r: Fit, inset: Float, controlsTop: Float?, gap: Float): Float {
    val own = r.y + r.height - inset
    return if (controlsTop == null) own else minOf(own, controlsTop - gap)
}

/**
 * ファインダーの四隅のかぎ括弧。絵の矩形の内側 20dp に、腕 40dp・太さ 3dp。下に太めの影を敷く(明るい絵でも線が見える)。
 * 下の辺の位置 [bottom] は描く段で読む(動かす間も作り直さない)。
 */
@Composable
private fun FinderCorners(x: Int, y: Int, width: Int, bottom: State<Float>) {
    Canvas(Modifier.fillMaxSize()) {
        if (width <= 0) return@Canvas
        val inset = FINDER_INSET.toPx()
        val left = x + inset
        val top = y + inset
        val right = x + width - inset
        val low = bottom.value
        if (low <= top) return@Canvas
        val arm = 40.dp.toPx().coerceAtMost(minOf(right - left, low - top) / 3f)
        corners(left, top, right, low, arm, Palette.FinderShade, 6.dp.toPx())
        corners(left, top, right, low, arm, Palette.FinderLine, 3.dp.toPx())
    }
}

private fun DrawScope.corners(l: Float, t: Float, r: Float, b: Float, arm: Float, color: Color, stroke: Float) {
    fun bracket(cx: Float, cy: Float, dx: Float, dy: Float) {
        drawLine(color, Offset(cx, cy), Offset(cx + dx * arm, cy), stroke, StrokeCap.Round)
        drawLine(color, Offset(cx, cy), Offset(cx, cy + dy * arm), stroke, StrokeCap.Round)
    }
    bracket(l, t, 1f, 1f)
    bracket(r, t, -1f, 1f)
    bracket(l, b, 1f, -1f)
    bracket(r, b, -1f, -1f)
}

/** 上の帯「送信中 → {PC 名}」(D-5・INV-3。カメラが動いている間は消さない)。丸い札の形で、絵の上の端を広く隠さない。 */
@Composable
private fun SendingBand(pcName: String, modifier: Modifier) {
    val shape = RoundedCornerShape(50)
    Row(
        modifier.widthIn(max = 720.dp).heightIn(min = 48.dp)
            .background(Palette.Glass, shape).border(1.dp, Palette.GlassEdge, shape)
            .padding(start = 18.dp, end = 24.dp),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        LiveLamp()
        Spacer(Modifier.width(12.dp))
        Text(
            stringResource(R.string.cast_sending, pcName), style = MaterialTheme.typography.titleMedium, color = Palette.Text,
            maxLines = 1, overflow = TextOverflow.Ellipsis,
        )
    }
}

/**
 * 送信中の灯: 青緑の丸がゆっくり明滅する(録画の赤にしない)。濃さは描く段だけで読み、帯の文字は描き直さない。
 * 一番薄いときでも 0.45 残す(どの瞬間の画面写真にも灯が写る)。
 */
@Composable
private fun LiveLamp() {
    val phase = remember { mutableFloatStateOf(0f) }
    LaunchedEffect(Unit) {
        val start = SystemClock.uptimeMillis()
        while (true) {
            delay(LAMP_STEP_MS)
            phase.floatValue = ((SystemClock.uptimeMillis() - start) % LAMP_PERIOD_MS) / LAMP_PERIOD_MS.toFloat()
        }
    }
    Canvas(Modifier.size(16.dp)) {
        val level = 0.45f + 0.55f * (0.5f + 0.5f * cos(2 * PI * phase.floatValue).toFloat())
        val radius = size.minDimension / 2
        drawCircle(Palette.Accent.copy(alpha = 0.3f * level), radius)
        drawCircle(Palette.Accent.copy(alpha = level), radius * 0.56f)
    }
}

/** 診断の重ね表示(等幅、角の丸い薄い札)。 */
@Composable
private fun DiagnosticsTag(line: String, modifier: Modifier) {
    Text(
        line, color = Palette.Text, fontSize = 12.sp, fontFamily = FontFamily.Monospace,
        modifier = modifier.background(Palette.Glass, MaterialTheme.shapes.small).padding(horizontal = 10.dp, vertical = 6.dp),
    )
}

/**
 * 下の操作: 真ん中に止める(いつも出す。位置も動かさない)、左に大きさとフレームレートの札、右にカメラの切り替えとライト。
 * 左右は [shown] が偽のとき消える。[onUse] は押すたびに呼び、消えるまでの時間を数え直させる。
 */
@Composable
private fun CastControls(ui: UiState, connector: Connector, shown: Boolean, onUse: () -> Unit, modifier: Modifier) {
    Row(
        modifier.fillMaxWidth().padding(horizontal = 24.dp, vertical = 20.dp),
        verticalAlignment = Alignment.Bottom,
    ) {
        Box(Modifier.weight(1f), contentAlignment = Alignment.BottomEnd) {
            Fade(shown) { Choosers(ui, connector, onUse) }
        }
        Spacer(Modifier.width(16.dp))
        StopButton { connector.cancel() }
        Spacer(Modifier.width(16.dp))
        Box(Modifier.weight(1f), contentAlignment = Alignment.BottomStart) {
            if (ui.cameraCount > 1 || ui.hasFlash) Fade(shown) { CameraButtons(ui, connector, onUse) }
        }
    }
}

@Composable
private fun Fade(visible: Boolean, content: @Composable () -> Unit) {
    AnimatedVisibility(visible, enter = fadeIn(tween(180)), exit = fadeOut(tween(220))) { content() }
}

/** 浮かぶ札の入れ物(半透明の地と細い縁)。 */
@Composable
private fun GlassPanel(content: @Composable () -> Unit) {
    val shape = RoundedCornerShape(24.dp)
    Box(Modifier.background(Palette.Glass, shape).border(1.dp, Palette.GlassEdge, shape).padding(horizontal = 16.dp, vertical = 12.dp)) {
        content()
    }
}

/** 止める: Danger の大きな丸(四角の記号)と、下に文字。 */
@Composable
private fun StopButton(onClick: () -> Unit) {
    val label = stringResource(R.string.btn_stop)
    val shape = RoundedCornerShape(28.dp)
    Column(
        // 押したときの波紋は角丸の内側だけ(clip を clickable より前に)
        Modifier.clip(shape).background(Palette.Glass, shape).border(1.dp, Palette.GlassEdge, shape)
            .clickable(onClickLabel = label, role = Role.Button, onClick = onClick)
            .padding(horizontal = 20.dp, vertical = 10.dp),
        horizontalAlignment = Alignment.CenterHorizontally,
        verticalArrangement = Arrangement.spacedBy(6.dp),
    ) {
        Box(
            Modifier.size(64.dp).background(Palette.Danger, CircleShape).border(3.dp, Palette.Text.copy(alpha = 0.85f), CircleShape),
            contentAlignment = Alignment.Center,
        ) {
            Icon(Glyph.Stop, contentDescription = null, tint = Palette.Text, modifier = Modifier.size(30.dp))
        }
        Text(label, style = MaterialTheme.typography.labelLarge, color = Palette.Text)
    }
}

/** カメラの切り替え(2 つ以上あるとき)とライト(あるとき。点いている間は塗りの丸と塗りの記号)。 */
@Composable
private fun CameraButtons(ui: UiState, connector: Connector, onUse: () -> Unit) {
    GlassPanel {
        Row(horizontalArrangement = Arrangement.spacedBy(16.dp)) {
            if (ui.cameraCount > 1) {
                RoundButton(Glyph.SwitchCamera, stringResource(R.string.btn_switch_camera), on = false, Modifier.clickable(role = Role.Button) {
                    onUse()
                    connector.switchCamera()
                })
            }
            if (ui.hasFlash) {
                RoundButton(
                    if (ui.torch) Glyph.LightOn else Glyph.Light, stringResource(R.string.btn_light), on = ui.torch,
                    Modifier.toggleable(value = ui.torch, role = Role.Switch) {
                        onUse()
                        connector.setTorch(it)
                    },
                )
            }
        }
    }
}

@Composable
private fun RoundButton(icon: ImageVector, label: String, on: Boolean, modifier: Modifier) {
    Column(
        // [modifier] は押す受け(clickable / toggleable)。波紋を角丸に収めるため、その前で clip する
        Modifier.clip(RoundedCornerShape(16.dp)).then(modifier).widthIn(min = 72.dp).padding(4.dp),
        horizontalAlignment = Alignment.CenterHorizontally,
        verticalArrangement = Arrangement.spacedBy(6.dp),
    ) {
        Box(
            Modifier.size(52.dp)
                .background(if (on) Palette.Accent else Palette.SurfaceAlt, CircleShape)
                .border(1.dp, if (on) Palette.AccentHover else Palette.Border, CircleShape),
            contentAlignment = Alignment.Center,
        ) {
            Icon(icon, contentDescription = null, tint = if (on) Palette.OnAccent else Palette.Text, modifier = Modifier.size(26.dp))
        }
        Text(label, style = MaterialTheme.typography.labelMedium, color = Palette.Text, maxLines = 1)
    }
}

/**
 * 大きさとフレームレートの札。選べる物を並べ、選んでいる物は塗りと印(点)で示す(下から出る一覧の窓は作らない。
 * 隠したシステムバーが出てしまうので)。呼ぶのは今までと同じ setSize / setFps。
 */
@Composable
private fun Choosers(ui: UiState, connector: Connector, onUse: () -> Unit) {
    GlassPanel {
        Row(horizontalArrangement = Arrangement.spacedBy(20.dp)) {
            if (ui.sizes.isNotEmpty()) {
                ChipGroup(stringResource(R.string.label_size)) {
                    ui.sizes.forEach { s ->
                        Chip("${s.height}p", selected = s == ui.size) {
                            onUse()
                            connector.setSize(s)
                        }
                    }
                }
                Box(Modifier.width(1.dp).height(72.dp).background(Palette.Border).align(Alignment.Bottom))
            }
            ChipGroup(stringResource(R.string.label_fps)) {
                FPS_CHOICES.forEach { f ->
                    Chip(f.toString(), selected = f == ui.fps) {
                        onUse()
                        connector.setFps(f)
                    }
                }
            }
        }
    }
}

/** 選べるフレームレート(D-3: 15 と 30)。 */
private val FPS_CHOICES = listOf(15, 30)

@Composable
private fun ChipGroup(caption: String, chips: @Composable () -> Unit) {
    Column(verticalArrangement = Arrangement.spacedBy(6.dp)) {
        Text(caption, style = MaterialTheme.typography.labelMedium, color = Palette.TextMuted, modifier = Modifier.padding(start = 4.dp))
        Row(horizontalArrangement = Arrangement.spacedBy(6.dp)) { chips() }
    }
}

/** 小さな札。押せる高さは 48dp、見える形は 40dp。選んでいる物は Accent の塗りと左の点(色だけに頼らない)。 */
@Composable
private fun Chip(label: String, selected: Boolean, onClick: () -> Unit) {
    val shape = RoundedCornerShape(20.dp)
    Box(
        Modifier.heightIn(min = 48.dp).clip(RoundedCornerShape(24.dp)).selectable(selected = selected, role = Role.RadioButton, onClick = onClick),
        contentAlignment = Alignment.Center,
    ) {
        Row(
            Modifier.height(40.dp)
                .background(if (selected) Palette.Accent else Color.Transparent, shape)
                .border(1.dp, if (selected) Palette.Accent else Palette.TextMuted.copy(alpha = 0.55f), shape)
                .padding(horizontal = 14.dp),
            verticalAlignment = Alignment.CenterVertically,
        ) {
            if (selected) {
                Box(Modifier.size(6.dp).background(Palette.OnAccent, CircleShape))
                Spacer(Modifier.width(8.dp))
            }
            Text(
                label, fontFamily = FontFamily.Monospace, fontSize = 15.sp, fontWeight = FontWeight.SemiBold,
                color = if (selected) Palette.OnAccent else Palette.Text,
            )
        }
    }
}

/** カメラが止まっているとき: 幕の上に、記号つきの理由と「止める」「映す」。 */
@Composable
private fun StoppedCard(message: String, connector: Connector) {
    Box(
        Modifier.fillMaxSize().background(Palette.Veil).pointerInput(Unit) { detectTapGestures { } },
        contentAlignment = Alignment.Center,
    ) {
        Column(Modifier.widthIn(max = 560.dp).padding(32.dp)) {
            Panel {
                Column(Modifier.padding(28.dp), verticalArrangement = Arrangement.spacedBy(24.dp)) {
                    Row(verticalAlignment = Alignment.CenterVertically) {
                        ToneBadge(Tone.PROBLEM, Glyph.CameraOff)
                        Spacer(Modifier.width(20.dp))
                        Text(message, style = MaterialTheme.typography.bodyLarge, color = Palette.Text, modifier = Modifier.weight(1f))
                    }
                    Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(16.dp)) {
                        SecondaryButton(stringResource(R.string.btn_stop), Modifier.weight(1f), color = Palette.Danger, icon = Glyph.Stop) { connector.cancel() }
                        PrimaryButton(stringResource(R.string.btn_cast), Modifier.weight(1f), icon = Glyph.Camera) { connector.restartCamera() }
                    }
                }
            }
        }
    }
}
