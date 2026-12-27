package ir.hshvision.recognize.detection.modules

import ir.hshvision.recognize.detection.*
import ir.hshvision.recognize.detection.models.OnnxModelSession
import kotlin.math.ceil
import kotlin.math.floor

/** Same whole-vehicle classifier and output contract as the parent pipeline. */
class VehicleColorStage(private val model: OnnxModelSession) : SupplementaryStage {
    init { require(model.spec.id == "vehicle-color-lite") }
    override fun process(context: SupplementaryContext): SupplementaryResult {
        val bounds = context.primary.bounds
        val image = context.frame.image
        val left = floor(bounds.left).toInt(); val top = floor(bounds.top).toInt()
        val right = ceil(bounds.right).toInt().coerceAtMost(image.width)
        val bottom = ceil(bounds.bottom).toInt().coerceAtMost(image.height)
        val crop = object : RgbImage {
            override val width = right - left
            override val height = bottom - top
            override fun rgb(x: Int, y: Int) = image.rgb(left + x, top + y)
        }
        TensorPreprocessor.write(crop, model.spec.preprocessing, model.input)
        return model.run { outputs ->
            val scores = checkNotNull(outputs["color"])
            require(scores.remaining() == labels.size)
            var best = 0; var sum = 0f
            for (index in labels.indices) {
                val score = scores.get(index)
                require(score.isFinite() && score in 0f..1f)
                sum += score
                if (score > scores.get(best)) best = index
            }
            require(kotlin.math.abs(sum - 1f) <= .02f)
            SupplementaryResult(SupplementaryState.Complete,
                mapOf("name" to DetectionAttribute(labels[best], scores.get(best), Decision.Accepted)), bounds)
        }
    }
    override fun close() { model.close() }
    companion object { private val labels = listOf("White", "SilverGray", "Yellow", "Red", "Green", "Blue", "Black") }
}
