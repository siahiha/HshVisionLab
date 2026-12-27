package ir.hshvision.recognize.vehicle

import android.content.Context
import android.content.pm.ApplicationInfo
import android.util.Log
import androidx.camera.core.ImageProxy
import ir.hshvision.recognize.detection.*
import ir.hshvision.recognize.detection.models.AndroidModelKeys
import ir.hshvision.recognize.detection.modules.StandardPipelines
import java.util.concurrent.atomic.AtomicBoolean
import java.util.concurrent.atomic.AtomicLong
import java.util.concurrent.atomic.AtomicReference
import java.util.concurrent.Semaphore

enum class VehicleEngineState { WaitingForCamera, Starting, Running, Failed, Paused }
data class VehicleRuntimeState(val engine: VehicleEngineState, val snapshot: DetectionSnapshot? = null)

/** Driven by the one CameraX analysis worker; UI reads only the expiring metadata slot. */
class VehicleDetectionRuntime(context: Context, settings: VehicleDetectionSettings) : AutoCloseable {
    private val debug = context.applicationInfo.flags and ApplicationInfo.FLAG_DEBUGGABLE != 0
    private val closed = AtomicBoolean()
    private val state = AtomicReference(VehicleEngineState.WaitingForCamera)
    private val processed = AtomicLong()
    private val session = DetectionSession(StandardPipelines.registry(context.applicationContext.assets,
        AndroidModelKeys(context), settings.minimumConfidence), settings.pipelinePlan(), onFailure = { failure ->
        if (debug) Log.e("RecognizeVehicle", "Inference failed: ${failure.javaClass.simpleName}")
    })
    private val bridge = CameraDetectionBridge(session, resultMaxAgeNanos = 1_500_000_000)

    fun onFrame(image: ImageProxy) {
        if (closed.get() || state.get() == VehicleEngineState.Failed) return
        // A retired session can still be draining during lens/settings changes. Never overlap native inference.
        if (!inferenceSlot.tryAcquire()) return
        try {
            if (closed.get()) return
            state.compareAndSet(VehicleEngineState.WaitingForCamera, VehicleEngineState.Starting)
            when (val outcome = bridge.onFrame(image)) {
                is ProcessingOutcome.Result -> if (!closed.get()) {
                    state.set(VehicleEngineState.Running)
                    val count = processed.incrementAndGet()
                    if (debug && (count == 1L || count % 30 == 0L)) {
                        Log.d("RecognizeVehicle", "Frame processed: count=$count detections=${outcome.snapshot.detections.size} ms=${outcome.snapshot.processingNanos / 1_000_000}")
                    }
                }
                ProcessingOutcome.Failed -> state.set(VehicleEngineState.Failed)
                is ProcessingOutcome.Skipped -> Unit
            }
        } catch (failure: Exception) {
            state.set(VehicleEngineState.Failed)
            if (debug) Log.e("RecognizeVehicle", "Frame delivery failed: ${failure.javaClass.simpleName}")
        } finally { inferenceSlot.release() }
    }

    fun latest(): VehicleRuntimeState = if (closed.get()) VehicleRuntimeState(VehicleEngineState.Paused)
        else VehicleRuntimeState(state.get(), bridge.latestSnapshot())

    override fun close() {
        closed.set(true)
        bridge.close()
        state.set(VehicleEngineState.Paused)
    }

    companion object { private val inferenceSlot = Semaphore(1) }
}
