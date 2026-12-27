package ir.hshvision.recognize.vehicle

import ir.hshvision.recognize.detection.DetectionBox
import org.junit.Assert.*
import org.junit.Test

class VehiclePreviewGeometryTest {
    @Test fun `fit center preserves source geometry within portrait letterboxing`() {
        val source = DetectionBox(0f, 0f, 100f, 200f)
        val output = VehiclePreviewGeometry.map(source, 100, 200, 300f, 200f, false)
        assertEquals(DetectionBox(100f, 0f, 200f, 200f), output)
    }
    @Test fun `front preview mirrors boxes without changing source detections`() {
        val source = DetectionBox(10f, 20f, 40f, 80f)
        val output = VehiclePreviewGeometry.map(source, 100, 100, 200f, 200f, true)
        assertEquals(DetectionBox(120f, 40f, 180f, 160f), output)
        assertEquals(10f, source.left, 0f)
    }
    @Test fun `edge boxes remain in the viewport despite floating point scaling`() {
        val source = DetectionBox(0f, 0f, 1280f, 720f)
        val output = VehiclePreviewGeometry.map(source, 1280, 720, 393f, 267f, true)
        assertTrue(output.left >= 0f && output.right <= 393f && output.top >= 0f && output.bottom <= 267f)
    }
}
