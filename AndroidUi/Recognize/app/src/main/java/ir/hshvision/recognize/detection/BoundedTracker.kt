package ir.hshvision.recognize.detection

/** Bounded class-aware IoU tracking; cache geometry is never emitted as a fresh detection. */
class BoundedTracker(
    private val capacity: Int = 64,
    private val timeoutNanos: Long = 1_500_000_000,
    private val minIou: Float = .3f,
    private val clockNanos: () -> Long = System::nanoTime,
) : ProcessingStage {
    init { require(capacity in 1..128 && timeoutNanos > 0 && minIou > 0 && minIou <= 1) }
    private data class Track(val id: Long, val kind: AnalysisKind, val classId: String, val bounds: DetectionBox, val seen: Long)
    private val tracks = mutableListOf<Track>()
    private var nextId = 1L
    private var generation: Long? = null

    override fun process(context: ProcessingContext): List<AnalysisDetection> {
        if (generation != context.generation) { tracks.clear(); generation = context.generation }
        val now = clockNanos()
        tracks.removeAll { now - it.seen >= timeoutNanos }
        val used = mutableSetOf<Long>()
        return context.previousDetections.sortedByDescending { it.confidence }.map { detection ->
            val best = tracks.asSequence().filter {
                it.id !in used && it.kind == detection.kind && it.classId == detection.classId && it.bounds.iou(detection.bounds) >= minIou
            }.maxByOrNull { it.bounds.iou(detection.bounds) }
            val id = best?.id ?: if (tracks.size < capacity) nextId++ else null
            if (id != null) {
                used.add(id)
                if (best != null) tracks.remove(best)
                tracks.add(Track(id, detection.kind, detection.classId, detection.bounds, now))
            }
            detection.copy(trackId = id)
        }
    }
    override fun close() { tracks.clear() }
}
