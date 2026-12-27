package ir.hshvision.recognize.detection.modules

import ir.hshvision.recognize.detection.*
import ir.hshvision.recognize.detection.models.OnnxModelSession
import java.nio.FloatBuffer
import java.util.PriorityQueue
import kotlin.math.exp

enum class ObjectTarget { Vehicles, People }

/** Port of the parent's raw YOLOX decoder, including its BGR input and COCO class policy. */
object YoloxDecoder {
    fun decode(data: FloatBuffer, inputSize: Int, transform: ImageTransform, target: ObjectTarget,
        threshold: Float = .4f, nmsIou: Float = .45f): List<AnalysisDetection> {
        require(inputSize in 32..1024 && inputSize % 32 == 0 && threshold > 0 && threshold <= 1 && nmsIou > 0 && nmsIou <= 1)
        val strides = intArrayOf(8, 16, 32)
        require(data.remaining() == strides.sumOf { (inputSize / it) * (inputSize / it) } * 85)
        val start = data.position()
        val candidates = PriorityQueue<AnalysisDetection>(compareBy { it.confidence })
        var index = 0
        for (stride in strides) for (y in 0 until inputSize / stride) for (x in 0 until inputSize / stride) {
            val offset = start + index++ * 85
            val objectness = data.get(offset + 4)
            if (!objectness.isFinite() || objectness < threshold || objectness > 1) continue
            var best = 0
            for (c in 1 until 80) if (data.get(offset + 5 + c) > data.get(offset + 5 + best)) best = c
            if (if (target == ObjectTarget.People) best != 0 else best != 2 && best != 5 && best != 7) continue
            val score = objectness * data.get(offset + 5 + best)
            if (!score.isFinite() || score < threshold || score > 1) continue
            if (candidates.size == 512 && score <= checkNotNull(candidates.peek()).confidence) continue
            val cx = (data.get(offset) + x) * stride
            val cy = (data.get(offset + 1) + y) * stride
            val w = exp(data.get(offset + 2)) * stride
            val h = exp(data.get(offset + 3)) * stride
            val box = transform.sourceBox(cx - w / 2, cy - h / 2, cx + w / 2, cy + h / 2) ?: continue
            if (box.right - box.left < 12 || box.bottom - box.top < 12) continue
            val kind = if (best == 0) AnalysisKind.Person else AnalysisKind.Vehicle
            val label = when (best) { 0 -> "person"; 2 -> "vehicle.car"; 5 -> "vehicle.bus"; else -> "vehicle.truck" }
            if (candidates.size == 512) candidates.poll()
            candidates.add(AnalysisDetection(kind, label, score, box))
        }
        val kept = mutableListOf<AnalysisDetection>()
        for (candidate in candidates.sortedByDescending { it.confidence }) {
            // Parent suppresses overlapping vehicle classes together, not separately per class.
            if (kept.none { it.bounds.iou(candidate.bounds) > nmsIou }) kept.add(candidate)
            if (kept.size == 128) break
        }
        return kept
    }
}

class YoloxDetectionStage(private val model: OnnxModelSession, private val target: ObjectTarget,
    private val confidenceThreshold: Float = .4f) : ProcessingStage {
    init { require(model.spec.decoder == "yolox_raw" && model.spec.preprocessing.width == model.spec.preprocessing.height) }
    override fun process(context: ProcessingContext): List<AnalysisDetection> {
        val transform = TensorPreprocessor.write(context.frame.image, model.spec.preprocessing, model.input)
        return model.run { outputs -> YoloxDecoder.decode(checkNotNull(outputs[model.spec.outputs.single().name]),
            model.spec.preprocessing.width, transform, target, threshold = confidenceThreshold) }
    }
    override fun close() { model.close() }
}
