package ir.hshvision.recognize.detection.plates

import ir.hshvision.recognize.detection.DetectionBox
import ir.hshvision.recognize.detection.RgbImage
import kotlin.math.ceil
import kotlin.math.floor

/** A borrowed pixel view, never an allocated or retained crop bitmap. */
class CroppedImage(private val source: RgbImage, bounds: DetectionBox, expansion: Float = 0f) : RgbImage {
    private val dx = (bounds.right - bounds.left) * expansion
    private val dy = (bounds.bottom - bounds.top) * expansion
    val left = floor(bounds.left - dx).toInt().coerceIn(0, source.width - 1)
    val top = floor(bounds.top - dy).toInt().coerceIn(0, source.height - 1)
    override val width = ceil(bounds.right + dx).toInt().coerceIn(left + 1, source.width) - left
    override val height = ceil(bounds.bottom + dy).toInt().coerceIn(top + 1, source.height) - top
    override fun rgb(x: Int, y: Int) = source.rgb(left + x, top + y)
    fun sourceBounds(local: DetectionBox) = DetectionBox(left + local.left, top + local.top, left + local.right, top + local.bottom)
}
