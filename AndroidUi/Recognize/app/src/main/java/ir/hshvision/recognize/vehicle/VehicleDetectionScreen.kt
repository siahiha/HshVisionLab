package ir.hshvision.recognize.vehicle

import androidx.activity.compose.BackHandler
import androidx.camera.core.ImageProxy
import androidx.compose.foundation.Canvas
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.geometry.Size
import androidx.compose.ui.graphics.drawscope.Stroke
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalInspectionMode
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextDirection
import androidx.compose.ui.tooling.preview.Preview
import androidx.compose.ui.unit.LayoutDirection
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.compose.ui.platform.LocalLayoutDirection
import ir.hshvision.recognize.R
import ir.hshvision.recognize.camera.CameraLens
import ir.hshvision.recognize.camera.CameraPreview
import ir.hshvision.recognize.camera.CameraPreviewState
import ir.hshvision.recognize.detection.DetectionSnapshot
import ir.hshvision.recognize.detection.plates.IranianPlate
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.LifecycleEventObserver
import androidx.lifecycle.compose.LocalLifecycleOwner
import kotlinx.coroutines.delay
import kotlinx.coroutines.isActive
import kotlin.coroutines.coroutineContext
import java.text.NumberFormat
import java.util.Locale
import java.util.concurrent.atomic.AtomicReference

private val VehicleInk = Color(0xFF163B38)
private val VehiclePaper = Color(0xFFF6F8F4)
private val VehicleMuted = Color(0xFF75817B)

@Composable
fun VehicleDetectionScreen(
    onBack: () -> Unit,
) {
    val context = LocalContext.current
    val store = remember(context) { VehicleDetectionSettingsStore(context) }
    var settings by remember(store) { mutableStateOf(store.read()) }
    var settingsOpen by rememberSaveable { mutableStateOf(false) }
    var lens by rememberSaveable { mutableStateOf(CameraLens.Back) }
    var retry by remember { mutableIntStateOf(0) }
    val owner = LocalLifecycleOwner.current
    val activeRuntime = remember(owner) { AtomicReference<VehicleDetectionRuntime?>(null) }
    var resumeEpoch by remember(owner) { mutableIntStateOf(0) }
    var started by remember(owner) { mutableStateOf(owner.lifecycle.currentState.isAtLeast(Lifecycle.State.STARTED)) }
    DisposableEffect(owner) {
        val observer = LifecycleEventObserver { _, event ->
            if (event == Lifecycle.Event.ON_START) started = true
            if (event == Lifecycle.Event.ON_STOP || event == Lifecycle.Event.ON_DESTROY) {
                started = false
                activeRuntime.getAndSet(null)?.close()
                resumeEpoch++
            }
        }
        owner.lifecycle.addObserver(observer)
        onDispose { owner.lifecycle.removeObserver(observer) }
    }
    val runtime = remember(context, settings, lens, retry, started, resumeEpoch) {
        if (started) VehicleDetectionRuntime(context, settings) else null
    }
    SideEffect { activeRuntime.set(runtime) }
    DisposableEffect(runtime) { onDispose { activeRuntime.compareAndSet(runtime, null); runtime?.close() } }
    var runtimeState by remember(runtime) { mutableStateOf(VehicleRuntimeState(VehicleEngineState.WaitingForCamera)) }
    var cameraState by remember(lens) { mutableStateOf(CameraPreviewState.Starting) }
    LaunchedEffect(runtime) {
        if (runtime == null) runtimeState = VehicleRuntimeState(VehicleEngineState.Paused)
        else while (coroutineContext.isActive) {
            runtimeState = runtime.latest()
            delay(100)
        }
    }
    val frameConsumer: ((ImageProxy) -> Unit)? = remember(runtime) { runtime?.let { current -> { image -> current.onFrame(image) } } }
    val visible = if (runtimeState.engine != VehicleEngineState.Failed && cameraState != CameraPreviewState.Streaming)
        VehicleRuntimeState(VehicleEngineState.WaitingForCamera) else runtimeState
    BackHandler(enabled = !settingsOpen, onBack = onBack)

    VehicleDetectionContent(VehicleDetails.from(visible.snapshot), settings, onBack, { settingsOpen = true },
        onFrame = if (runtimeState.engine == VehicleEngineState.Failed) null else frameConsumer,
        lens = lens, onLensChanged = { lens = it }, snapshot = visible.snapshot, engine = visible.engine,
        onRetry = { retry++ }, onCameraState = { cameraState = it })
    if (settingsOpen) {
        VehicleSettingsDialog(settings, onDismiss = { settingsOpen = false }, onSave = { updated ->
            store.save(updated)
            settings = updated
            settingsOpen = false
        })
    }
}

