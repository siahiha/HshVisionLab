package ir.hshvision.recognize.detection

import kotlin.math.max
import kotlin.math.min

enum class AnalysisKind { Vehicle, Plate, Face, Person, Custom }
enum class Decision { Observed, Pending, Accepted, Rejected }
enum class SupplementaryState { Complete, Pending, Disabled, Unavailable, Failed }

/** All geometry uses upright, unmirrored source-image pixels, never preview-view pixels. */
data class DetectionBox(val left: Float, val top: Float, val right: Float, val bottom: Float) {
    init {
        require(listOf(left, top, right, bottom).all { it.isFinite() })
        require(left >= 0 && top >= 0 && right > left && bottom > top)
    }
    val area: Float get() = (right - left) * (bottom - top)
    fun iou(other: DetectionBox): Float {
        val overlap = max(0f, min(right, other.right) - max(left, other.left)) *
            max(0f, min(bottom, other.bottom) - max(top, other.top))
        return overlap / (area + other.area - overlap)
    }
}

data class DetectionAttribute(val value: String, val confidence: Float, val decision: Decision) {
    init { require(value.length <= 128 && confidence.isFinite() && confidence in 0f..1f) }
}

/** Enrichment belongs to its containing primary detection and cannot replace that detection. */
data class SupplementaryResult(
    val state: SupplementaryState,
    val attributes: Map<String, DetectionAttribute> = emptyMap(),
    val bounds: DetectionBox? = null,
) {
    init { require(attributes.size <= 32 && attributes.keys.all { it.isNotBlank() && it.length <= 64 }) }
}

data class AnalysisDetection(
    val kind: AnalysisKind,
    val classId: String,
    val confidence: Float,
    val bounds: DetectionBox,
    val trackId: Long? = null,
    val decision: Decision = Decision.Observed,
    val attributes: Map<String, DetectionAttribute> = emptyMap(),
    val supplements: Map<String, SupplementaryResult> = emptyMap(),
) {
    init {
        require(classId.isNotBlank() && classId.length <= 64 && confidence.isFinite() && confidence in 0f..1f)
        require(attributes.size <= 32 && attributes.keys.all { it.isNotBlank() && it.length <= 64 })
        require(supplements.size <= 16)
    }
}

data class FrameStamp(val sequence: Long, val cameraTimestampNanos: Long, val width: Int, val height: Int) {
    init { require(sequence >= 0 && width > 0 && height > 0) }
}

/** Borrowed synchronous pixel access. No pipeline or result may retain this object. */
interface RgbImage {
    val width: Int
    val height: Int
    fun rgb(x: Int, y: Int): Int
}

data class DetectionFrame(val stamp: FrameStamp, val image: RgbImage) {
    init { require(stamp.width == image.width && stamp.height == image.height) }
}

data class ProcessingContext(val frame: DetectionFrame, val generation: Long, val previousDetections: List<AnalysisDetection>)

/** Stages return the complete next state, allowing detect → track → recognize → enrich. */
interface ProcessingStage : AutoCloseable {
    fun process(context: ProcessingContext): List<AnalysisDetection>
    override fun close() = Unit
}

data class PrimaryDetectionPlan(val kind: AnalysisKind, val stageIds: List<String>) {
    init { require(stageIds.isNotEmpty() && stageIds.size <= 16 && stageIds.all { it.isNotBlank() }) }
}

data class SupplementaryPlan(val id: String, val stageId: String, val enabled: Boolean = true) {
    init { require(id.isNotBlank() && id.length <= 64 && stageId.isNotBlank()) }
}

data class SupplementaryContext(val frame: DetectionFrame, val generation: Long, val primary: AnalysisDetection)
interface SupplementaryStage : AutoCloseable {
    fun process(context: SupplementaryContext): SupplementaryResult
    override fun close() = Unit
}

data class PipelinePlan(val id: String, val primary: PrimaryDetectionPlan,
    val supplements: List<SupplementaryPlan> = emptyList(), val maxFps: Int = 8,
    val maxDetections: Int = 128, val maxSupplementaryObjects: Int = 4) {
    init {
        require(id.isNotBlank() && supplements.size <= 16 && supplements.map { it.id }.distinct().size == supplements.size)
        require(maxFps in 1..30 && maxDetections in 1..128 && maxSupplementaryObjects in 1..16)
    }
}

data class DetectionSnapshot(val generation: Long, val frame: FrameStamp, val detections: List<AnalysisDetection>,
    val processingNanos: Long, val admittedAtNanos: Long)

enum class SkipReason { RateLimited, Busy, Closed, DuplicateFrame }
sealed interface ProcessingOutcome {
    data class Result(val snapshot: DetectionSnapshot) : ProcessingOutcome
    data class Skipped(val reason: SkipReason) : ProcessingOutcome
    data object Failed : ProcessingOutcome
}
