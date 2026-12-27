package ir.hshvision.recognize.detection

import ir.hshvision.recognize.detection.modules.ObjectTarget
import ir.hshvision.recognize.detection.modules.YoloxDecoder
import java.nio.FloatBuffer
import org.junit.Assert.*
import org.junit.Test

class DecoderAndTrackerTest {
    private val transform = ImageTransform(64, 64, 2f, 2f, 0, 0)
    private fun output(vararg classes: Int): FloatBuffer {
        val data = FloatBuffer.allocate(21 * 85) // Strides 8/16/32 for a 32x32 input.
        classes.forEachIndexed { index, classId ->
            val o = index * 85
            data.put(o, 2f - index); data.put(o + 1, 2f)
            data.put(o + 2, 0f); data.put(o + 3, 0f)
            data.put(o + 4, .9f); data.put(o + 5 + classId, .9f)
        }
        return data
    }
    @Test fun `COCO person and vehicle classes use separate policies`() {
        assertEquals("vehicle.car", YoloxDecoder.decode(output(2), 32, transform, ObjectTarget.Vehicles).single().classId)
        assertTrue(YoloxDecoder.decode(output(0), 32, transform, ObjectTarget.Vehicles).isEmpty())
        assertEquals(AnalysisKind.Person, YoloxDecoder.decode(output(0), 32, transform, ObjectTarget.People).single().kind)
        assertTrue(YoloxDecoder.decode(output(3), 32, transform, ObjectTarget.Vehicles).isEmpty())
    }
    @Test fun `NMS suppresses duplicate boxes across vehicle classes and rejects invalid geometry`() {
        assertEquals(1, YoloxDecoder.decode(output(2, 5), 32, transform, ObjectTarget.Vehicles).size)
        val bad = output(2).apply { put(2, Float.POSITIVE_INFINITY) }
        assertTrue(YoloxDecoder.decode(bad, 32, transform, ObjectTarget.Vehicles).isEmpty())
    }
    @Test fun `tracking is class-aware bounded and expires without publishing stale boxes`() {
        var now = 0L
        val tracker = BoundedTracker(capacity = 1, timeoutNanos = 100, clockNanos = { now })
        val image = object : RgbImage { override val width = 100; override val height = 100; override fun rgb(x: Int, y: Int) = 0 }
        val frame = DetectionFrame(FrameStamp(1, 0, 100, 100), image)
        fun result(classId: String, generation: Long = 1): AnalysisDetection = tracker.process(ProcessingContext(frame, generation,
            listOf(AnalysisDetection(AnalysisKind.Vehicle, classId, .9f, DetectionBox(0f, 0f, 30f, 30f))))).single()
        val first = result("vehicle.car")
        assertEquals(first.trackId, result("vehicle.car").trackId)
        assertNull(result("vehicle.truck").trackId)
        assertTrue(tracker.process(ProcessingContext(frame, 1, emptyList())).isEmpty())
        now = 100
        assertNotEquals(first.trackId, result("vehicle.car").trackId)
        assertNotNull(result("vehicle.truck", generation = 2).trackId)
    }
}