@Composable
internal fun VehicleDetectionContent(
    details: VehicleDetails,
    settings: VehicleDetectionSettings,
    onBack: () -> Unit,
    onSettings: () -> Unit,
    onFrame: ((ImageProxy) -> Unit)? = null,
    lens: CameraLens = CameraLens.Back,
    onLensChanged: (CameraLens) -> Unit = {},
    snapshot: DetectionSnapshot? = null,
    engine: VehicleEngineState = VehicleEngineState.WaitingForCamera,
    onRetry: () -> Unit = {},
    onCameraState: (CameraPreviewState) -> Unit = {},
) {
    Column(Modifier.fillMaxSize().background(VehiclePaper).statusBarsPadding().navigationBarsPadding()) {
        Row(Modifier.fillMaxWidth().heightIn(min = 60.dp).padding(horizontal = 8.dp), verticalAlignment = Alignment.CenterVertically) {
            IconButton(onClick = onBack) {
                Icon(painterResource(R.drawable.ic_back), stringResource(R.string.camera_back), tint = VehicleInk)
            }
            Text(stringResource(R.string.vehicle_detection_title), Modifier.weight(1f), color = VehicleInk, fontSize = 21.sp, fontWeight = FontWeight.Bold)
            IconButton(onClick = onSettings) {
                Icon(painterResource(R.drawable.ic_settings), stringResource(R.string.vehicle_settings_title), tint = VehicleInk)
            }
        }
        // Independent, equal-height regions; only the details region scrolls.
        Box(Modifier.fillMaxWidth().weight(1f).background(Color.Black)) {
            if (LocalInspectionMode.current) {
                Box(Modifier.fillMaxSize(), contentAlignment = Alignment.Center) {
                    Icon(painterResource(R.drawable.ic_camera), null, Modifier.size(44.dp), tint = Color(0xFFBFF3D4))
                }
            } else {
                CameraPreview(Modifier.fillMaxSize(), lens = lens, onFrame = onFrame, onStateChanged = onCameraState)
            }
            if (snapshot != null) {
                Canvas(Modifier.fillMaxSize()) {
                    if (size.width > 0 && size.height > 0) {
                        snapshot.detections.forEach { detection ->
                            val box = VehiclePreviewGeometry.map(detection.bounds, snapshot.frame.width, snapshot.frame.height,
                                size.width, size.height, lens == CameraLens.Front)
                            drawRect(Color(0xFFBFF3D4), Offset(box.left, box.top), Size(box.right - box.left, box.bottom - box.top),
                                style = Stroke(2.5.dp.toPx()))
                            detection.supplements["plate"]?.bounds?.let { plateBounds ->
                                val plateBox = VehiclePreviewGeometry.map(plateBounds, snapshot.frame.width, snapshot.frame.height,
                                    size.width, size.height, lens == CameraLens.Front)
                                drawRect(Color(0xFFFFD978), Offset(plateBox.left, plateBox.top),
                                    Size(plateBox.right - plateBox.left, plateBox.bottom - plateBox.top), style = Stroke(2.dp.toPx()))
                            }
                        }
                    }
                }
            }
            Row(Modifier.align(Alignment.TopEnd).padding(10.dp).background(Color.Black.copy(alpha = .65f), RoundedCornerShape(14.dp)),
                verticalAlignment = Alignment.CenterVertically) {
                Text(stringResource(if (lens == CameraLens.Back) R.string.camera_rear else R.string.camera_front),
                    Modifier.padding(start = 12.dp), color = Color.White, fontSize = 12.sp)
                IconButton(onClick = { onLensChanged(if (lens == CameraLens.Back) CameraLens.Front else CameraLens.Back) }) {
                    Icon(painterResource(R.drawable.ic_camera_switch), stringResource(R.string.camera_switch), tint = Color.White)
                }
            }
        }
        VehicleDetailsPanel(details, settings, Modifier.fillMaxWidth().weight(1f), engine, onRetry)
    }
}

