package ir.hshvision.recognize.camera

import androidx.camera.core.ImageAnalysis
import androidx.camera.core.ImageProxy
import java.util.concurrent.atomic.AtomicBoolean

/** Owns each borrowed frame until the synchronous consumer returns, even on failure. */
internal class CameraFrameAnalyzer(
    private val onFrame: (ImageProxy) -> Unit,
    private val onFailure: (Exception) -> Unit,
) : ImageAnalysis.Analyzer, AutoCloseable {
    private val acceptingFrames = AtomicBoolean(true)

    override fun analyze(image: ImageProxy) {
        try {
            if (acceptingFrames.get()) onFrame(image)
        } catch (failure: Exception) {
            // Report once and stop delivery instead of flooding the UI with errors per frame.
            if (acceptingFrames.compareAndSet(true, false)) onFailure(failure)
        } finally {
            image.close()
        }
    }

    override fun close() {
        acceptingFrames.set(false)
    }
}
