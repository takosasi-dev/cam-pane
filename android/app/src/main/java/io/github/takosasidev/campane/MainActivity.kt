// 端末側の画面: ホーム(状態のカード・PC の一覧・空の線画)・ペアリング(6 桁の升)。映すは CastScreen.kt、設定は SettingsScreen.kt。
// 「映す」はカメラの権限を確かめ、無ければ求める(FR-2)。映す画面の間だけ画面を点けたままにし、バーを隠す。onStop でカメラを閉じる(FR-3)。
// 起動画面: マニフェストで起動用のテーマ(地の色+中央のロゴ)を当て、onCreate で普段のテーマに戻す。
package io.github.takosasidev.campane

import android.Manifest
import android.content.pm.PackageManager
import android.os.Build
import android.os.Bundle
import android.view.WindowManager
import androidx.activity.ComponentActivity
import androidx.activity.compose.BackHandler
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.compose.setContent
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.IntrinsicSize
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxHeight
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.safeDrawingPadding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.Button
import androidx.compose.material3.ButtonDefaults
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.Icon
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.vector.ImageVector
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.core.view.WindowCompat
import androidx.core.view.WindowInsetsCompat
import androidx.core.view.WindowInsetsControllerCompat
import io.github.takosasidev.campane.link.PcEntry
import java.text.DateFormat
import java.util.Date

class MainActivity : ComponentActivity() {
    private lateinit var connector: Connector

    override fun onCreate(savedInstanceState: Bundle?) {
        // 起動画面のテーマ(Theme.CamPane.Launch)から普段のテーマへ。窓の地を無地に戻す
        setTheme(R.style.Theme_CamPane)
        super.onCreate(savedInstanceState)
        AppLog.init(this)
        AppLog.i("app ${BuildConfig.VERSION_NAME} on ${Build.MODEL} API ${Build.VERSION.SDK_INT}")
        connector = Connector.get(this)
        setContent {
            CamPaneTheme {
                val ui = connector.ui
                SystemBars(ui.screen == Screen.CAST)
                val askCamera = rememberLauncherForActivityResult(ActivityResultContracts.RequestPermission()) { granted ->
                    if (granted) connector.cast() else connector.permissionDenied()
                }
                val onCast = {
                    if (checkSelfPermission(Manifest.permission.CAMERA) == PackageManager.PERMISSION_GRANTED) {
                        connector.cast()
                    } else {
                        askCamera.launch(Manifest.permission.CAMERA)
                    }
                }
                BackHandler(enabled = ui.screen != Screen.HOME) {
                    when (ui.screen) {
                        Screen.SETTINGS -> connector.closeSettings()
                        Screen.PAIRING -> connector.cancelPairing()
                        else -> connector.cancel()
                    }
                }
                when (ui.screen) {
                    Screen.HOME -> HomeScreen(ui, connector, onCast)
                    Screen.PAIRING -> PairingScreen(ui, connector)
                    Screen.CAST -> CastScreen(ui, connector)
                    Screen.SETTINGS -> SettingsScreen(ui, connector)
                }
            }
        }
    }

    override fun onStop() {
        super.onStop()
        connector.onBackground()
    }

    @Composable
    private fun SystemBars(cast: Boolean) {
        DisposableEffect(cast) {
            val controller = WindowCompat.getInsetsController(window, window.decorView)
            if (cast) {
                window.addFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON)
                controller.systemBarsBehavior = WindowInsetsControllerCompat.BEHAVIOR_SHOW_TRANSIENT_BARS_BY_SWIPE
                controller.hide(WindowInsetsCompat.Type.systemBars())
            } else {
                window.clearFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON)
                controller.show(WindowInsetsCompat.Type.systemBars())
            }
            onDispose { }
        }
    }
}

@Composable
internal fun text(t: UiText): String = stringResource(t.id, *t.args)