@Composable
private fun VehicleDetailsPanel(details: VehicleDetails, settings: VehicleDetectionSettings, modifier: Modifier,
    engine: VehicleEngineState, onRetry: () -> Unit) {
    val empty = stringResource(R.string.vehicle_no_value)
    Column(modifier.padding(horizontal = 20.dp).verticalScroll(rememberScrollState()).padding(top = 18.dp, bottom = 20.dp),
        verticalArrangement = Arrangement.spacedBy(14.dp)) {
        Row(Modifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically) {
            Text(stringResource(R.string.vehicle_details_title), Modifier.weight(1f), color = VehicleInk, fontSize = 20.sp, fontWeight = FontWeight.Bold)
            Text(if (details.vehicleCount > 0) stringResource(R.string.vehicle_count, persianNumber(details.vehicleCount))
                else stringResource(when (engine) {
                    VehicleEngineState.WaitingForCamera -> R.string.vehicle_waiting_image
                    VehicleEngineState.Starting -> R.string.vehicle_engine_starting
                    VehicleEngineState.Running -> R.string.vehicle_engine_running
                    VehicleEngineState.Failed -> R.string.vehicle_engine_failed
                    VehicleEngineState.Paused -> R.string.camera_paused
                }),
                color = VehicleMuted, fontSize = 12.sp)
        }
        if (engine == VehicleEngineState.Failed) {
            TextButton(onClick = onRetry, modifier = Modifier.align(Alignment.End)) { Text(stringResource(R.string.camera_retry)) }
        }
        Surface(color = Color.White, shape = RoundedCornerShape(18.dp), modifier = Modifier.fillMaxWidth()) {
            Row(Modifier.padding(horizontal = 16.dp, vertical = 14.dp), verticalAlignment = Alignment.CenterVertically) {
                Text(stringResource(R.string.plate_feature), Modifier.weight(1f), color = VehicleMuted, fontSize = 14.sp)
                val plate = if (settings.plateEnabled) details.plate?.let { IranianPlate.parse(it) } else null
                if (plate != null) PlateNumber(plate)
                else Text(if (settings.plateEnabled) empty else stringResource(R.string.vehicle_feature_off),
                    color = VehicleInk, fontSize = 23.sp, fontWeight = FontWeight.Bold)
            }
        }
        Row(Modifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically) {
            Text(stringResource(R.string.plate_issuing_place), Modifier.weight(1f), color = VehicleMuted, fontSize = 13.sp)
            Text(if (!settings.plateEnabled) stringResource(R.string.vehicle_feature_off) else details.issuingPlace
                ?: if (details.plate != null) stringResource(R.string.plate_place_unknown) else empty,
                color = VehicleInk, fontSize = 15.sp, fontWeight = FontWeight.SemiBold)
        }
        Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(12.dp)) {
            DetailCell(stringResource(R.string.vehicle_type_label), details.type?.let { stringResource(when (it) {
                VehicleType.Car -> R.string.vehicle_type_car
                VehicleType.Bus -> R.string.vehicle_type_bus
                VehicleType.Truck -> R.string.vehicle_type_truck
            }) } ?: empty, Modifier.weight(1f))
            DetailCell(stringResource(R.string.color_feature), if (!settings.colorEnabled) stringResource(R.string.vehicle_feature_off)
                else details.color?.let { colorName(it) } ?: empty, Modifier.weight(1f))
        }
        Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(12.dp)) {
            DetailCell(stringResource(R.string.brand_feature), empty, Modifier.weight(1f))
            DetailCell(stringResource(R.string.model_feature), empty, Modifier.weight(1f))
        }
        HorizontalDivider(color = Color(0xFFE2E9E1))
        Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.SpaceBetween) {
            Text(stringResource(R.string.vehicle_confidence_label), color = VehicleMuted, fontSize = 13.sp)
            Text(details.confidence?.let { persianNumber(kotlin.math.round(it * 100).toInt()) + "٪" } ?: empty,
                color = VehicleInk, fontSize = 14.sp, fontWeight = FontWeight.SemiBold)
        }
    }
}

@Composable
private fun PlateNumber(plate: IranianPlate) {
    CompositionLocalProvider(LocalLayoutDirection provides LayoutDirection.Ltr) {
        Row(horizontalArrangement = Arrangement.spacedBy(7.dp), verticalAlignment = Alignment.CenterVertically) {
            for ((index, part) in listOf(plate.prefix, plate.letter, plate.serial, plate.regionCode).withIndex()) {
                if (index == 3) VerticalDivider(Modifier.height(26.dp), color = VehicleMuted)
                val value = if (index == 1) part else persianNumber(part.toInt()).padStart(part.length, '۰')
                Text(value, color = VehicleInk, fontSize = 22.sp, fontWeight = FontWeight.Bold,
                    style = MaterialTheme.typography.titleLarge.copy(textDirection = TextDirection.Ltr))
            }
        }
    }
}

@Composable
private fun DetailCell(title: String, value: String, modifier: Modifier) {
    Column(modifier.padding(vertical = 4.dp), verticalArrangement = Arrangement.spacedBy(5.dp)) {
        Text(title, color = VehicleMuted, fontSize = 12.sp)
        Text(value, color = VehicleInk, fontSize = 17.sp, fontWeight = FontWeight.SemiBold)
    }
}

@Composable
private fun colorName(color: VehicleColor): String = stringResource(when (color) {
    VehicleColor.White -> R.string.vehicle_color_white
    VehicleColor.SilverGray -> R.string.vehicle_color_silver
    VehicleColor.Yellow -> R.string.vehicle_color_yellow
    VehicleColor.Red -> R.string.vehicle_color_red
    VehicleColor.Green -> R.string.vehicle_color_green
    VehicleColor.Blue -> R.string.vehicle_color_blue
    VehicleColor.Black -> R.string.vehicle_color_black
    VehicleColor.Orange -> R.string.vehicle_color_orange
    VehicleColor.Gold -> R.string.vehicle_color_gold
    VehicleColor.Brown -> R.string.vehicle_color_brown
})

internal fun persianNumber(number: Int): String = NumberFormat.getIntegerInstance(Locale.forLanguageTag("fa")).format(number)

@Preview(name = "Vehicle portrait", locale = "fa", widthDp = 393, heightDp = 851, showBackground = true)
@Preview(name = "Vehicle compact landscape", locale = "fa", widthDp = 740, heightDp = 360, showBackground = true)
@Composable
private fun VehicleScreenPreview() {
    MaterialTheme {
        CompositionLocalProvider(LocalLayoutDirection provides LayoutDirection.Rtl) {
            VehicleDetectionContent(VehicleDetails(), VehicleDetectionSettings(), {}, {})
        }
    }
}
