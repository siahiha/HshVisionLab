package ir.hshvision.recognize.vehicle

import android.graphics.Bitmap
import android.graphics.BitmapFactory
import android.util.Log
import androidx.test.ext.junit.runners.AndroidJUnit4
import androidx.test.platform.app.InstrumentationRegistry
import ir.hshvision.recognize.detection.*
import ir.hshvision.recognize.detection.models.*
import ir.hshvision.recognize.detection.modules.StandardPipelines
import ir.hshvision.recognize.detection.plates.*
import org.json.JSONArray
import org.junit.Assert.*
import org.junit.Test
import org.junit.runner.RunWith

@RunWith(AndroidJUnit4::class)
class PlateInferenceDeviceTest {
    private fun pixels(bitmap: Bitmap) = object : RgbImage {
        override val width = bitmap.width
        override val height = bitmap.height
        override fun rgb(x: Int, y: Int) = bitmap.getPixel(x,y)
    }
    @Test fun protectedOcrReadsKnownPersianPlateOnDevice() {
        val instrumentation = InstrumentationRegistry.getInstrumentation()
        val context = instrumentation.targetContext
        val bitmap = instrumentation.context.assets.open("iran-plate.jpg").use { BitmapFactory.decodeStream(it) }
        try {
            val spec = ModelCatalog.read(context.assets).require("plate-ocr-fa-lite")
            val labelsJson = context.assets.open("models/SH_ocr_fa_107_105.labels.json").bufferedReader().use { JSONArray(it.readText()) }
            val labels = (0 until labelsJson.length()).map { if (labelsJson.isNull(it)) null else labelsJson.getString(it) }
            OnnxModelSession(context.assets, spec, AndroidModelKeys(context)).use { reader ->
                val transform = TensorPreprocessor.write(pixels(bitmap), spec.preprocessing, reader.input)
                val read = reader.run { PlateDecoders.read(it.getValue(spec.outputs.single().name),spec.outputs.single().shape.last().toInt(),labels,transform) }
                assertNotNull("OCR did not produce eight valid glyphs; count=${read.glyphCount}", read.plate)
                assertTrue("OCR differs from the published reference", read.plate?.canonical == "44ط47118")
                assertTrue(read.confidence >= .65f)
            }
        } finally { bitmap.recycle() }
    }
    @Test fun completeVehiclePipelineLocalizesReadsConfirmsAndResolvesPlateOnDevice() {
        val instrumentation = InstrumentationRegistry.getInstrumentation()
        val context = instrumentation.targetContext
        val bitmap = instrumentation.context.assets.open("iran-car.jpg").use { BitmapFactory.decodeStream(it) }
        val image = pixels(bitmap)
        val settings = VehicleDetectionSettings(colorEnabled=false)
        var failureClass = "none"
        val session = DetectionSession(StandardPipelines.registry(context.assets,AndroidModelKeys(context)),
            settings.pipelinePlan(), onFailure={ failureClass=it.javaClass.simpleName })
        try {
            var accepted: DetectionSnapshot? = null
            val attempts = mutableListOf<String>()
            for (sequence in 1L..4L) {
                // Inference is synchronous; its actual duration already exceeds the admission interval.
                val outcome = session.process(DetectionFrame(FrameStamp(sequence,sequence*1_000_000_000,image.width,image.height), image))
                assertTrue("Pipeline failed: $failureClass", outcome is ProcessingOutcome.Result)
                val snapshot = (outcome as ProcessingOutcome.Result).snapshot
                val main = snapshot.detections.maxByOrNull { it.confidence }
                assertNotNull("Reference vehicle not detected", main)
                val plate = main?.supplements?.get("plate")
                attempts.add("track=${main?.trackId},ms=${snapshot.processingNanos/1_000_000},localized=${plate?.bounds != null},state=${plate?.state}")
                assertNotEquals("Plate stage failed", SupplementaryState.Failed, plate?.state)
                Log.i("RecognizeVehicleTest", "Plate reference frame=$sequence vehicles=${snapshot.detections.size} state=${plate?.state} ms=${snapshot.processingNanos/1_000_000}")
                if (plate?.state == SupplementaryState.Complete) { accepted=snapshot; break }
            }
            assertNotNull("Repeated reference plate was not accepted: ${attempts.joinToString("; ")}", accepted)
            val details = VehicleDetails.from(accepted)
            assertTrue("Reading differs from the published reference", IranianPlate.parse(details.plate.orEmpty())?.canonical == "32ج97151")
            assertEquals("سنندج", details.issuingPlace)
            val main = accepted!!.detections.maxBy { it.confidence }
            val bounds = main.supplements.getValue("plate").bounds
            assertNotNull("Fresh plate geometry missing", bounds)
            assertTrue(bounds!!.left >= main.bounds.left - 1 && bounds.right <= main.bounds.right + 1)
            assertTrue(bounds.top >= main.bounds.top - 1 && bounds.bottom <= main.bounds.bottom + 1)
        } finally { session.close(); bitmap.recycle() }
    }
    @Test fun bundledIssuingPlacesDisambiguateLettersAndRetainUnknowns() {
        val places = PlateIssuingPlaces.read(InstrumentationRegistry.getInstrumentation().targetContext.assets)
        fun plate(letter: String, code: String) = checkNotNull(IranianPlate.parse("12${letter}345${code}"))
        assertEquals("تهران", places.lookup(plate("ب","11")).name)
        assertEquals("رشت", places.lookup(plate("ب","46")).name)
        assertEquals("بندرانزلی", places.lookup(plate("ب","56")).name)
        assertEquals(PlacePrecision.Unknown, places.lookup(plate("ژ","11")).precision)
        assertEquals(PlacePrecision.Unknown, places.lookup(plate("ب","00")).precision)
    }
}
