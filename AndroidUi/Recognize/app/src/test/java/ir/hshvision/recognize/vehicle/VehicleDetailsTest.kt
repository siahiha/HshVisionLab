package ir.hshvision.recognize.vehicle

import ir.hshvision.recognize.detection.*
import org.junit.Assert.*
import org.junit.Test

class VehicleDetailsTest {
    private fun vehicle(id: Long, confidence: Float, text: String, state: SupplementaryState = SupplementaryState.Complete,
        decision: Decision = Decision.Accepted) = AnalysisDetection(AnalysisKind.Vehicle, "vehicle.car", confidence,
        DetectionBox(0f, 0f, 30f, 30f), trackId = id, supplements = mapOf(
            "plate" to SupplementaryResult(state, mapOf("text" to DetectionAttribute(text, .9f, decision))),
            "color" to SupplementaryResult(SupplementaryState.Complete, mapOf("name" to DetectionAttribute("White", .9f, Decision.Accepted))),
        ))
    private fun snapshot(vararg vehicles: AnalysisDetection) = DetectionSnapshot(1, FrameStamp(1, 0, 100, 100), vehicles.toList(), 0, 0)

    @Test fun `missing data stays empty instead of displaying invented vehicle details`() {
        assertEquals(VehicleDetails(), VehicleDetails.from(null))
        assertEquals(VehicleDetails(), VehicleDetails.from(snapshot()))
    }
    @Test fun `panel shows supplements belonging to the selected highest confidence vehicle`() {
        val result = VehicleDetails.from(snapshot(vehicle(1, .7f, "sample-A"), vehicle(2, .95f, "sample-B")))
        assertEquals(2, result.vehicleCount)
        assertEquals("sample-B", result.plate)
        assertEquals(VehicleType.Car, result.type)
        assertEquals(VehicleColor.White, result.color)
    }
    @Test fun `pending or rejected plate readings are not presented as recognized plates`() {
        assertNull(VehicleDetails.from(snapshot(vehicle(1, .9f, "sample", SupplementaryState.Pending))).plate)
        assertNull(VehicleDetails.from(snapshot(vehicle(1, .9f, "sample", decision = Decision.Rejected))).plate)
    }
    @Test fun `place belongs to the selected car and requires its accepted plate text`() {
        fun withPlace(main: AnalysisDetection, name: String) = main.copy(supplements = main.supplements +
            ("plate" to main.supplements.getValue("plate").let { it.copy(attributes = it.attributes +
                ("issuingPlace" to DetectionAttribute(name,.9f,Decision.Accepted))) }))
        val first = withPlace(vehicle(1,.7f,"12ب34511"),"تهران")
        val second = withPlace(vehicle(2,.9f,"12ب34546"),"رشت")
        assertEquals("رشت",VehicleDetails.from(snapshot(first,second)).issuingPlace)
        assertNull(VehicleDetails.from(snapshot(withPlace(vehicle(1,.9f,"sample",decision=Decision.Rejected),"تهران"))).issuingPlace)
        assertNull(VehicleDetails.from(snapshot(withPlace(vehicle(1,.9f,"sample",SupplementaryState.Pending),"تهران"))).issuingPlace)
    }
    @Test fun `saved choices shape main and supplementary pipeline roles`() {
        val settings = VehicleDetectionSettings(minimumConfidence = .6f, maxFps = 12, plateEnabled = false)
        val plan = settings.pipelinePlan()
        assertEquals(AnalysisKind.Vehicle, plan.primary.kind)
        assertEquals(12, plan.maxFps)
        assertFalse(plan.supplements.single { it.id == "plate" }.enabled)
        assertTrue(plan.supplements.single { it.id == "color" }.enabled)
    }
    @Test fun `invalid detection settings are rejected`() {
        assertThrows(IllegalArgumentException::class.java) { VehicleDetectionSettings(minimumConfidence = Float.NaN) }
        assertThrows(IllegalArgumentException::class.java) { VehicleDetectionSettings(maxFps = 31) }
    }
}
