package ir.hshvision.recognize.vehicle

import ir.hshvision.recognize.detection.DetectionBox
import kotlin.math.min

/** FIT_CENTER mapping of upright source coordinates, including front-preview mirroring. */
object VehiclePreviewGeometry {
    fun map(box: DetectionBox, sourceWidth: Int, sourceHeight: Int, viewWidth: Float, viewHeight: Float, mirrored: Boolean): DetectionBox {
        require(sourceWidth > 0 && sourceHeight > 0 && viewWidth > 0 && viewHeight > 0)
        val scale = min(viewWidth / sourceWidth, viewHeight / sourceHeight)
        val dx = (viewWidth - sourceWidth * scale) / 2
        val dy = (viewHeight - sourceHeight * scale) / 2
        val left = dx + box.left * scale
        val right = dx + box.right * scale
        return DetectionBox((if (mirrored) viewWidth - right else left).coerceIn(0f, viewWidth),
            (dy + box.top * scale).coerceIn(0f, viewHeight),
            (if (mirrored) viewWidth - left else right).coerceIn(0f, viewWidth),
            (dy + box.bottom * scale).coerceIn(0f, viewHeight))
    }
}
