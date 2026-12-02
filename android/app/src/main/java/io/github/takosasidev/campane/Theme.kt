// 端末側の見た目: 「夜の青緑」の固定の暗い配色(D-8。端末の壁紙の色は使わない。TabSpan の Theme.kt を写した物)と文字・角の丸み。
// 色の値は PC 側の Theme.xaml(TabSpan から写す物)と同じ。M3 の部品が読む役(surfaceContainer* など)は全部この表から埋める
// (埋め忘れた役は M3 の紫の既定に落ちるため)。
package io.github.takosasidev.campane

import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Shapes
import androidx.compose.material3.Typography
import androidx.compose.material3.darkColorScheme
import androidx.compose.runtime.Composable
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp

/** 配色の表(PC 側と同じ値)。 */
object Palette {
    val Bg = Color(0xFF0F1720)
    val Surface = Color(0xFF18222E)
    val SurfaceAlt = Color(0xFF1F2B38)
    val Border = Color(0xFF2A3746)
    val Accent = Color(0xFF2EC4B6)
    val AccentHover = Color(0xFF3ED6C8)
    val OnAccent = Color(0xFF06201D)
    val Text = Color(0xFFE6EDF3)
    val TextMuted = Color(0xFF8FA3B5)
    val Warning = Color(0xFFF5A524)
    val Danger = Color(0xFFF0616D)
    /** 状態の「接続中」。 */
    val Connecting = Color(0xFF5B9BF0)

    // 映像の上に重ねる物(ぼかしは API 31 未満で効かないので、平らな半透明の塗りだけ)
    /** 浮かぶ帯・札の地。 */
    val Glass = Bg.copy(alpha = 0.72f)
    /** 浮かぶ物の縁。 */
    val GlassEdge = Text.copy(alpha = 0.16f)
    /** ファインダーの四隅の線と、その下に敷く影(明るい絵の上でも見えるように)。 */
    val FinderLine = Text.copy(alpha = 0.92f)
    val FinderShade = Color.Black.copy(alpha = 0.4f)
    /** 映像が止まっている間の幕。 */
    val Veil = Bg.copy(alpha = 0.85f)
}

private val COLORS = darkColorScheme(
    primary = Palette.Accent,
    onPrimary = Palette.OnAccent,
    primaryContainer = Palette.SurfaceAlt,
    onPrimaryContainer = Palette.AccentHover,
    inversePrimary = Palette.Accent,
    secondary = Palette.Accent,
    onSecondary = Palette.OnAccent,
    secondaryContainer = Palette.SurfaceAlt,
    onSecondaryContainer = Palette.Text,
    tertiary = Palette.Connecting,
    onTertiary = Palette.Bg,
    tertiaryContainer = Palette.SurfaceAlt,
    onTertiaryContainer = Palette.Text,
    background = Palette.Bg,
    onBackground = Palette.Text,
    surface = Palette.Surface,
    onSurface = Palette.Text,
    surfaceVariant = Palette.SurfaceAlt,
    onSurfaceVariant = Palette.TextMuted,
    surfaceTint = Palette.Accent,
    inverseSurface = Palette.Text,
    inverseOnSurface = Palette.Bg,
    error = Palette.Danger,
    onError = Palette.Bg,
    errorContainer = Palette.SurfaceAlt,
    onErrorContainer = Palette.Danger,
    outline = Palette.Border,
    outlineVariant = Palette.Border,
    scrim = Color.Black,
    surfaceBright = Palette.SurfaceAlt,
    surfaceDim = Palette.Bg,
    surfaceContainerLowest = Palette.Bg,
    surfaceContainerLow = Palette.Surface,
    surfaceContainer = Palette.Surface,
    surfaceContainerHigh = Palette.Surface,
    surfaceContainerHighest = Palette.SurfaceAlt,
)

/** 10 インチを横に持って腕の長さで読める大きさ(M3 の既定より本文を 1 段大きく)。 */
private val TYPE = Typography().run {
    copy(
        headlineMedium = headlineMedium.copy(fontWeight = FontWeight.SemiBold),
        titleLarge = titleLarge.copy(fontWeight = FontWeight.SemiBold),
        titleMedium = titleMedium.copy(fontSize = 18.sp, lineHeight = 26.sp, fontWeight = FontWeight.SemiBold),
        titleSmall = titleSmall.copy(fontSize = 14.sp, letterSpacing = 1.sp, fontWeight = FontWeight.SemiBold),
        bodyLarge = bodyLarge.copy(fontSize = 18.sp, lineHeight = 28.sp),
        bodyMedium = bodyMedium.copy(fontSize = 16.sp, lineHeight = 24.sp),
        labelLarge = labelLarge.copy(fontSize = 16.sp, fontWeight = FontWeight.SemiBold),
    )
}

private val SHAPES = Shapes(
    extraSmall = RoundedCornerShape(6.dp),
    small = RoundedCornerShape(8.dp),
    medium = RoundedCornerShape(12.dp),
    large = RoundedCornerShape(16.dp),
    extraLarge = RoundedCornerShape(24.dp),
)

@Composable
fun CamPaneTheme(content: @Composable () -> Unit) {
    MaterialTheme(colorScheme = COLORS, typography = TYPE, shapes = SHAPES, content = content)
}
