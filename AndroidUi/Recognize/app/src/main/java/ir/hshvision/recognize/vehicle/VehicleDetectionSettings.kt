package ir.hshvision.recognize.vehicle

import android.content.Context
import ir.hshvision.recognize.detection.PipelinePlan
import ir.hshvision.recognize.detection.modules.StandardPipelines

data class VehicleDetectionSettings(
    val minimumConfidence: Float = .4f,
    val maxFps: Int = 8,
    val plateEnabled: Boolean = true,
    val colorEnabled: Boolean = true,
) {
    init { require(minimumConfidence.isFinite() && minimumConfidence in .1f.. .95f && maxFps in 1..30) }
    fun pipelinePlan(): PipelinePlan = StandardPipelines.vehicleRecognition.copy(maxFps = maxFps, maxSupplementaryObjects = 1,
        supplements = StandardPipelines.vehicleRecognition.supplements.map {
            it.copy(enabled = when (it.id) { "plate" -> plateEnabled; "color" -> colorEnabled; else -> it.enabled })
        })
}

internal class VehicleDetectionSettingsStore(context: Context) {
    private val preferences = context.applicationContext.getSharedPreferences("vehicle-detection", Context.MODE_PRIVATE)
    fun read(): VehicleDetectionSettings = runCatching {
        VehicleDetectionSettings(preferences.getFloat("minimum-confidence", .4f), preferences.getInt("max-fps", 8),
            preferences.getBoolean("plate-enabled", true), preferences.getBoolean("color-enabled", true))
    }.getOrDefault(VehicleDetectionSettings())
    fun save(settings: VehicleDetectionSettings) {
        preferences.edit().putFloat("minimum-confidence", settings.minimumConfidence).putInt("max-fps", settings.maxFps)
            .putBoolean("plate-enabled", settings.plateEnabled).putBoolean("color-enabled", settings.colorEnabled).apply()
    }
}
