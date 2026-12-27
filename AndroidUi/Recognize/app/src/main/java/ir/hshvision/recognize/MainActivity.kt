package ir.hshvision.recognize

import android.graphics.Color as AndroidColor
import android.os.Bundle
import androidx.activity.ComponentActivity
import androidx.activity.SystemBarStyle
import androidx.activity.compose.setContent
import androidx.activity.enableEdgeToEdge
import androidx.annotation.StringRes
import androidx.compose.animation.Crossfade
import androidx.compose.animation.core.tween
import androidx.compose.foundation.Canvas
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.FlowRow
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.navigationBarsPadding
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.statusBarsPadding
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.Card
import androidx.compose.material3.CardDefaults
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.material3.lightColorScheme
import androidx.compose.runtime.Composable
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.SideEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.geometry.CornerRadius
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.geometry.Size
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.Path
import androidx.compose.ui.graphics.StrokeCap
import androidx.compose.ui.graphics.drawscope.DrawScope
import androidx.compose.ui.graphics.drawscope.Stroke
import androidx.compose.ui.graphics.drawscope.scale
import androidx.compose.ui.platform.LocalLayoutDirection
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.role
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextDirection
import androidx.compose.ui.unit.LayoutDirection
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import ir.hshvision.recognize.camera.CameraScreen
import ir.hshvision.recognize.vehicle.VehicleDetectionScreen
import kotlinx.coroutines.delay

private val Ink = Color(0xFF163B38)
private val Muted = Color(0xFF75817B)
private val Paper = Color(0xFFF6F8F4)
private val Mint = Color(0xFFBFF3D4)

/** Each category owns its result screen and reuses the shared camera component. */
private enum class DetectorKind(@param:StringRes val title: Int, val features: List<Int>) {
    Vehicle(R.string.vehicle_title, listOf(R.string.plate_feature, R.string.brand_feature, R.string.model_feature, R.string.color_feature)),
    Face(R.string.face_title, listOf(R.string.face_features)),
    Person(R.string.person_title, listOf(R.string.person_feature)),
}

class MainActivity : ComponentActivity() {
    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        enableEdgeToEdge()
        setContent {
            MaterialTheme(
                colorScheme = lightColorScheme(
                    primary = Ink,
                    onPrimary = Color.White,
                    background = Paper,
                    surface = Color.White,
                    onSurface = Ink,
                ),
            ) {
                CompositionLocalProvider(LocalLayoutDirection provides LayoutDirection.Rtl) {
                    RecognizeApp { isSplash ->
                        val style = if (isSplash) {
                            SystemBarStyle.dark(AndroidColor.TRANSPARENT)
                        } else {
                            SystemBarStyle.light(AndroidColor.TRANSPARENT, AndroidColor.TRANSPARENT)
                        }
                        enableEdgeToEdge(statusBarStyle = style, navigationBarStyle = style)
                    }
                }
            }
        }
    }
}

@Composable
private fun RecognizeApp(updateSystemBars: (Boolean) -> Unit) {
    var splashVisible by rememberSaveable { mutableStateOf(true) }
    var selection by rememberSaveable { mutableStateOf<String?>(null) }
    LaunchedEffect(Unit) {
        if (splashVisible) {
            delay(1100)
            splashVisible = false
        }
    }
    SideEffect { updateSystemBars(splashVisible) }

    val selected = DetectorKind.entries.firstOrNull { it.name == selection }
    Crossfade(targetState = splashVisible, animationSpec = tween(350), label = "splash") { splash ->
        when {
            splash -> SplashScreen()
            selected == DetectorKind.Vehicle -> VehicleDetectionScreen(onBack = { selection = null })
            selected != null -> CameraScreen(title = selected.title, onBack = { selection = null })
            else -> HomeScreen { selection = it.name }
        }
    }
}

@Composable
private fun SplashScreen() {
    Box(Modifier.fillMaxSize().background(Ink).statusBarsPadding().navigationBarsPadding()) {
        Column(Modifier.align(Alignment.Center), horizontalAlignment = Alignment.CenterHorizontally) {
            ScannerMark(Modifier.size(88.dp), Mint)
            Spacer(Modifier.height(28.dp))
            Text("Recognize", color = Color.White, fontSize = 36.sp, fontWeight = FontWeight.SemiBold,
                style = MaterialTheme.typography.headlineLarge.copy(textDirection = TextDirection.Ltr))
            Spacer(Modifier.height(14.dp))
            Text(stringResource(R.string.splash_message), color = Mint, fontSize = 16.sp)
        }
    }
}

