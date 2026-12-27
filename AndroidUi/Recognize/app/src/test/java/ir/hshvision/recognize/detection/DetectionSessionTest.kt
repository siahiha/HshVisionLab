package ir.hshvision.recognize.detection

import java.util.concurrent.CountDownLatch
import java.util.concurrent.Executors
import java.util.concurrent.TimeUnit
import org.junit.Assert.*
import org.junit.Test

class DetectionSessionTest {
    private val pixels = object : RgbImage { override val width = 64; override val height = 48; override fun rgb(x: Int, y: Int) = 0 }
    private fun frame(sequence: Long = 1) = DetectionFrame(FrameStamp(sequence, sequence * 100, 64, 48), pixels)
    private fun detection() = AnalysisDetection(AnalysisKind.Vehicle, "vehicle.car", .9f, DetectionBox(1f, 1f, 30f, 30f))

    @Test fun `stages exchange same-frame metadata and run only on admitted frames`() {
        var now = 0L; var calls = 0
        val registry = ProcessingRegistry(mapOf("detect" to { object : ProcessingStage {
            override fun process(context: ProcessingContext): List<AnalysisDetection> { calls++; return listOf(detection()) }
        } }, "track" to { BoundedTracker(clockNanos = { now }) }))
        val session = DetectionSession(registry, PipelinePlan("test", PrimaryDetectionPlan(AnalysisKind.Vehicle, listOf("detect", "track"))), { now })
        val first = session.process(frame()) as ProcessingOutcome.Result
        assertEquals(1L, first.snapshot.detections.single().trackId)
        assertEquals(SkipReason.DuplicateFrame, (session.process(frame()) as ProcessingOutcome.Skipped).reason)
        assertEquals(SkipReason.RateLimited, (session.process(frame(2)) as ProcessingOutcome.Skipped).reason)
        now = 125_000_000
        val second = session.process(frame(2)) as ProcessingOutcome.Result
        assertEquals(first.snapshot.detections.single().trackId, second.snapshot.detections.single().trackId)
        assertEquals(2, calls)
        session.close()
    }

    @Test fun `close never disposes a model under inference and late results cannot publish`() {
        val entered = CountDownLatch(1); val release = CountDownLatch(1)
        var disposed = 0
        val stage = object : ProcessingStage {
            override fun process(context: ProcessingContext): List<AnalysisDetection> {
                entered.countDown(); check(release.await(5, TimeUnit.SECONDS))
                assertEquals(0, disposed)
                return listOf(detection())
            }
            override fun close() { disposed++ }
        }
        val session = DetectionSession(ProcessingRegistry(mapOf("slow" to { stage })), PipelinePlan("test", PrimaryDetectionPlan(AnalysisKind.Vehicle, listOf("slow"))))
        val worker = Executors.newSingleThreadExecutor()
        try {
            val running = worker.submit<ProcessingOutcome> { session.process(frame()) }
            assertTrue(entered.await(5, TimeUnit.SECONDS))
            assertEquals(SkipReason.Busy, (session.process(frame(2)) as ProcessingOutcome.Skipped).reason)
            session.close()
            assertEquals(0, disposed)
            release.countDown()
            assertEquals(SkipReason.Closed, (running.get(5, TimeUnit.SECONDS) as ProcessingOutcome.Skipped).reason)
            assertEquals(1, disposed)
            session.close()
            assertEquals(1, disposed)
        } finally { release.countDown(); worker.shutdownNow() }
    }

    @Test fun `partial graph construction cleans previously opened stages`() {
        var disposed = 0
        val registry = ProcessingRegistry(mapOf("first" to { object : ProcessingStage {
            override fun process(context: ProcessingContext) = emptyList<AnalysisDetection>()
            override fun close() { disposed++ }
        } }, "broken" to { throw IllegalStateException() }))
        val session = DetectionSession(registry, PipelinePlan("test", PrimaryDetectionPlan(AnalysisKind.Vehicle, listOf("first", "broken"))))
        assertEquals(ProcessingOutcome.Failed, session.process(frame()))
        assertEquals(1, disposed)
        assertEquals(ProcessingOutcome.Failed, session.process(frame(2)))
    }

    @Test fun `oversized results are rejected and failed sessions do not repeatedly infer`() {
        var calls = 0; var disposed = 0
        val registry = ProcessingRegistry(mapOf("large" to { object : ProcessingStage {
            override fun process(context: ProcessingContext): List<AnalysisDetection> { calls++; return List(2) { detection() } }
            override fun close() { disposed++ }
        } }))
        val session = DetectionSession(registry, PipelinePlan("test", PrimaryDetectionPlan(AnalysisKind.Vehicle, listOf("large")), maxDetections = 1))
        assertEquals(ProcessingOutcome.Failed, session.process(frame()))
        assertEquals(ProcessingOutcome.Failed, session.process(frame(2)))
        assertEquals(1, calls); assertEquals(1, disposed)
    }

    @Test fun `unsupported stages cannot masquerade as an empty successful result`() {
        val registry = ProcessingRegistry(emptyMap())
        val plan = PipelinePlan("future", PrimaryDetectionPlan(AnalysisKind.Vehicle, listOf("not-ready")))
        assertFalse(registry.isAvailable(plan))
        assertEquals(ProcessingOutcome.Failed, DetectionSession(registry, plan).process(frame()))
    }
}
