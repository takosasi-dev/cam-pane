// 設定(TabSpan の A5 を写した物): PC の一覧(行からアドレスの手入力と解除)、診断の表示、ログの共有、この端末の版。
// 「起動したら自動でつなぐ」は持たない(カメラは「映す」を押したときだけ開く)。
// ログの共有は確認の後に Android の共有の画面へ渡す(FileProvider。渡せるのは logs のフォルダだけ)。
package io.github.takosasidev.campane

import android.content.ActivityNotFoundException
import android.content.ClipData
import android.content.Context
import android.content.Intent
import android.net.Uri
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.safeDrawingPadding
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.OutlinedTextFieldDefaults
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.unit.dp
import androidx.core.content.FileProvider
import io.github.takosasidev.campane.link.PROTOCOL_VERSION
import io.github.takosasidev.campane.link.PcEntry
import java.text.DateFormat
import java.util.Date

@Composable
fun SettingsScreen(ui: UiState, connector: Connector) {
    var openRow by remember { mutableStateOf<String?>(null) }
    var unpairing by remember { mutableStateOf<PcEntry?>(null) }
    var sharing by remember { mutableStateOf(false) }
    val context = LocalContext.current

    Column(
        Modifier.fillMaxSize().background(MaterialTheme.colorScheme.background).safeDrawingPadding()
            .padding(horizontal = 32.dp, vertical = 8.dp),
    ) {
        ScreenHeader(stringResource(R.string.settings_title), R.string.btn_back) { connector.closeSettings() }
        Column(
            Modifier.fillMaxWidth().weight(1f).verticalScroll(rememberScrollState()),
            horizontalAlignment = Alignment.CenterHorizontally,
        ) {
            Column(
                Modifier.widthIn(max = 720.dp).fillMaxWidth().padding(vertical = 24.dp),
                verticalArrangement = Arrangement.spacedBy(24.dp),
            ) {
                Section(stringResource(R.string.settings_pcs)) {
                    if (ui.pcs.isEmpty()) {
                        Text(
                            stringResource(R.string.settings_no_pc), style = MaterialTheme.typography.bodyLarge,
                            color = Palette.TextMuted, modifier = Modifier.padding(24.dp),
                        )
                    }
                    ui.pcs.forEachIndexed { i, pc ->
                        if (i > 0) HorizontalDivider(color = Palette.Border)
                        PcRow(pc, open = openRow == pc.pcInstanceId, connector, onToggle = {
                            openRow = if (openRow == pc.pcInstanceId) null else pc.pcInstanceId
                        }, onUnpair = { unpairing = pc })
                    }
                }
                Section(stringResource(R.string.settings_section_general)) {
                    SettingSwitch(R.string.menu_overlay, ui.showOverlay) { connector.setOverlay(it) }
                }
                Section(stringResource(R.string.settings_section_about)) {
                    ListRow(
                        stringResource(R.string.settings_share_log),
                        stringResource(R.string.settings_share_hint),
                        onClick = { sharing = true },
                    )
                    HorizontalDivider(color = Palette.Border)
                    ListRow(
                        stringResource(R.string.settings_version_title),
                        stringResource(R.string.settings_version, BuildConfig.VERSION_NAME, PROTOCOL_VERSION),
                    )
                }
            }
        }
    }

    unpairing?.let { pc ->
        AlertDialog(
            onDismissRequest = { unpairing = null },
            containerColor = Palette.Surface,
            title = { Text(stringResource(R.string.settings_unpair_title)) },
            text = { Text(stringResource(R.string.settings_unpair_confirm, pc.pcName), style = MaterialTheme.typography.bodyLarge) },
            confirmButton = {
                TextButton(onClick = {
                    connector.unpair(pc.pcInstanceId)
                    unpairing = null
                    openRow = null
                }, modifier = Modifier.heightIn(min = 48.dp)) { Text(stringResource(R.string.settings_unpair), color = Palette.Danger) }
            },
            dismissButton = {
                TextButton(onClick = { unpairing = null }, modifier = Modifier.heightIn(min = 48.dp)) { Text(stringResource(R.string.btn_cancel)) }
            },
        )
    }
    if (sharing) {
        AlertDialog(
            onDismissRequest = { sharing = false },
            containerColor = Palette.Surface,
            title = { Text(stringResource(R.string.settings_share_log)) },
            text = { Text(stringResource(R.string.settings_share_confirm), style = MaterialTheme.typography.bodyLarge) },
            confirmButton = {
                TextButton(onClick = {
                    sharing = false
                    shareLogs(context)
                }, modifier = Modifier.heightIn(min = 48.dp)) { Text(stringResource(R.string.settings_share)) }
            },
            dismissButton = {
                TextButton(onClick = { sharing = false }, modifier = Modifier.heightIn(min = 48.dp)) { Text(stringResource(R.string.btn_cancel)) }
            },
        )
    }
}

