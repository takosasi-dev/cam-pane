// 画面どうしで使い回す部品: 見出しの行、状態の点と印、入れ物のカード、スイッチの行。
// 押せる物は高さ 48dp 以上(行は 64dp)、間は 8dp の倍数でそろえる。
package io.github.takosasidev.campane

import androidx.annotation.StringRes
import androidx.compose.animation.core.RepeatMode
import androidx.compose.animation.core.animateFloat
import androidx.compose.animation.core.infiniteRepeatable
import androidx.compose.animation.core.rememberInfiniteTransition
import androidx.compose.animation.core.tween
import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.Image
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.ColumnScope
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.selection.toggleable
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.material3.Icon
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Surface
import androidx.compose.material3.Switch
import androidx.compose.material3.SwitchDefaults
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.alpha
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.vector.ImageVector
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.unit.dp

/** 押せる物の高さ(主のボタン)。 */
val BUTTON_HEIGHT = 56.dp

/** 状態の見せ方。色だけに頼らず、点の形(輪郭か塗りか)と文でも分ける(画面設計書 P1)。 */
enum class Tone { IDLE, BUSY, OK, PROBLEM }

/** 「途中」の文(これ以外の文はすべて、問題か断りの理由)。 */
private val BUSY_TEXTS = setOf(
    R.string.status_connecting, R.string.status_route_usb, R.string.status_route_last,
    R.string.status_route_manual, R.string.status_route_search, R.string.pair_searching,
)

/** 状態は Connector の UiState をそのまま読む(busy でも断りの文を出したままつなぎ直すことがあるので、文で決める)。 */
fun toneOf(ui: UiState): Tone {
    val id = ui.message?.id ?: return if (ui.busy) Tone.BUSY else Tone.IDLE
    return when (id) {
        in BUSY_TEXTS -> Tone.BUSY
        R.string.pair_done -> Tone.OK
        else -> Tone.PROBLEM
    }
}

/**
 * ホームの状態のカードに使う見せ方。PC 側で止めた(Notice(stop))のは利用者の操作の結果なので、問題にせず待機の形で見せる
 * (文はそのまま)。それ以外は [toneOf] と同じ。
 */
fun cardTone(ui: UiState): Tone = if (ui.message?.id == R.string.cast_pc_stopped) Tone.IDLE else toneOf(ui)

fun toneColor(tone: Tone): Color = when (tone) {
    Tone.IDLE -> Palette.TextMuted
    Tone.BUSY -> Palette.Connecting
    Tone.OK -> Palette.Accent
    Tone.PROBLEM -> Palette.Warning
}

/** 状態の点。待機は輪郭だけ、途中は塗りで明滅、成立と問題は塗り。 */
@Composable
fun StateDot(tone: Tone, size: Int = 14) {
    val color = toneColor(tone)
    val pulse = if (tone == Tone.BUSY) {
        val t = rememberInfiniteTransition(label = "dot")
        t.animateFloat(1f, 0.35f, infiniteRepeatable(tween(800), RepeatMode.Reverse), label = "dotAlpha").value
    } else {
        1f
    }
    val m = Modifier.size(size.dp).alpha(pulse)
    if (tone == Tone.IDLE) {
        Box(m.border(2.dp, color, CircleShape))
    } else {
        Box(m.background(color, CircleShape))
    }
}

/**
 * 状態の印: 丸の中に記号(待機はカメラ、成立はチェック、問題は三角)。途中は記号の代わりに明滅する点。
 * 丸の地と縁は状態の色を薄めた物。[icon] で記号を差し替えられる。
 */
@Composable
fun ToneBadge(tone: Tone, icon: ImageVector? = null) {
    val color = toneColor(tone)
    Box(
        Modifier.size(48.dp).background(color.copy(alpha = 0.14f), CircleShape).border(1.5.dp, color.copy(alpha = 0.55f), CircleShape),
        contentAlignment = Alignment.Center,
    ) {
        val glyph = icon ?: when (tone) {
            Tone.IDLE -> Glyph.Camera
            Tone.OK -> Glyph.Check
            Tone.PROBLEM -> Glyph.Warning
            Tone.BUSY -> null
        }
        if (glyph == null) StateDot(tone) else Icon(glyph, contentDescription = null, tint = color, modifier = Modifier.size(24.dp))
    }
}

