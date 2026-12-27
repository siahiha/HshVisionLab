package ir.hshvision.recognize.detection

import java.nio.FloatBuffer
import kotlin.math.floor
import kotlin.math.min
import kotlin.math.roundToInt

enum class ColorOrder { RGB, BGR }
enum class ResizeMode { Stretch, TopLeftLetterbox, CenterLetterbox }

data class TensorContract(
    val width: Int, val height: Int, val order: ColorOrder, val resize: ResizeMode,
    val scale: Float = 1f, val mean: List<Float> = listOf(0f, 0f, 0f),
    val std: List<Float> = listOf(1f, 1f, 1f), val padding: Int = 114,
) {
    init {
        require(width in 1..1024 && height in 1..1024 && scale.isFinite() && scale > 0)
        require(mean.size == 3 && std.size == 3 && mean.all { it.isFinite() } && std.all { it.isFinite() && it > 0 })
        require(padding in 0..255)
    }
}

data class ImageTransform(val sourceWidth: Int, val sourceHeight: Int, val scaleX: Float, val scaleY: Float, val padX: Int, val padY: Int) {
    fun sourceBox(left: Float, top: Float, right: Float, bottom: Float): DetectionBox? {
        if (!listOf(left, top, right, bottom).all { it.isFinite() }) return null
        val l = ((left - padX) * scaleX).coerceIn(0f, sourceWidth.toFloat())
        val t = ((top - padY) * scaleY).coerceIn(0f, sourceHeight.toFloat())
        val r = ((right - padX) * scaleX).coerceIn(0f, sourceWidth.toFloat())
        val b = ((bottom - padY) * scaleY).coerceIn(0f, sourceHeight.toFloat())
        return if (r > l && b > t) DetectionBox(l, t, r, b) else null
    }
}

/** Samples only model-sized pixels into a reused NCHW buffer; no full-frame RGB bitmap. */
object TensorPreprocessor {
    fun write(image: RgbImage, contract: TensorContract, target: FloatBuffer): ImageTransform {
        val plane = contract.width * contract.height
        require(target.capacity() == plane * 3 && !target.isReadOnly)
        val ratio = min(contract.width.toFloat() / image.width, contract.height.toFloat() / image.height)
        val stretch = contract.resize == ResizeMode.Stretch
        fun dimension(value: Int, limit: Int) = when {
            stretch -> limit
            contract.resize == ResizeMode.TopLeftLetterbox -> (value * ratio).toInt().coerceIn(1, limit)
            else -> (value * ratio).roundToInt().coerceIn(1, limit)
        }
        val resizedWidth = dimension(image.width, contract.width)
        val resizedHeight = dimension(image.height, contract.height)
        val padX = if (contract.resize == ResizeMode.CenterLetterbox) (contract.width - resizedWidth) / 2 else 0
        val padY = if (contract.resize == ResizeMode.CenterLetterbox) (contract.height - resizedHeight) / 2 else 0
        target.clear()
        for (y in 0 until contract.height) for (x in 0 until contract.width) {
            val inside = x in padX until padX + resizedWidth && y in padY until padY + resizedHeight
            val rgb = if (inside) {
                val sx = ((x - padX + .5f) * image.width / resizedWidth - .5f).coerceIn(0f, (image.width - 1).toFloat())
                val sy = ((y - padY + .5f) * image.height / resizedHeight - .5f).coerceIn(0f, (image.height - 1).toFloat())
                sample(image, sx, sy)
            } else (contract.padding shl 16) or (contract.padding shl 8) or contract.padding
            for (c in 0..2) {
                val channel = if (contract.order == ColorOrder.RGB) 2 - c else c
                val value = (rgb ushr (channel * 8)) and 255
                target.put(c * plane + y * contract.width + x, (value * contract.scale - contract.mean[c]) / contract.std[c])
            }
        }
        return ImageTransform(image.width, image.height,
            if (stretch) image.width.toFloat() / resizedWidth else 1f / ratio,
            if (stretch) image.height.toFloat() / resizedHeight else 1f / ratio, padX, padY)
    }

    private fun sample(image: RgbImage, x: Float, y: Float): Int {
        val x0 = floor(x).toInt(); val y0 = floor(y).toInt()
        val x1 = min(x0 + 1, image.width - 1); val y1 = min(y0 + 1, image.height - 1)
        val a = image.rgb(x0, y0); val b = image.rgb(x1, y0)
        val c = image.rgb(x0, y1); val d = image.rgb(x1, y1)
        val fx = x - x0; val fy = y - y0
        var rgb = 0
        for (channel in 0..2) {
            val shift = channel * 8
            val upper = ((a ushr shift) and 255) * (1 - fx) + ((b ushr shift) and 255) * fx
            val lower = ((c ushr shift) and 255) * (1 - fx) + ((d ushr shift) and 255) * fx
            rgb = rgb or ((upper * (1 - fy) + lower * fy).roundToInt().coerceIn(0, 255) shl shift)
        }
        return rgb
    }
}
