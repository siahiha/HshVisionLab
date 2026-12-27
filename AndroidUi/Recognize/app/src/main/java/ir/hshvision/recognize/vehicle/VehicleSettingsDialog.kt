package ir.hshvision.recognize.vehicle

import androidx.compose.foundation.layout.*
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.foundation.selection.toggleable
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.runtime.saveable.listSaver
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalConfiguration
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.compose.ui.window.Dialog
import androidx.compose.ui.window.DialogProperties
import ir.hshvision.recognize.R
import kotlin.math.roundToInt

private val SettingsSaver = listSaver<VehicleDetectionSettings, Any>(
    save = { listOf(it.minimumConfidence, it.maxFps, it.plateEnabled, it.colorEnabled) },
    restore = { VehicleDetectionSettings((it[0] as Number).toFloat(), (it[1] as Number).toInt(), it[2] as Boolean, it[3] as Boolean) },
)

@Composable
internal fun VehicleSettingsDialog(initial: VehicleDetectionSettings, onDismiss: () -> Unit, onSave: (VehicleDetectionSettings) -> Unit) {
    var draft by rememberSaveable(initial, stateSaver = SettingsSaver) { mutableStateOf(initial) }
    val maximumHeight = LocalConfiguration.current.screenHeightDp.dp * .85f
    Dialog(onDismissRequest = onDismiss, properties = DialogProperties(usePlatformDefaultWidth = false)) {
        Surface(Modifier.padding(horizontal = 20.dp).widthIn(max = 480.dp).fillMaxWidth().heightIn(max = maximumHeight),
            shape = RoundedCornerShape(26.dp)) {
            Column {
                Text(stringResource(R.string.vehicle_settings_title), Modifier.padding(22.dp), fontSize = 21.sp, fontWeight = FontWeight.Bold)
                HorizontalDivider()
                Column(Modifier.weight(1f, fill = false).verticalScroll(rememberScrollState()).padding(22.dp),
                    verticalArrangement = Arrangement.spacedBy(18.dp)) {
                    Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.SpaceBetween) {
                        Text(stringResource(R.string.vehicle_primary_title), fontWeight = FontWeight.SemiBold)
                        Text(stringResource(R.string.vehicle_title))
                    }
                    Column {
                        val confidenceLabel = stringResource(R.string.vehicle_min_confidence)
                        SettingValue(confidenceLabel, persianNumber((draft.minimumConfidence * 100).roundToInt()) + "٪")
                        Slider(value = draft.minimumConfidence * 100, onValueChange = { draft = draft.copy(minimumConfidence = it.roundToInt() / 100f) },
                            valueRange = 10f..95f, steps = 84, modifier = Modifier.semantics { contentDescription = confidenceLabel })
                    }
                    Column {
                        val rateLabel = stringResource(R.string.vehicle_rate_label)
                        SettingValue(rateLabel, persianNumber(draft.maxFps))
                        Slider(value = draft.maxFps.toFloat(), onValueChange = { draft = draft.copy(maxFps = it.roundToInt()) },
                            valueRange = 1f..30f, steps = 28, modifier = Modifier.semantics { contentDescription = rateLabel })
                    }
                    HorizontalDivider()
                    Text(stringResource(R.string.vehicle_supplements_title), fontWeight = FontWeight.SemiBold)
                    SupplementSwitch(stringResource(R.string.plate_feature), draft.plateEnabled) { draft = draft.copy(plateEnabled = it) }
                    SupplementSwitch(stringResource(R.string.color_feature), draft.colorEnabled) { draft = draft.copy(colorEnabled = it) }
                    SettingValue(stringResource(R.string.brand_feature), stringResource(R.string.vehicle_unavailable))
                    SettingValue(stringResource(R.string.model_feature), stringResource(R.string.vehicle_unavailable))
                }
                HorizontalDivider()
                // Footer stays outside the scrolling settings; RTL End places the group at the left.
                Row(Modifier.fillMaxWidth().padding(horizontal = 18.dp, vertical = 12.dp), horizontalArrangement = Arrangement.End,
                    verticalAlignment = Alignment.CenterVertically) {
                    TextButton(onClick = onDismiss) { Text(stringResource(R.string.vehicle_cancel)) }
                    Spacer(Modifier.width(8.dp))
                    Button(onClick = { onSave(draft) }, shape = RoundedCornerShape(12.dp)) { Text(stringResource(R.string.vehicle_save)) }
                }
            }
        }
    }
}

@Composable
private fun SettingValue(label: String, value: String) {
    Row(Modifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(12.dp)) {
        Text(label, Modifier.weight(1f), fontSize = 14.sp)
        Text(value, fontSize = 13.sp)
    }
}

@Composable
private fun SupplementSwitch(label: String, checked: Boolean, onCheckedChange: (Boolean) -> Unit) {
    Row(Modifier.fillMaxWidth().heightIn(min = 48.dp).toggleable(value = checked, role = Role.Switch, onValueChange = onCheckedChange),
        verticalAlignment = Alignment.CenterVertically) {
        Text(label, Modifier.weight(1f))
        Switch(checked = checked, onCheckedChange = null)
    }
}
