package ir.hshvision.recognize.camera

import android.Manifest
import android.app.Activity
import android.content.Context
import android.content.ContextWrapper
import android.content.Intent
import android.content.pm.PackageManager
import android.net.Uri
import android.provider.Settings
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.camera.core.ImageProxy
import androidx.camera.view.PreviewView
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.padding
import androidx.compose.material3.Button
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberUpdatedState
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.unit.dp
import androidx.compose.ui.viewinterop.AndroidView
import androidx.core.content.ContextCompat
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.LifecycleEventObserver
import androidx.lifecycle.compose.LocalLifecycleOwner
import ir.hshvision.recognize.R

enum class CameraLens { Back, Front }

enum class CameraPreviewState {
    PermissionRequired, Starting, Streaming, Paused, Unavailable, Failed, FrameFailed,
}

/**
 * Shared local-camera preview with runtime permission and lifecycle ownership.
 *
 * [onFrame] receives the original YUV_420_888 [ImageProxy] on one worker thread. The frame,
 * its planes and their buffers are borrowed only until the callback returns. Never close
 * or retain them; this component closes every image in finally. Use imageInfo.rotationDegrees,
 * cropRect and each plane's rowStride/pixelStride; front preview mirroring isn't applied to raw pixels.
 * Leave [onFrame] null for hardware preview without CPU frame delivery.
 * [onStateChanged] runs on the main thread. Replacing a non-null frame callback doesn't reopen
 * the camera; enabling or disabling frame delivery rebuilds the owned use cases.
 */
@Composable
fun CameraPreview(
    modifier: Modifier = Modifier,
    lens: CameraLens = CameraLens.Back,
    onFrame: ((ImageProxy) -> Unit)? = null,
    onStateChanged: (CameraPreviewState) -> Unit = {},
) {
    val context = LocalContext.current
    val owner = LocalLifecycleOwner.current
    var permissionGranted by remember(context) { mutableStateOf(context.hasCameraPermission()) }
    var permissionRequested by rememberSaveable { mutableStateOf(false) }
    var retry by remember { mutableIntStateOf(0) }
    var state by remember(lens, retry) { mutableStateOf(CameraPreviewState.Starting) }
    val currentStateCallback by rememberUpdatedState(onStateChanged)
    val permissionLauncher = rememberLauncherForActivityResult(ActivityResultContracts.RequestPermission()) { granted ->
        permissionRequested = true
        permissionGranted = granted
    }

    DisposableEffect(owner, context) {
        val observer = LifecycleEventObserver { _, event ->
            if (event == Lifecycle.Event.ON_RESUME) permissionGranted = context.hasCameraPermission()
        }
        owner.lifecycle.addObserver(observer)
        onDispose { owner.lifecycle.removeObserver(observer) }
    }

    val visibleState = if (permissionGranted) state else CameraPreviewState.PermissionRequired
    LaunchedEffect(visibleState) { currentStateCallback(visibleState) }
    val previewDescription = stringResource(R.string.camera_preview)

    Box(modifier.background(Color.Black), contentAlignment = Alignment.Center) {
        if (permissionGranted) {
            CameraSurface(
                lens = lens,
                retry = retry,
                onFrame = onFrame,
                onState = { next ->
                    if (next == CameraPreviewState.PermissionRequired) permissionGranted = false
                    state = next
                },
                modifier = Modifier.fillMaxSize().semantics { contentDescription = previewDescription },
            )
        }

        if (visibleState != CameraPreviewState.Streaming) {
            Column(
                Modifier.fillMaxSize().background(Color.Black.copy(alpha = .7f)).padding(24.dp),
                horizontalAlignment = Alignment.CenterHorizontally,
                verticalArrangement = Arrangement.spacedBy(16.dp, Alignment.CenterVertically),
            ) {
                if (visibleState == CameraPreviewState.Starting) {
                    CircularProgressIndicator(color = Color(0xFFBFF3D4))
                }
                Text(
                    stringResource(when (visibleState) {
                        CameraPreviewState.PermissionRequired -> R.string.camera_permission_required
                        CameraPreviewState.Starting -> R.string.camera_starting
                        CameraPreviewState.Paused -> R.string.camera_paused
                        CameraPreviewState.Unavailable -> R.string.camera_unavailable
                        CameraPreviewState.FrameFailed -> R.string.camera_frame_failed
                        else -> R.string.camera_failed
                    }),
                    color = Color.White,
                    textAlign = TextAlign.Center,
                )
                if (visibleState == CameraPreviewState.PermissionRequired) {
                    val openSettings = permissionRequested && context.findActivity()
                        ?.shouldShowRequestPermissionRationale(Manifest.permission.CAMERA) == false
                    Button(onClick = {
                        if (openSettings) {
                            context.startActivity(Intent(Settings.ACTION_APPLICATION_DETAILS_SETTINGS)
                                .setData(Uri.fromParts("package", context.packageName, null))
                                .addFlags(Intent.FLAG_ACTIVITY_NEW_TASK))
                        } else {
                            permissionRequested = true
                            permissionLauncher.launch(Manifest.permission.CAMERA)
                        }
                    }) {
                        Text(stringResource(if (openSettings) R.string.camera_open_settings else R.string.camera_allow))
                    }
                } else if (visibleState != CameraPreviewState.Starting && visibleState != CameraPreviewState.Paused) {
                    Button(onClick = { retry++ }) { Text(stringResource(R.string.camera_retry)) }
                }
            }
        }
    }
}

@Composable
private fun CameraSurface(
    lens: CameraLens,
    retry: Int,
    onFrame: ((ImageProxy) -> Unit)?,
    onState: (CameraPreviewState) -> Unit,
    modifier: Modifier,
) {
    val context = LocalContext.current
    val owner = LocalLifecycleOwner.current
    val currentOnFrame = rememberUpdatedState(onFrame)
    val currentOnState = rememberUpdatedState(onState)
    val currentLens = rememberUpdatedState(lens)
    val view = remember(context) {
        PreviewView(context).apply {
            implementationMode = PreviewView.ImplementationMode.PERFORMANCE
            scaleType = PreviewView.ScaleType.FIT_CENTER
        }
    }
    AndroidView(factory = { view }, modifier = modifier)
    val deliverFrames = onFrame != null
    DisposableEffect(view, owner, lens, retry, deliverFrames) {
        val session = CameraPreviewSession(
            context, owner, view, lens,
            onFrame = if (deliverFrames) { image ->
                if (currentLens.value == lens) currentOnFrame.value?.invoke(image)
            } else null,
            onState = { currentOnState.value(it) },
        )
        session.start()
        onDispose { session.close() }
    }
}

private fun Context.hasCameraPermission() =
    ContextCompat.checkSelfPermission(this, Manifest.permission.CAMERA) == PackageManager.PERMISSION_GRANTED

private tailrec fun Context.findActivity(): Activity? = when (this) {
    is Activity -> this
    is ContextWrapper -> baseContext.findActivity()
    else -> null
}