/** 文 2 行の行。[onClick] があれば押せる行にする。 */
@Composable
private fun ListRow(title: String, sub: String, onClick: (() -> Unit)? = null) {
    Column(
        Modifier.fillMaxWidth().heightIn(min = 64.dp)
            .then(if (onClick != null) Modifier.clickable(onClick = onClick) else Modifier)
            .padding(horizontal = 24.dp, vertical = 12.dp),
        verticalArrangement = Arrangement.spacedBy(2.dp, Alignment.CenterVertically),
    ) {
        Text(title, style = MaterialTheme.typography.bodyLarge, color = if (onClick != null) Palette.Accent else Palette.Text)
        Text(sub, style = MaterialTheme.typography.bodyMedium, color = Palette.TextMuted)
    }
}

@Composable
private fun PcRow(pc: PcEntry, open: Boolean, connector: Connector, onToggle: () -> Unit, onUnpair: () -> Unit) {
    Column(Modifier.fillMaxWidth().background(if (open) Palette.SurfaceAlt else Palette.Surface)) {
        // 行の頭: 押すと開閉する
        Row(
            Modifier.fillMaxWidth().heightIn(min = 72.dp).clickable(onClick = onToggle).padding(horizontal = 24.dp, vertical = 12.dp),
            verticalAlignment = Alignment.CenterVertically,
        ) {
            PcBadge()
            Spacer(Modifier.width(20.dp))
            Column(Modifier.weight(1f), verticalArrangement = Arrangement.spacedBy(2.dp)) {
                Text(pc.pcName, style = MaterialTheme.typography.titleMedium, color = Palette.Text)
                if (pc.pairedAt > 0) {
                    Text(
                        stringResource(R.string.settings_paired_on, DateFormat.getDateInstance(DateFormat.MEDIUM).format(Date(pc.pairedAt))),
                        style = MaterialTheme.typography.bodyMedium, color = Palette.TextMuted,
                    )
                }
            }
            Spacer(Modifier.width(16.dp))
            Text(
                stringResource(if (open) R.string.menu_close else R.string.settings_pc_edit),
                style = MaterialTheme.typography.labelLarge, color = Palette.Accent,
            )
        }
        if (open) {
            var text by remember(pc.pcInstanceId) { mutableStateOf(pc.manualHost.orEmpty()) }
            var error by remember(pc.pcInstanceId) { mutableStateOf(false) }
            Column(Modifier.padding(start = 24.dp, end = 24.dp, bottom = 16.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
                Row(verticalAlignment = Alignment.Top, horizontalArrangement = Arrangement.spacedBy(16.dp)) {
                    OutlinedTextField(
                        value = text,
                        onValueChange = {
                            text = it
                            error = false
                        },
                        label = { Text(stringResource(R.string.settings_manual_address)) },
                        placeholder = { Text("192.168.1.10") },
                        isError = error,
                        supportingText = if (error) ({ Text(stringResource(R.string.settings_address_invalid)) }) else null,
                        singleLine = true,
                        keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Uri),
                        // 開いた行の地(SurfaceAlt)の上でも欄が見えるよう、地を Bg、枠を TextMuted にする
                        colors = OutlinedTextFieldDefaults.colors(
                            focusedContainerColor = Palette.Bg,
                            unfocusedContainerColor = Palette.Bg,
                            errorContainerColor = Palette.Bg,
                            unfocusedBorderColor = Palette.TextMuted,
                        ),
                        modifier = Modifier.weight(1f),
                    )
                    // 入力欄(56dp)の高さにそろえる
                    PrimaryButton(stringResource(R.string.btn_save), modifier = Modifier.padding(top = 8.dp)) {
                        error = !connector.setManualHost(pc.pcInstanceId, text)
                    }
                }
                SecondaryButton(stringResource(R.string.settings_unpair), color = Palette.Danger, onClick = onUnpair)
            }
        }
    }
}

/** ログのファイルを共有の画面へ渡す(読みの許可を付けて)。渡す先が無ければ何もしない。 */
private fun shareLogs(context: Context) {
    val files = AppLog.files()
    if (files.isEmpty()) return
    val uris = ArrayList<Uri>(files.map { FileProvider.getUriForFile(context, "${context.packageName}.logs", it) })
    val send = Intent(Intent.ACTION_SEND_MULTIPLE).apply {
        type = "text/plain"
        putParcelableArrayListExtra(Intent.EXTRA_STREAM, uris)
        clipData = ClipData.newRawUri(null, uris[0]).also { clip -> uris.drop(1).forEach { clip.addItem(ClipData.Item(it)) } }
        addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION)
    }
    try {
        context.startActivity(Intent.createChooser(send, context.getString(R.string.settings_share_log)))
    } catch (e: ActivityNotFoundException) {
        AppLog.i("no app to share logs")
    }
}