@Composable
private fun HomeScreen(onSelect: (DetectorKind) -> Unit) {
    Surface(Modifier.fillMaxSize(), color = Paper) {
        Box(contentAlignment = Alignment.TopCenter) {
            Column(
                Modifier.widthIn(max = 600.dp).fillMaxSize().statusBarsPadding()
                    .verticalScroll(rememberScrollState()).padding(horizontal = 24.dp)
                    .navigationBarsPadding().padding(top = 24.dp, bottom = 24.dp),
            ) {
                Row(Modifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically) {
                    Box(Modifier.size(40.dp).clip(RoundedCornerShape(13.dp)).background(Ink), contentAlignment = Alignment.Center) {
                        ScannerMark(Modifier.size(25.dp), Mint)
                    }
                    Spacer(Modifier.width(10.dp))
                    Text("Recognize", fontSize = 21.sp, fontWeight = FontWeight.SemiBold,
                        style = MaterialTheme.typography.titleLarge.copy(textDirection = TextDirection.Ltr))
                }
                Spacer(Modifier.height(32.dp))
                Text(stringResource(R.string.home_title), fontSize = 38.sp, fontWeight = FontWeight.Bold, color = Ink)
                Spacer(Modifier.height(24.dp))

                VehicleCard { onSelect(DetectorKind.Vehicle) }
                Spacer(Modifier.height(16.dp))
                DetectorKind.entries.filter { it != DetectorKind.Vehicle }.forEach { kind ->
                    DetectorCard(kind) { onSelect(kind) }
                    Spacer(Modifier.height(12.dp))
                }
                Spacer(Modifier.height(12.dp))
                Text(stringResource(R.string.version), Modifier.align(Alignment.CenterHorizontally), color = Muted, fontSize = 12.sp)
            }
        }
    }
}

@Composable
private fun VehicleCard(onClick: () -> Unit) {
    Card(
        onClick = onClick,
        modifier = Modifier.fillMaxWidth().semantics { role = Role.Button },
        shape = RoundedCornerShape(28.dp),
        colors = CardDefaults.cardColors(containerColor = Ink),
    ) {
        Column(Modifier.fillMaxWidth().padding(24.dp)) {
            Row(Modifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically) {
                Text(stringResource(R.string.vehicle_title), Modifier.weight(1f), color = Color.White, fontSize = 24.sp, fontWeight = FontWeight.Bold)
                ArrowDisc(light = true)
            }
            Box(Modifier.fillMaxWidth().height(143.dp), contentAlignment = Alignment.Center) {
                VehicleIllustration(Modifier.width(240.dp).height(132.dp))
            }
            FeatureLabels(DetectorKind.Vehicle.features, dark = true)
        }
    }
}