/** 画面の上の行: (ロゴ)題名と右端の文字のボタン([action] が null なら出さない。[actionIcon] があれば文字の前に)。 */
@Composable
fun ScreenHeader(
    title: String,
    @StringRes action: Int? = null,
    logo: Boolean = false,
    actionIcon: ImageVector? = null,
    onAction: () -> Unit = {},
) {
    Row(Modifier.fillMaxWidth().heightIn(min = 64.dp), verticalAlignment = Alignment.CenterVertically) {
        if (logo) {
            Image(painterResource(R.drawable.splash_logo), contentDescription = null, modifier = Modifier.size(40.dp))
            Spacer(Modifier.width(16.dp))
        }
        Text(
            title, style = MaterialTheme.typography.headlineMedium,
            color = MaterialTheme.colorScheme.onBackground, modifier = Modifier.weight(1f),
        )
        action?.let {
            TextButton(onClick = onAction, modifier = Modifier.heightIn(min = 48.dp)) {
                actionIcon?.let { i ->
                    Icon(i, contentDescription = null, modifier = Modifier.size(20.dp))
                    Spacer(Modifier.width(8.dp))
                }
                Text(stringResource(it), style = MaterialTheme.typography.labelLarge)
            }
        }
    }
}

/** 見出しの小さな文字(Accent、字間を空ける)。 */
@Composable
fun Caption(text: String, modifier: Modifier = Modifier) {
    Text(text, style = MaterialTheme.typography.titleSmall, color = Palette.Accent, modifier = modifier.padding(start = 8.dp))
}

/** 見出しつきの入れ物(設定の節など)。 */
@Composable
fun Section(title: String?, content: @Composable ColumnScope.() -> Unit) {
    Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
        title?.let { Caption(it) }
        Panel(content = content)
    }
}

/** 入れ物: Surface の地に細い枠。 */
@Composable
fun Panel(modifier: Modifier = Modifier, content: @Composable ColumnScope.() -> Unit) {
    Surface(
        modifier = modifier.fillMaxWidth(),
        shape = MaterialTheme.shapes.large,
        color = Palette.Surface,
        border = BorderStroke(1.dp, Palette.Border),
    ) {
        Column(content = content)
    }
}

/** 文言とスイッチの 1 行(A4 と A5)。行のどこを押しても切り替わる。押せないときは行ごと薄くする。 */
@Composable
fun SettingSwitch(
    @StringRes label: Int,
    checked: Boolean,
    enabled: Boolean = true,
    supporting: String? = null,
    onChange: (Boolean) -> Unit,
) {
    Row(
        Modifier
            .fillMaxWidth()
            .heightIn(min = 64.dp)
            .toggleable(value = checked, enabled = enabled, role = Role.Switch, onValueChange = onChange)
            .padding(horizontal = 24.dp, vertical = 8.dp),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        Column(Modifier.weight(1f)) {
            // 薄くするのは項目名だけ(押せない理由の添え書きは読めるまま)
            Text(
                stringResource(label), style = MaterialTheme.typography.bodyLarge,
                color = MaterialTheme.colorScheme.onSurface, modifier = Modifier.alpha(if (enabled) 1f else 0.5f),
            )
            supporting?.let { Text(it, style = MaterialTheme.typography.bodyMedium, color = Palette.TextMuted) }
        }
        Spacer(Modifier.width(16.dp))
        Switch(
            checked = checked,
            onCheckedChange = null, // 行の toggleable が受ける
            enabled = enabled,
            colors = SwitchDefaults.colors(
                checkedThumbColor = Palette.OnAccent,
                checkedTrackColor = Palette.Accent,
                uncheckedThumbColor = Palette.TextMuted,
                uncheckedTrackColor = Palette.SurfaceAlt,
                uncheckedBorderColor = Palette.Border,
            ),
        )
    }
}