/** ホームとペアリングの地: 上に見出しの行、その下を中央寄せの幅 640dp の列にする。 */
@Composable
private fun Page(header: @Composable () -> Unit, body: @Composable () -> Unit) {
    Column(
        Modifier.fillMaxSize().background(MaterialTheme.colorScheme.background).safeDrawingPadding()
            .padding(horizontal = 32.dp, vertical = 8.dp),
    ) {
        header()
        Column(
            Modifier.fillMaxWidth().weight(1f).verticalScroll(rememberScrollState()),
            horizontalAlignment = Alignment.CenterHorizontally,
        ) {
            Column(
                Modifier.widthIn(max = 640.dp).fillMaxWidth().padding(vertical = 24.dp),
                verticalArrangement = Arrangement.spacedBy(16.dp),
            ) { body() }
        }
    }
}

/**
 * 状態のカード: 左の縁に状態の色の帯、記号の丸(ToneBadge)、上の行に「待機中 / 接続中 / 問題あり」([label]。無ければ文だけ)。
 * 色・記号・文の 3 つで伝える。[icon] を渡すと印の記号を差し替える(途中でも点を明滅させない。ほかに動く物がある画面で使う)。
 */
@Composable
private fun StatusCard(tone: Tone, label: String?, detail: String, icon: ImageVector? = null) {
    Panel {
        Row(Modifier.height(IntrinsicSize.Min)) {
            Box(Modifier.width(4.dp).fillMaxHeight().background(toneColor(tone)))
            Row(Modifier.padding(horizontal = 20.dp, vertical = 20.dp), verticalAlignment = Alignment.CenterVertically) {
                ToneBadge(tone, icon)
                Spacer(Modifier.width(20.dp))
                Column(verticalArrangement = Arrangement.spacedBy(4.dp)) {
                    label?.let { Text(it, style = MaterialTheme.typography.titleMedium, color = toneColor(tone)) }
                    Text(
                        detail, style = MaterialTheme.typography.bodyLarge,
                        color = if (label == null && tone == Tone.PROBLEM) Palette.Warning else MaterialTheme.colorScheme.onSurface,
                    )
                }
            }
        }
    }
}

/** 主のボタン(塗り)。高さは 56dp 以上。[icon] があれば文字の前に。 */
@Composable
fun PrimaryButton(label: String, modifier: Modifier = Modifier, icon: ImageVector? = null, onClick: () -> Unit) {
    Button(onClick = onClick, modifier = modifier.heightIn(min = BUTTON_HEIGHT)) {
        ButtonContent(label, icon)
    }
}

/** 二番目のボタン(枠だけ)。[color] は文字と枠の色(既定は本文の色と、補足の色を薄めた枠)。 */
@Composable
fun SecondaryButton(label: String, modifier: Modifier = Modifier, color: Color? = null, icon: ImageVector? = null, onClick: () -> Unit) {
    OutlinedButton(
        onClick = onClick,
        modifier = modifier.heightIn(min = BUTTON_HEIGHT),
        border = BorderStroke(1.dp, color ?: Palette.TextMuted.copy(alpha = 0.55f)),
        // 色つき(止める・解除)は地もうっすら塗って目立たせる
        colors = ButtonDefaults.outlinedButtonColors(
            containerColor = color?.copy(alpha = 0.12f) ?: Color.Transparent,
            contentColor = color ?: Palette.Text,
        ),
    ) {
        ButtonContent(label, icon)
    }
}

@Composable
private fun ButtonContent(label: String, icon: ImageVector?) {
    icon?.let {
        Icon(it, contentDescription = null, modifier = Modifier.size(22.dp))
        Spacer(Modifier.width(10.dp))
    }
    Text(label, style = MaterialTheme.typography.labelLarge)
}

/** ホームとペアリングのボタンは列の幅いっぱい。 */
private val Wide = Modifier.fillMaxWidth()

