package ir.hshvision.recognize.detection

import android.graphics.ImageFormat
import androidx.camera.core.ImageProxy
import java.nio.ByteBuffer
import java.util.concurrent.atomic.AtomicLong

/** Three borrowed plane views; honors row padding, pixel stride, crop and quarter-turn rotation. */
class Yuv420Image(
    private val sourceWidth: Int, private val sourceHeight: Int,
    private val y: Plane, private val u: Plane, private val v: Plane,
    private val cropLeft: Int = 0, private val cropTop: Int = 0,
    private val cropWidth: Int = sourceWidth, private val cropHeight: Int = sourceHeight,
    private val rotationDegrees: Int = 0,
) : RgbImage {
    class Plane(buffer: ByteBuffer, private val rowStride: Int, private val pixelStride: Int) {
        private val buffer = buffer.asReadOnlyBuffer()
        private val start = buffer.position()
        init { require(rowStride > 0 && pixelStride > 0) }
        fun value(x: Int, y: Int): Int = buffer.get(start + y * rowStride + x * pixelStride).toInt() and 255
    }
    init {
        require(sourceWidth > 0 && sourceHeight > 0 && cropLeft >= 0 && cropTop >= 0 && cropWidth > 0 && cropHeight > 0)
        require(cropLeft + cropWidth <= sourceWidth && cropTop + cropHeight <= sourceHeight)
        require(rotationDegrees in listOf(0, 90, 180, 270))
    }
    override val width = if (rotationDegrees % 180 == 0) cropWidth else cropHeight
    override val height = if (rotationDegrees % 180 == 0) cropHeight else cropWidth
    override fun rgb(x: Int, y: Int): Int {
        require(x in 0 until width && y in 0 until height)
        val sx = cropLeft + when (rotationDegrees) { 90 -> y; 180 -> cropWidth - 1 - x; 270 -> cropWidth - 1 - y; else -> x }
        val sy = cropTop + when (rotationDegrees) { 90 -> cropHeight - 1 - x; 180 -> cropHeight - 1 - y; 270 -> x; else -> y }
        val luma = (this.y.value(sx, sy) - 16).coerceAtLeast(0)
        val cb = u.value(sx / 2, sy / 2) - 128
        val cr = v.value(sx / 2, sy / 2) - 128
        val r = ((298 * luma + 409 * cr + 128) shr 8).coerceIn(0, 255)
        val g = ((298 * luma - 100 * cb - 208 * cr + 128) shr 8).coerceIn(0, 255)
        val b = ((298 * luma + 516 * cb + 128) shr 8).coerceIn(0, 255)
        return (r shl 16) or (g shl 8) or b
    }
}

/** Latest metadata-only result slot; never posts a per-frame backlog to the main thread. */
class CameraDetectionBridge(
    private val session: DetectionSession,
    private val resultMaxAgeNanos: Long = 750_000_000,
    private val clockNanos: () -> Long = System::nanoTime,
) : AutoCloseable {
    init { require(resultMaxAgeNanos > 0) }
    private val sequence = AtomicLong()
    private val gate = Any()
    private var closed = false
    private var latest: DetectionSnapshot? = null
    fun latestSnapshot(): DetectionSnapshot? = synchronized(gate) {
        if (latest?.let { clockNanos() - it.admittedAtNanos > resultMaxAgeNanos } == true) latest = null
        latest
    }

    fun onFrame(image: ImageProxy): ProcessingOutcome {
        if (synchronized(gate) { closed }) return ProcessingOutcome.Skipped(SkipReason.Closed)
        require(image.format == ImageFormat.YUV_420_888)
        val planes = image.planes
        val crop = image.cropRect
        val pixels = Yuv420Image(image.width, image.height,
            Yuv420Image.Plane(planes[0].buffer, planes[0].rowStride, planes[0].pixelStride),
            Yuv420Image.Plane(planes[1].buffer, planes[1].rowStride, planes[1].pixelStride),
            Yuv420Image.Plane(planes[2].buffer, planes[2].rowStride, planes[2].pixelStride),
            crop.left, crop.top, crop.width(), crop.height(), image.imageInfo.rotationDegrees)
        val stamp = FrameStamp(sequence.incrementAndGet(), image.imageInfo.timestamp, pixels.width, pixels.height)
        val outcome = session.process(DetectionFrame(stamp, pixels))
        synchronized(gate) {
            if (!closed && outcome is ProcessingOutcome.Result) latest = outcome.snapshot
            else if (outcome == ProcessingOutcome.Failed) latest = null
        }
        return outcome // CameraFrameAnalyzer remains the sole owner that closes ImageProxy.
    }

    override fun close() {
        synchronized(gate) { closed = true; latest = null }
        session.close()
    }
}
