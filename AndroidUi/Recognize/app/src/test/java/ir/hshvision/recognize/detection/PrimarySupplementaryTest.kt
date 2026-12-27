package ir.hshvision.recognize.detection

import org.junit.Assert.*
import org.junit.Test

class PrimarySupplementaryTest {
    private val image = object : RgbImage { override val width = 100; override val height = 100; override fun rgb(x: Int, y: Int) = 0 }
    private val frame = DetectionFrame(FrameStamp(1, 0, 100, 100), image)
    private fun vehicle(id: Long) = AnalysisDetection(AnalysisKind.Vehicle, "vehicle.car", .9f,
        DetectionBox(id.toFloat(), 0f, id + 30f, 30f), trackId = id)
    private fun primary(items: List<AnalysisDetection>): () -> ProcessingStage = {
        object : ProcessingStage { override fun process(context: ProcessingContext) = items }
    }
    private fun plan(vararg supplements: SupplementaryPlan, budget: Int = 4) = PipelinePlan("vehicle",
        PrimaryDetectionPlan(AnalysisKind.Vehicle, listOf("vehicle")), supplements.toList(), maxSupplementaryObjects = budget)

    @Test fun `supplementary models are not created without a primary object`() {
        var created = 0
        val registry = ProcessingRegistry(mapOf("vehicle" to primary(emptyList())), mapOf("plate" to {
            created++
            object : SupplementaryStage { override fun process(context: SupplementaryContext) = SupplementaryResult(SupplementaryState.Complete) }
        }))
        val result = DetectionSession(registry, plan(SupplementaryPlan("plate", "plate"))).process(frame) as ProcessingOutcome.Result
        assertTrue(result.snapshot.detections.isEmpty())
        assertEquals(0, created)
    }

    @Test fun `each enrichment remains attached to its own main object and cannot replace it`() {
        val registry = ProcessingRegistry(mapOf("vehicle" to primary(listOf(vehicle(1), vehicle(2)))), mapOf("plate" to {
            object : SupplementaryStage {
                override fun process(context: SupplementaryContext) = SupplementaryResult(SupplementaryState.Complete,
                    mapOf("text" to DetectionAttribute("plate-${context.primary.trackId}", .8f, Decision.Accepted)))
            }
        }))
        val result = DetectionSession(registry, plan(SupplementaryPlan("plate", "plate"))).process(frame) as ProcessingOutcome.Result
        result.snapshot.detections.forEachIndexed { index, item ->
            assertEquals(vehicle(index + 1L).bounds, item.bounds)
            assertEquals(Decision.Observed, item.decision)
            assertEquals("plate-${item.trackId}", item.supplements.getValue("plate").attributes.getValue("text").value)
        }
        assertEquals(2, result.snapshot.detections.size)
    }

    @Test fun `unavailable supplements do not prevent successful primary detection`() {
        val selected = plan(SupplementaryPlan("plate", "missing"), budget = 1)
        val registry = ProcessingRegistry(mapOf("vehicle" to primary(listOf(vehicle(1), vehicle(2)))))
        assertTrue(registry.isAvailable(selected))
        assertEquals(setOf("plate"), registry.unavailableSupplements(selected))
        val result = DetectionSession(registry, selected).process(frame) as ProcessingOutcome.Result
        assertTrue(result.snapshot.detections.all { it.supplements.getValue("plate").state == SupplementaryState.Unavailable })
    }

    @Test fun `supplement failures are isolated from main result and other features`() {
        var closes = 0
        val registry = ProcessingRegistry(mapOf("vehicle" to primary(listOf(vehicle(1)))), mapOf(
            "plate" to { object : SupplementaryStage {
                override fun process(context: SupplementaryContext): SupplementaryResult = throw IllegalStateException()
                override fun close() { closes++ }
            } },
            "color" to { object : SupplementaryStage {
                override fun process(context: SupplementaryContext) = SupplementaryResult(SupplementaryState.Complete,
                    mapOf("name" to DetectionAttribute("White", .9f, Decision.Accepted)))
            } },
        ))
        val session = DetectionSession(registry, plan(SupplementaryPlan("plate", "plate"), SupplementaryPlan("color", "color")))
        val result = (session.process(frame) as ProcessingOutcome.Result).snapshot.detections.single()
        assertEquals(SupplementaryState.Failed, result.supplements.getValue("plate").state)
        assertEquals("White", result.supplements.getValue("color").attributes.getValue("name").value)
        assertEquals(AnalysisKind.Vehicle, result.kind)
        session.close()
        assertEquals(1, closes)
    }

    @Test fun `disabled work is not constructed and frame enrichment work is bounded`() {
        var calls = 0
        val registry = ProcessingRegistry(mapOf("vehicle" to primary(listOf(vehicle(1), vehicle(2)))), mapOf("feature" to {
            object : SupplementaryStage {
                override fun process(context: SupplementaryContext): SupplementaryResult { calls++; return SupplementaryResult(SupplementaryState.Complete) }
            }
        }))
        val result = (DetectionSession(registry, plan(SupplementaryPlan("color", "feature"),
            SupplementaryPlan("plate", "feature", enabled = false), budget = 1)).process(frame) as ProcessingOutcome.Result).snapshot
        assertEquals(1, calls)
        assertEquals(SupplementaryState.Pending, result.detections[1].supplements.getValue("color").state)
        assertTrue(result.detections.all { it.supplements.getValue("plate").state == SupplementaryState.Disabled })
    }
}
