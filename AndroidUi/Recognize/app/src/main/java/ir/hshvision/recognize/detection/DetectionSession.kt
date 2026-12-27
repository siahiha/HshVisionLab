package ir.hshvision.recognize.detection

import java.util.concurrent.atomic.AtomicLong

class ProcessingRegistry(factories: Map<String, () -> ProcessingStage>,
    supplementaryFactories: Map<String, () -> SupplementaryStage> = emptyMap()) {
    private val factories = factories.toMap()
    private val supplementaryFactories = supplementaryFactories.toMap()
    fun isAvailable(plan: PipelinePlan): Boolean = plan.primary.stageIds.all { it in factories }
    fun unavailableSupplements(plan: PipelinePlan): Set<String> = plan.supplements
        .filter { it.enabled && it.stageId !in supplementaryFactories }.map { it.id }.toSet()

    internal fun create(plan: PipelinePlan): ProcessingGraph {
        check(isAvailable(plan)) { "Requested pipeline stages are not registered." }
        val stages = mutableListOf<ProcessingStage>()
        try {
            plan.primary.stageIds.forEach { stages.add(checkNotNull(factories[it]).invoke()) }
            return ProcessingGraph(stages, plan.supplements.map { SupplementBinding(it, supplementaryFactories[it.stageId]) })
        } catch (failure: Exception) {
            stages.asReversed().forEach { runCatching { it.close() } }
            throw failure
        }
    }
}

internal class SupplementBinding(val plan: SupplementaryPlan, private val factory: (() -> SupplementaryStage)?) : AutoCloseable {
    private var stage: SupplementaryStage? = null
    private var failed = false
    fun passiveState(): SupplementaryState? = when {
        !plan.enabled -> SupplementaryState.Disabled
        factory == null -> SupplementaryState.Unavailable
        failed -> SupplementaryState.Failed
        else -> null
    }
    fun process(context: SupplementaryContext): SupplementaryResult {
        passiveState()?.let { return SupplementaryResult(it) }
        return try {
            val active = stage ?: checkNotNull(factory).invoke().also { stage = it }
            val result = active.process(context)
            require(result.bounds?.let { it.right <= context.frame.stamp.width && it.bottom <= context.frame.stamp.height } != false)
            result.copy(attributes = result.attributes.toMap())
        } catch (_: Exception) {
            failed = true
            runCatching { stage?.close() }
            stage = null
            SupplementaryResult(SupplementaryState.Failed)
        }
    }
    override fun close() { stage?.close(); stage = null }
}

internal class ProcessingGraph(val primary: List<ProcessingStage>, val supplements: List<SupplementBinding>) : AutoCloseable {
    override fun close() {
        supplements.asReversed().forEach { runCatching { it.close() } }
        primary.asReversed().forEach { runCatching { it.close() } }
    }
}

/**
 * A camera-owned sequential graph, driven synchronously by the existing CameraX analysis worker.
 * No frame queue, extra worker, frame copy or native session construction on the UI thread.
 * close() retires immediately; an in-flight call drains and disposes its own graph before returning.
 */
class DetectionSession(
    private val registry: ProcessingRegistry,
    private val plan: PipelinePlan,
    private val clockNanos: () -> Long = System::nanoTime,
    private val onFailure: (Exception) -> Unit = {},
) : AutoCloseable {
    val generation: Long = generations.incrementAndGet()
    private val gate = Any()
    private var retired = false
    private var busy = false
    private var failed = false
    private var lastSequence = -1L
    private var lastStarted: Long? = null
    private var stages: ProcessingGraph? = null

    fun process(frame: DetectionFrame): ProcessingOutcome {
        val started = clockNanos()
        synchronized(gate) {
            if (retired) return ProcessingOutcome.Skipped(SkipReason.Closed)
            if (busy) return ProcessingOutcome.Skipped(SkipReason.Busy)
            if (failed) return ProcessingOutcome.Failed
            if (frame.stamp.sequence <= lastSequence) return ProcessingOutcome.Skipped(SkipReason.DuplicateFrame)
            if (lastStarted?.let { started - it < 1_000_000_000L / plan.maxFps } == true)
                return ProcessingOutcome.Skipped(SkipReason.RateLimited)
            lastStarted = started
            lastSequence = frame.stamp.sequence
            busy = true
        }
        try {
            // Only the admitted worker can create or mutate stages; disposal cannot race inference.
            val graph = stages ?: registry.create(plan).also { stages = it }
            var detections = emptyList<AnalysisDetection>()
            for (stage in graph.primary) {
                if (synchronized(gate) { retired }) return ProcessingOutcome.Skipped(SkipReason.Closed)
                val next = stage.process(ProcessingContext(frame, generation, detections))
                check(next.size <= plan.maxDetections)
                check(next.all { it.kind == plan.primary.kind })
                check(next.all { it.bounds.right <= frame.stamp.width && it.bounds.bottom <= frame.stamp.height })
                // Results own metadata only. They never hold camera buffers, crops or native outputs.
                detections = next.map { it.copy(attributes = it.attributes.toMap(), supplements = emptyMap()) }
            }
            // Secondary work receives one concrete main object; no orphan or unrelated result can be emitted.
            detections = detections.mapIndexed { index, primary ->
                val supplements = graph.supplements.associate { binding ->
                    if (synchronized(gate) { retired }) return ProcessingOutcome.Skipped(SkipReason.Closed)
                    val passiveState = binding.passiveState()
                    val result = when {
                        passiveState != null -> SupplementaryResult(passiveState)
                        index >= plan.maxSupplementaryObjects -> SupplementaryResult(SupplementaryState.Pending)
                        else -> binding.process(SupplementaryContext(frame, generation, primary))
                    }
                    binding.plan.id to result
                }
                primary.copy(supplements = supplements)
            }
            return synchronized(gate) {
                if (retired) ProcessingOutcome.Skipped(SkipReason.Closed)
                else ProcessingOutcome.Result(DetectionSnapshot(generation, frame.stamp, detections, clockNanos() - started, started))
            }
        } catch (failure: Exception) {
            synchronized(gate) { failed = true }
            runCatching { onFailure(failure) }
            return if (synchronized(gate) { retired }) ProcessingOutcome.Skipped(SkipReason.Closed) else ProcessingOutcome.Failed
        } finally {
            val dispose = synchronized(gate) {
                busy = false
                if (retired || failed) stages.also { stages = null } else null
            }
            dispose?.close()
        }
    }

    override fun close() {
        val dispose = synchronized(gate) {
            retired = true
            if (!busy) stages.also { stages = null } else null
        }
        dispose?.close()
    }

    companion object { private val generations = AtomicLong() }
}
