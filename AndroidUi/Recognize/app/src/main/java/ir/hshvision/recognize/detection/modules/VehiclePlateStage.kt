package ir.hshvision.recognize.detection.modules

import ir.hshvision.recognize.detection.*
import ir.hshvision.recognize.detection.models.OnnxModelSession
import ir.hshvision.recognize.detection.plates.*

/** Vehicle → localized plate → glyphs → validated repeated read → registration place. */
class VehiclePlateStage(
    private val detector: OnnxModelSession,
    private val reader: OnnxModelSession,
    private val labels: List<String?>,
    private val places: PlateIssuingPlaces,
    private val clockNanos: () -> Long = System::nanoTime,
) : SupplementaryStage {
    private val evidence = PlateEvidence()
    override fun process(context: SupplementaryContext): SupplementaryResult {
        val now = clockNanos()
        val track = context.primary.trackId ?: return SupplementaryResult(SupplementaryState.Pending)
        if (!evidence.shouldRead(track, context.generation, now)) return result(evidence.accepted(track, context.generation, now), null)
        val vehicle = CroppedImage(context.frame.image, context.primary.bounds)
        val transform = TensorPreprocessor.write(vehicle, detector.spec.preprocessing, detector.input)
        val candidates = detector.run { outputs -> PlateDecoders.localize(checkNotNull(outputs[detector.spec.outputs.single().name]),
            detector.spec.outputs.single().shape.last().toInt(), transform) }.filter {
            val ratio = (it.bounds.right - it.bounds.left) / (it.bounds.bottom - it.bounds.top)
            ratio in 1.8f..8.5f
        }
        if (candidates.isEmpty() || candidates.size > 1 && candidates[1].confidence >= candidates[0].confidence * .85f)
            return result(evidence.accepted(track, context.generation, now), null)
        val selected = candidates.first()
        val sourceBounds = vehicle.sourceBounds(selected.bounds)
        val crop = CroppedImage(context.frame.image, sourceBounds, expansion = .02f)
        val glyphTransform = TensorPreprocessor.write(crop, reader.spec.preprocessing, reader.input)
        val read = reader.run { outputs -> PlateDecoders.read(checkNotNull(outputs[reader.spec.outputs.single().name]),
            reader.spec.outputs.single().shape.last().toInt(), labels, glyphTransform) }
        val accepted = evidence.observe(track, context.generation, context.frame.stamp.sequence, read, now)
        return result(accepted, sourceBounds)
    }

    private fun result(accepted: Pair<IranianPlate, Float>?, bounds: DetectionBox?): SupplementaryResult {
        if (accepted == null) return SupplementaryResult(SupplementaryState.Pending, bounds = bounds)
        val (plate, confidence) = accepted
        val place = places.lookup(plate)
        val attributes = mutableMapOf("text" to DetectionAttribute(plate.display, confidence, Decision.Accepted),
            "regionCode" to DetectionAttribute(plate.regionCode, confidence, Decision.Accepted))
        place.name?.let { attributes["issuingPlace"] = DetectionAttribute(it, confidence, Decision.Accepted) }
        attributes["placePrecision"] = DetectionAttribute(place.precision.name, confidence, Decision.Accepted)
        return SupplementaryResult(SupplementaryState.Complete, attributes, bounds)
    }
    override fun close() { try { detector.close() } finally { reader.close(); evidence.clear() } }
}
