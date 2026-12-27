package ir.hshvision.recognize.vehicle

import android.graphics.BitmapFactory
import android.util.Log
import androidx.test.ext.junit.runners.AndroidJUnit4
import androidx.test.platform.app.InstrumentationRegistry
import ir.hshvision.recognize.detection.*
import ir.hshvision.recognize.detection.models.AndroidModelKeys
import ir.hshvision.recognize.detection.modules.StandardPipelines
import org.junit.Assert.*
import org.junit.Test
import org.junit.runner.RunWith
import java.io.File

@RunWith(AndroidJUnit4::class)
class VehicleInferenceDeviceTest {
    @Test fun protectedModelsDetectReferenceVehicleAndColorOnDevice() {
        val instrumentation = InstrumentationRegistry.getInstrumentation()
        val context = instrumentation.targetContext
        val bitmap = instrumentation.context.assets.open("vehicle-bus.jpg").use { BitmapFactory.decodeStream(it) }
        val pixels = object : RgbImage {
            override val width = bitmap.width
            override val height = bitmap.height
            override fun rgb(x: Int, y: Int) = bitmap.getPixel(x, y)
        }
        var failureClass = "none"
        val settings = VehicleDetectionSettings(plateEnabled = false)
        val session = DetectionSession(StandardPipelines.registry(context.assets, AndroidModelKeys(context), settings.minimumConfidence),
            settings.pipelinePlan(), onFailure = { failureClass = it.javaClass.simpleName })
        try {
            val outcome = session.process(DetectionFrame(FrameStamp(1, 0, pixels.width, pixels.height), pixels))
            assertTrue("Actual device inference failed: $failureClass", outcome is ProcessingOutcome.Result)
            val detections = (outcome as ProcessingOutcome.Result).snapshot.detections
            assertTrue("Reference bus was not detected", detections.any { it.classId == "vehicle.bus" })
            val bus = detections.first { it.classId == "vehicle.bus" }
            assertTrue(bus.confidence >= settings.minimumConfidence)
            assertEquals(SupplementaryState.Complete, bus.supplements.getValue("color").state)
            assertNotNull(VehicleDetails.from(outcome.snapshot).color)
            Log.i("RecognizeVehicleTest", "Reference inference passed: vehicles=${detections.size} ms=${outcome.snapshot.processingNanos / 1_000_000}")
        } finally { session.close(); bitmap.recycle() }
    }

    @Test fun provisionedAccessIsWrappedAndRawStagingKeyIsRemoved() {
        val context = InstrumentationRegistry.getInstrumentation().targetContext
        val key = AndroidModelKeys(context).keyFor("vehicle-detector-lite")
        try { assertEquals(32, key.size) } finally { key.fill(0) }
        assertFalse(File(context.filesDir, "model-access/pending.key").exists())
        assertEquals(60L, File(context.filesDir, "model-access/access.wrapped").length())
    }
}
