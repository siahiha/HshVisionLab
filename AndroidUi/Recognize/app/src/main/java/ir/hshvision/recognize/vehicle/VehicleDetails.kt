package ir.hshvision.recognize.vehicle

import ir.hshvision.recognize.detection.*

enum class VehicleType { Car, Bus, Truck }
enum class VehicleColor { White, SilverGray, Yellow, Red, Green, Blue, Black, Orange, Gold, Brown }

/** Reads only the chosen main vehicle and the enrichment attached to that same vehicle. */
data class VehicleDetails(
    val vehicleCount: Int = 0,
    val type: VehicleType? = null,
    val confidence: Float? = null,
    val plate: String? = null,
    val color: VehicleColor? = null,
    val issuingPlace: String? = null,
) {
    companion object {
        fun from(snapshot: DetectionSnapshot?): VehicleDetails {
            val vehicles = snapshot?.detections.orEmpty().filter { it.kind == AnalysisKind.Vehicle }
            val primary = vehicles.maxByOrNull { it.confidence } ?: return VehicleDetails()
            fun accepted(supplement: String, key: String): String? {
                val result = primary.supplements[supplement] ?: return null
                if (result.state != SupplementaryState.Complete) return null
                return result.attributes[key]?.takeIf { it.decision == Decision.Accepted }?.value?.takeIf { it.isNotBlank() }
            }
            val plate = accepted("plate", "text")
            return VehicleDetails(vehicles.size, when (primary.classId) {
                "vehicle.car" -> VehicleType.Car
                "vehicle.bus" -> VehicleType.Bus
                "vehicle.truck" -> VehicleType.Truck
                else -> null
            }, primary.confidence, plate, accepted("color", "name")?.let { name ->
                VehicleColor.entries.firstOrNull { it.name == name }
            }, if (plate != null) accepted("plate", "issuingPlace") else null)
        }
    }
}