@Composable
private fun HomeScreen(ui: UiState, connector: Connector, onCast: () -> Unit) {
    val tone = toneOf(ui)
    Page(header = {
        ScreenHeader(stringResource(R.string.app_name), R.string.btn_settings, logo = true, actionIcon = Glyph.Settings) { connector.openSettings() }
    }) {
        if (ui.pcs.isEmpty() && ui.message == null && !ui.busy) {
            EmptyCard()
        } else {
            // カードの見せ方は cardTone(PC 側で止めたのは待機の形に、印は止めるの四角)。ボタンは今までどおり toneOf で決める
            val shown = cardTone(ui)
            val label = when (shown) {
                Tone.BUSY -> R.string.state_connecting
                Tone.PROBLEM -> R.string.state_problem
                else -> R.string.state_idle
            }
            val detail = ui.message?.let { text(it) } ?: stringResource(if (ui.pcs.isEmpty()) R.string.home_no_pc else R.string.home_ready)
            StatusCard(shown, stringResource(label), detail, icon = if (shown != tone) Glyph.Stop else null)
        }
        if (ui.pcs.isNotEmpty()) {
            Caption(stringResource(R.string.settings_pcs), Modifier.padding(top = 8.dp))
            Panel {
                ui.pcs.forEachIndexed { i, pc ->
                    if (i > 0) HorizontalDivider(color = Palette.Border, modifier = Modifier.padding(start = 84.dp))
                    PcSummary(pc)
                }
            }
        }
        Spacer(Modifier.height(8.dp))
        if (ui.pcs.isNotEmpty()) {
            when {
                ui.busy -> SecondaryButton(stringResource(R.string.btn_cancel), Wide) { connector.cancel() }
                // 断られた・切れた後は「もう一度」(押すと「映す」と同じ)
                tone == Tone.PROBLEM -> PrimaryButton(stringResource(R.string.btn_retry), Wide, icon = Glyph.Retry, onClick = onCast)
                else -> PrimaryButton(stringResource(R.string.btn_cast), Wide, icon = Glyph.Camera, onClick = onCast)
            }
            SecondaryButton(stringResource(R.string.btn_add_pc), Wide, icon = Glyph.Add) { connector.startPairing() }
        } else {
            PrimaryButton(stringResource(R.string.btn_add_pc), Wide, icon = Glyph.Add) { connector.startPairing() }
        }
    }
}

/** PC がまだ無いときのホーム: 端末から PC の窓へ映る線画と、1 行の案内。 */
@Composable
private fun EmptyCard() {
    Panel {
        Column(
            Modifier.fillMaxWidth().padding(horizontal = 32.dp, vertical = 28.dp),
            horizontalAlignment = Alignment.CenterHorizontally,
            verticalArrangement = Arrangement.spacedBy(20.dp),
        ) {
            LinkArt(travelling = false)
            Text(
                stringResource(R.string.home_no_pc), style = MaterialTheme.typography.bodyLarge, color = Palette.TextMuted,
                textAlign = TextAlign.Center,
            )
        }
    }
}

/** ホームの PC の行(見るだけ。つなぐ先は Connector が順に試す)。 */
@Composable
private fun PcSummary(pc: PcEntry) {
    Row(Modifier.fillMaxWidth().padding(horizontal = 20.dp, vertical = 16.dp), verticalAlignment = Alignment.CenterVertically) {
        PcBadge()
        Spacer(Modifier.width(20.dp))
        Column(verticalArrangement = Arrangement.spacedBy(4.dp)) {
            Text(pc.pcName, style = MaterialTheme.typography.titleLarge, color = MaterialTheme.colorScheme.onSurface)
            val sub = ArrayList<String>()
            if (pc.pairedAt > 0) sub += stringResource(R.string.settings_paired_on, DateFormat.getDateInstance(DateFormat.MEDIUM).format(Date(pc.pairedAt)))
            pc.lastHost?.let { sub += stringResource(R.string.home_last_address, it) }
            if (sub.isNotEmpty()) Text(sub.joinToString("    "), style = MaterialTheme.typography.bodyMedium, color = Palette.TextMuted)
        }
    }
}