@Composable
private fun FeatureLabels(labels: List<Int>, dark: Boolean) {
    FlowRow(horizontalArrangement = Arrangement.spacedBy(8.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
        labels.forEach { FeatureLabel(it, dark) }
    }
}

@Composable
private fun FeatureLabel(@StringRes label: Int, dark: Boolean) {
    Text(
        stringResource(label),
        fontSize = 12.sp,
        color = if (dark) Mint else Ink,
        modifier = Modifier.clip(RoundedCornerShape(8.dp))
            .background(if (dark) Color(0xFF28504A) else Color(0xFFE6EDE6))
            .padding(horizontal = 11.dp, vertical = 6.dp),
    )
}

@Composable
private fun DetectorCard(kind: DetectorKind, onClick: () -> Unit) {
    Card(
        onClick = onClick,
        modifier = Modifier.fillMaxWidth().semantics { role = Role.Button }
            .border(1.dp, Color(0xFFE4EAE2), RoundedCornerShape(24.dp)),
        shape = RoundedCornerShape(24.dp),
        colors = CardDefaults.cardColors(containerColor = Color.White),
    ) {
        Row(Modifier.fillMaxWidth().padding(18.dp), verticalAlignment = Alignment.CenterVertically) {
            Box(
                Modifier.size(64.dp).clip(RoundedCornerShape(20.dp))
                    .background(if (kind == DetectorKind.Face) Color(0xFFEBE8F4) else Color(0xFFE9EFDF)),
                contentAlignment = Alignment.Center,
            ) {
                DetectorArt(kind, Modifier.size(40.dp), if (kind == DetectorKind.Face) Color(0xFF70608E) else Color(0xFF627746))
            }
            Spacer(Modifier.width(18.dp))
            Text(stringResource(kind.title), Modifier.weight(1f), fontSize = 21.sp, fontWeight = FontWeight.SemiBold)
            ArrowDisc(light = false)
        }
    }
}

@Composable
private fun ArrowDisc(light: Boolean) {
    Box(Modifier.size(36.dp).clip(CircleShape).background(if (light) Mint else Paper), contentAlignment = Alignment.Center) {
        Canvas(Modifier.size(18.dp)) {
            val stroke = 1.8.dp.toPx()
            drawLine(Ink, Offset(size.width * .8f, size.height * .5f), Offset(size.width * .2f, size.height * .5f), stroke, StrokeCap.Round)
            drawLine(Ink, Offset(size.width * .45f, size.height * .25f), Offset(size.width * .2f, size.height * .5f), stroke, StrokeCap.Round)
            drawLine(Ink, Offset(size.width * .45f, size.height * .75f), Offset(size.width * .2f, size.height * .5f), stroke, StrokeCap.Round)
        }
    }
}

@Composable
private fun ScannerMark(modifier: Modifier, color: Color) {
    Canvas(modifier) {
        scale(size.width / 100f, size.height / 100f, pivot = Offset.Zero) {
            scannerCorners(color, 10f, 10f, 90f, 90f, 21f, 5f)
            drawCircle(color, 13f, Offset(50f, 50f))
        }
    }
}

@Composable
private fun DetectorArt(kind: DetectorKind, modifier: Modifier, color: Color) {
    Canvas(modifier) {
        scale(size.width / 100f, size.height / 100f, pivot = Offset.Zero) {
            val stroke = Stroke(width = 4.5f, cap = StrokeCap.Round)
            when (kind) {
                DetectorKind.Face -> {
                    scannerCorners(color, 5f, 5f, 95f, 95f, 15f, 4f)
                    drawRoundRect(color, Offset(27f, 16f), Size(46f, 66f), CornerRadius(24f), style = stroke)
                    drawCircle(color, 2.8f, Offset(40f, 43f))
                    drawCircle(color, 2.8f, Offset(60f, 43f))
                    drawArc(color, 20f, 140f, false, Offset(39f, 51f), Size(22f, 14f), style = stroke)
                }
                DetectorKind.Person -> {
                    drawCircle(color, 11f, Offset(50f, 16f), style = stroke)
                    val body = Path().apply {
                        moveTo(20f, 57f); lineTo(31f, 38f); quadraticTo(50f, 30f, 69f, 38f)
                        lineTo(80f, 57f); moveTo(36f, 41f); lineTo(36f, 65f); lineTo(29f, 91f)
                        moveTo(64f, 41f); lineTo(64f, 65f); lineTo(71f, 91f)
                        moveTo(36f, 64f); lineTo(64f, 64f)
                    }
                    drawPath(body, color, style = stroke)
                }
                DetectorKind.Vehicle -> {
                    drawRoundRect(color, Offset(10f, 36f), Size(80f, 36f), CornerRadius(8f), style = stroke)
                    val roof = Path().apply { moveTo(21f, 36f); lineTo(31f, 17f); lineTo(69f, 17f); lineTo(79f, 36f) }
                    drawPath(roof, color, style = stroke)
                    drawLine(color, Offset(21f, 72f), Offset(21f, 84f), 6f, StrokeCap.Round)
                    drawLine(color, Offset(79f, 72f), Offset(79f, 84f), 6f, StrokeCap.Round)
                    drawLine(color, Offset(20f, 50f), Offset(30f, 50f), 5f, StrokeCap.Round)
                    drawLine(color, Offset(70f, 50f), Offset(80f, 50f), 5f, StrokeCap.Round)
                }
            }
        }
    }
}

@Composable
private fun VehicleIllustration(modifier: Modifier) {
    Canvas(modifier) {
        scale(size.width / 240f, size.height / 132f, pivot = Offset.Zero) {
            drawCircle(Mint.copy(alpha = .04f), 68f, Offset(120f, 66f))
            drawCircle(Mint.copy(alpha = .07f), 49f, Offset(120f, 66f), style = Stroke(1f))
            scannerCorners(Mint.copy(alpha = .45f), 20f, 17f, 220f, 117f, 18f, 1.5f)
            val roof = Path().apply {
                moveTo(65f, 57f); lineTo(78f, 32f); quadraticTo(81f, 28f, 86f, 28f)
                lineTo(154f, 28f); quadraticTo(159f, 28f, 162f, 32f); lineTo(175f, 57f)
            }
            drawPath(roof, Mint, style = Stroke(2.5f, cap = StrokeCap.Round))
            drawRoundRect(Ink, Offset(55f, 53f), Size(130f, 48f), CornerRadius(12f))
            drawRoundRect(Mint, Offset(55f, 53f), Size(130f, 48f), CornerRadius(12f), style = Stroke(2.5f))
            drawLine(Mint, Offset(66f, 101f), Offset(66f, 111f), 7f, StrokeCap.Round)
            drawLine(Mint, Offset(174f, 101f), Offset(174f, 111f), 7f, StrokeCap.Round)
            drawLine(Mint, Offset(68f, 69f), Offset(87f, 73f), 4f, StrokeCap.Round)
            drawLine(Mint, Offset(153f, 73f), Offset(172f, 69f), 4f, StrokeCap.Round)
            drawLine(Mint.copy(alpha = .5f), Offset(98f, 66f), Offset(142f, 66f), 2f, StrokeCap.Round)
            drawRoundRect(Mint, Offset(100f, 82f), Size(40f, 12f), CornerRadius(3f))
            drawLine(Ink, Offset(107f, 88f), Offset(133f, 88f), 2f, StrokeCap.Round)
        }
    }
}

private fun DrawScope.scannerCorners(color: Color, left: Float, top: Float, right: Float, bottom: Float, length: Float, width: Float) {
    val corners = Path().apply {
        moveTo(left, top + length); lineTo(left, top); lineTo(left + length, top)
        moveTo(right - length, top); lineTo(right, top); lineTo(right, top + length)
        moveTo(right, bottom - length); lineTo(right, bottom); lineTo(right - length, bottom)
        moveTo(left + length, bottom); lineTo(left, bottom); lineTo(left, bottom - length)
    }
    drawPath(corners, color, style = Stroke(width, cap = StrokeCap.Round))
}
