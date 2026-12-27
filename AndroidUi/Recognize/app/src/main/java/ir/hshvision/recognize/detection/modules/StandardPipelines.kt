package ir.hshvision.recognize.detection.modules

import android.content.res.AssetManager
import ir.hshvision.recognize.detection.*
import ir.hshvision.recognize.detection.models.ModelCatalog
import ir.hshvision.recognize.detection.models.ModelKeyProvider
import ir.hshvision.recognize.detection.models.OnnxModelSession
import ir.hshvision.recognize.detection.plates.PlateIssuingPlaces
import org.json.JSONArray

object StandardPipelines {
    val vehicleLocalization = PipelinePlan("vehicle.localization", PrimaryDetectionPlan(AnalysisKind.Vehicle, listOf("vehicle.detect", "objects.track")))
    val personLocalization = PipelinePlan("person.localization", PrimaryDetectionPlan(AnalysisKind.Person, listOf("person.detect", "objects.track")))

    val vehicleRecognition = vehicleLocalization.copy(id = "vehicle.recognition", supplements = listOf(
        SupplementaryPlan("plate", "vehicle.plate"), SupplementaryPlan("color", "vehicle.color"),
    ))

    fun registry(assets: AssetManager, keys: ModelKeyProvider, confidenceThreshold: Float = .4f): ProcessingRegistry {
        require(confidenceThreshold.isFinite() && confidenceThreshold > 0 && confidenceThreshold <= 1)
        val catalog by lazy(LazyThreadSafetyMode.NONE) { ModelCatalog.read(assets) }
        fun detector(target: ObjectTarget): ProcessingStage = YoloxDetectionStage(
            OnnxModelSession(assets, catalog.require("vehicle-detector-lite"), keys), target, confidenceThreshold)
        return ProcessingRegistry(mapOf(
            "vehicle.detect" to { detector(ObjectTarget.Vehicles) },
            "person.detect" to { detector(ObjectTarget.People) },
            // Includes the previous frame's supplementary inference on slower mobile CPUs.
            // Tracking stores metadata only; missing geometry is never replayed to the preview.
            "objects.track" to { BoundedTracker(timeoutNanos = 3_000_000_000) },
        ), supplementaryFactories = mapOf(
            "vehicle.plate" to {
                val labelsJson = assets.open("models/SH_ocr_fa_107_105.labels.json").bufferedReader().use { JSONArray(it.readText()) }
                val labels = (0 until labelsJson.length()).map { if (labelsJson.isNull(it)) null else labelsJson.getString(it) }
                val places = PlateIssuingPlaces.read(assets)
                val detector = OnnxModelSession(assets, catalog.require("plate-detector-lite"), keys)
                try { VehiclePlateStage(detector, OnnxModelSession(assets, catalog.require("plate-ocr-fa-lite"), keys), labels, places) }
                catch (failure: Exception) { detector.close(); throw failure }
            },
            "vehicle.color" to { VehicleColorStage(OnnxModelSession(assets, catalog.require("vehicle-color-lite"), keys)) },
        ))
    }
}
