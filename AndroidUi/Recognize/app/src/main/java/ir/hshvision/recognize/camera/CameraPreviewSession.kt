package ir.hshvision.recognize.camera

import android.annotation.SuppressLint
import android.content.Context
import android.hardware.display.DisplayManager
import android.os.Handler
import android.os.Looper
import android.util.Size
import android.view.Surface
import androidx.camera.core.Camera
import androidx.camera.core.CameraSelector
import androidx.camera.core.CameraState
import androidx.camera.core.ImageAnalysis
import androidx.camera.core.ImageProxy
import androidx.camera.core.Preview
import androidx.camera.core.UseCase
import androidx.camera.core.resolutionselector.AspectRatioStrategy
import androidx.camera.core.resolutionselector.ResolutionSelector
import androidx.camera.core.resolutionselector.ResolutionStrategy
import androidx.camera.lifecycle.ProcessCameraProvider
import androidx.camera.view.PreviewView
import androidx.core.content.ContextCompat
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.LifecycleEventObserver
import androidx.lifecycle.LifecycleOwner
import androidx.lifecycle.Observer
import java.util.concurrent.ExecutorService
import java.util.concurrent.Executors

/** One visible preview owns only its own use cases; it never unbinds another page's camera. */
internal class CameraPreviewSession(
    private val context: Context,
    private val owner: LifecycleOwner,
    private val view: PreviewView,
    private val lens: CameraLens,
    private val onFrame: ((ImageProxy) -> Unit)?,
    private val onState: (CameraPreviewState) -> Unit,
) : AutoCloseable {
    private val mainExecutor = ContextCompat.getMainExecutor(context)
    private val displayManager = context.getSystemService(DisplayManager::class.java)
    private var provider: ProcessCameraProvider? = null
    private var camera: Camera? = null
    private var preview: Preview? = null
    private var analysis: ImageAnalysis? = null
    private var analyzer: CameraFrameAnalyzer? = null
    private var frameExecutor: ExecutorService? = null
    private var closed = false
    private var streaming = false
    private var failure: CameraPreviewState? = null
    private var cameraFailure: CameraPreviewState? = null
    private var lastState: CameraPreviewState? = null

    private val displayListener = object : DisplayManager.DisplayListener {
        override fun onDisplayAdded(displayId: Int) = Unit
        override fun onDisplayRemoved(displayId: Int) = Unit
        override fun onDisplayChanged(displayId: Int) {
            val display = view.display ?: return
            if (!closed && display.displayId == displayId) {
                preview?.targetRotation = display.rotation
                analysis?.targetRotation = display.rotation
            }
        }
    }

    private val streamObserver = Observer<PreviewView.StreamState> { state ->
        streaming = state == PreviewView.StreamState.STREAMING
        publishState()
    }
    private val cameraObserver = Observer<CameraState> { state ->
        cameraFailure = if (state.error != null) CameraPreviewState.Unavailable else null
        publishState()
    }
    private val lifecycleObserver = LifecycleEventObserver { _, event ->
        if (event == Lifecycle.Event.ON_DESTROY) close() else publishState()
    }

    fun start() {
        owner.lifecycle.addObserver(lifecycleObserver)
        if (closed) return
        displayManager.registerDisplayListener(displayListener, Handler(Looper.getMainLooper()))
        view.previewStreamState.observe(owner, streamObserver)
        publishState()
        try {
            val future = ProcessCameraProvider.getInstance(context.applicationContext)
            future.addListener({
                // A page may have disappeared while CameraX was initializing.
                if (!closed && owner.lifecycle.currentState != Lifecycle.State.DESTROYED) {
                    try {
                        provider = future.get()
                        bind()
                    } catch (_: SecurityException) {
                        fail(CameraPreviewState.PermissionRequired)
                    } catch (_: Exception) {
                        fail(CameraPreviewState.Failed)
                    }
                }
            }, mainExecutor)
        } catch (_: Exception) {
            fail(CameraPreviewState.Failed)
        }
    }

    @SuppressLint("MissingPermission") // CameraPreview gates creation on the current runtime permission.
    private fun bind() {
        val cameraProvider = checkNotNull(provider)
        val selector = CameraSelector.Builder().requireLensFacing(
            if (lens == CameraLens.Back) CameraSelector.LENS_FACING_BACK else CameraSelector.LENS_FACING_FRONT,
        ).build()
        if (!cameraProvider.hasCamera(selector)) {
            fail(CameraPreviewState.Unavailable)
            return
        }

        val resolution = ResolutionSelector.Builder()
            .setAspectRatioStrategy(AspectRatioStrategy.RATIO_16_9_FALLBACK_AUTO_STRATEGY)
            .setResolutionStrategy(ResolutionStrategy(
                Size(1280, 720), ResolutionStrategy.FALLBACK_RULE_CLOSEST_LOWER_THEN_HIGHER,
            ))
            .build()
        val rotation = view.display?.rotation ?: Surface.ROTATION_0
        val cameraPreview = Preview.Builder().setResolutionSelector(resolution)
            .setTargetRotation(rotation).build()
        preview = cameraPreview
        cameraPreview.setSurfaceProvider(view.surfaceProvider)
        val useCases = mutableListOf<UseCase>(cameraPreview)

        // Preview-only pages pay no cost for CPU frame delivery or format conversion.
        if (onFrame != null) {
            val executor = Executors.newSingleThreadExecutor { task -> Thread(task, "RecognizeCameraFrames") }
            frameExecutor = executor
            val frameAnalysis = ImageAnalysis.Builder()
                .setResolutionSelector(resolution)
                .setTargetRotation(rotation)
                .setOutputImageFormat(ImageAnalysis.OUTPUT_IMAGE_FORMAT_YUV_420_888)
                .setBackpressureStrategy(ImageAnalysis.STRATEGY_KEEP_ONLY_LATEST)
                .build()
            analysis = frameAnalysis
            val frameAnalyzer = CameraFrameAnalyzer(onFrame) {
                mainExecutor.execute {
                    if (!closed) {
                        frameAnalysis.clearAnalyzer()
                        fail(CameraPreviewState.FrameFailed)
                    }
                }
            }
            analyzer = frameAnalyzer
            frameAnalysis.setAnalyzer(executor, frameAnalyzer)
            useCases.add(frameAnalysis)
        }
        camera = cameraProvider.bindToLifecycle(owner, selector, *useCases.toTypedArray()).also {
            it.cameraInfo.cameraState.observe(owner, cameraObserver)
        }
    }

    private fun fail(state: CameraPreviewState) {
        failure = state
        publishState()
    }

    private fun publishState() {
        if (closed) return
        val state = when {
            !owner.lifecycle.currentState.isAtLeast(Lifecycle.State.STARTED) -> CameraPreviewState.Paused
            failure != null -> checkNotNull(failure)
            cameraFailure != null -> checkNotNull(cameraFailure)
            streaming -> CameraPreviewState.Streaming
            else -> CameraPreviewState.Starting
        }
        if (state != lastState) {
            lastState = state
            onState(state)
        }
    }

    override fun close() {
        if (closed) return
        closed = true
        analyzer?.close()
        analysis?.clearAnalyzer()
        camera?.cameraInfo?.cameraState?.removeObserver(cameraObserver)
        view.previewStreamState.removeObserver(streamObserver)
        owner.lifecycle.removeObserver(lifecycleObserver)
        displayManager.unregisterDisplayListener(displayListener)
        val useCases = listOfNotNull(preview, analysis)
        try {
            if (useCases.isNotEmpty()) provider?.unbind(*useCases.toTypedArray())
        } finally {
            preview?.setSurfaceProvider(null)
            // An in-flight synchronous consumer can finish and release its frame in finally.
            frameExecutor?.shutdown()
        }
    }
}