/** PC の印(角の丸い升に画面の記号)。 */
@Composable
fun PcBadge() {
    Box(
        Modifier.size(44.dp).background(Palette.SurfaceAlt, MaterialTheme.shapes.medium).border(1.dp, Palette.Border, MaterialTheme.shapes.medium),
        contentAlignment = Alignment.Center,
    ) {
        Icon(Glyph.Pc, contentDescription = null, tint = Palette.Accent, modifier = Modifier.size(24.dp))
    }
}

@Composable
private fun PairingScreen(ui: UiState, connector: Connector) {
    Page(header = { ScreenHeader(stringResource(R.string.pair_title)) }) {
        val code = ui.pairCode
        when {
            code != null -> CodeCard(code)
            // 探している間: 端末から PC へ点が流れる図
            ui.busy -> Panel {
                Box(Modifier.fillMaxWidth().padding(horizontal = 32.dp, vertical = 28.dp), contentAlignment = Alignment.Center) {
                    LinkArt(travelling = true)
                }
            }
        }
        // 探している間は上の図の点が動くので、印は動かない PC の記号にする(動き続ける物は 1 つまで)
        ui.message?.let { StatusCard(toneOf(ui), null, text(it), icon = if (ui.busy && code == null) Glyph.Pc else null) }
        Spacer(Modifier.height(8.dp))
        // 待っている間は「やめる」、終わった後は「戻る」(どちらもホームへ)
        SecondaryButton(stringResource(if (ui.busy) R.string.btn_cancel else R.string.btn_back), Wide) { connector.cancelPairing() }
    }
}

/** 番号を見比べるカード: 6 桁を 3 桁ずつの升に分け、下に許可を待つ細い動く線。 */
@Composable
private fun CodeCard(code: String) {
    Panel {
        Column(
            Modifier.fillMaxWidth().padding(32.dp),
            horizontalAlignment = Alignment.CenterHorizontally,
            verticalArrangement = Arrangement.spacedBy(24.dp),
        ) {
            Text(stringResource(R.string.pair_compare), style = MaterialTheme.typography.bodyLarge, color = Palette.Text, textAlign = TextAlign.Center)
            // 1 桁ずつ升に入れる(PC の画面と見比べやすく)。真ん中で間を広げて 3 桁ずつ読めるように
            Row(verticalAlignment = Alignment.CenterVertically) {
                code.forEachIndexed { i, digit ->
                    if (i > 0) Spacer(Modifier.width(if (code.length == 6 && i == 3) 28.dp else 10.dp))
                    DigitBox(digit)
                }
            }
            WaitBar()
            Row(verticalAlignment = Alignment.CenterVertically) {
                Icon(Glyph.Pc, contentDescription = null, tint = Palette.TextMuted, modifier = Modifier.size(22.dp))
                Spacer(Modifier.width(10.dp))
                Text(stringResource(R.string.pair_hint), style = MaterialTheme.typography.bodyLarge, color = Palette.TextMuted, textAlign = TextAlign.Center)
            }
        }
    }
}

/** 1 桁の升: 上が少し明るい地、等幅の大きな数字、下に短い青緑の線。 */
@Composable
private fun DigitBox(digit: Char) {
    val shape = MaterialTheme.shapes.medium
    Box(
        Modifier.size(width = 64.dp, height = 88.dp)
            .background(Brush.verticalGradient(listOf(Palette.SurfaceAlt, Palette.Surface)), shape)
            .border(1.dp, Palette.Accent.copy(alpha = 0.45f), shape),
        contentAlignment = Alignment.Center,
    ) {
        Text(digit.toString(), fontSize = 48.sp, fontFamily = FontFamily.Monospace, fontWeight = FontWeight.SemiBold, color = Palette.Accent)
        Box(
            Modifier.align(Alignment.BottomCenter).padding(bottom = 10.dp).size(width = 24.dp, height = 3.dp)
                .background(Palette.Accent.copy(alpha = 0.7f), RoundedCornerShape(2.dp)),
        )
    }
}
