package ir.hshvision.recognize.detection.plates

import ir.hshvision.recognize.detection.DetectionBox
import ir.hshvision.recognize.detection.ImageTransform
import java.nio.FloatBuffer
import java.util.PriorityQueue

data class PlateBox(val bounds: DetectionBox, val confidence: Float)
data class PlateRead(val plate: IranianPlate?, val confidence: Float, val minimumGlyphConfidence: Float, val glyphCount: Int)

/** Fixed [1,5,anchors] localization and [1,38,anchors] OCR contracts from the parent's SH exports. */
object PlateDecoders {
    fun localize(data: FloatBuffer, anchors: Int, transform: ImageTransform, confidence: Float = .4f): List<PlateBox> {
        require(anchors > 0 && data.remaining() == anchors * 5)
        val offset = data.position()
        val candidates = PriorityQueue<PlateBox>(compareBy { it.confidence })
        for (index in 0 until anchors) {
            val score = data.get(offset + anchors * 4 + index)
            if (!score.isFinite() || score < confidence || score > 1) continue
            val cx = data.get(offset + index); val cy = data.get(offset + anchors + index)
            val width = data.get(offset + anchors * 2 + index); val height = data.get(offset + anchors * 3 + index)
            if (width <= 0 || height <= 0) continue
            val box = transform.sourceBox(cx - width / 2, cy - height / 2, cx + width / 2, cy + height / 2) ?: continue
            if (box.right - box.left < 12 || box.bottom - box.top < 6) continue
            if (candidates.size == 128) {
                if (score <= checkNotNull(candidates.peek()).confidence) continue
                candidates.poll()
            }
            candidates.add(PlateBox(box, score))
        }
        val kept = mutableListOf<PlateBox>()
        for (candidate in candidates.sortedByDescending { it.confidence }) {
            if (kept.none { it.bounds.iou(candidate.bounds) > .45f }) kept.add(candidate)
            if (kept.size == 4) break
        }
        return kept
    }

    private data class Glyph(val bounds: DetectionBox, val confidence: Float, val label: String?)
    fun read(data: FloatBuffer, anchors: Int, labels: List<String?>, transform: ImageTransform, cutoff: Float = .45f): PlateRead {
        require(labels.size == 34 && anchors > 0 && data.remaining() == anchors * (labels.size + 4))
        val offset = data.position()
        val candidates = PriorityQueue<Glyph>(compareBy<Glyph> { it.confidence }.thenBy { it.label.isNullOrBlank() })
        for (index in 0 until anchors) {
            var best = -1; var score = 0f
            for (classId in labels.indices) {
                val value = data.get(offset + (classId + 4) * anchors + index)
                if (value.isFinite() && value in 0f..1f && value > score) { best = classId; score = value }
            }
            if (best < 0 || score < cutoff) continue
            val cx = data.get(offset + index); val cy = data.get(offset + anchors + index)
            val width = data.get(offset + anchors * 2 + index); val height = data.get(offset + anchors * 3 + index)
            if (width <= 0 || height <= 0) continue
            val box = transform.sourceBox(cx - width / 2, cy - height / 2, cx + width / 2, cy + height / 2) ?: continue
            if (candidates.size == 256) {
                if (score < checkNotNull(candidates.peek()).confidence) continue
                candidates.poll()
            }
            candidates.add(Glyph(box, score, labels[best]))
        }
        val selected = mutableListOf<Glyph>()
        for (candidate in candidates.sortedByDescending { it.confidence }) {
            if (selected.none { it.bounds.iou(candidate.bounds) > .5f || enclosedLetterDot(candidate, it) }) selected.add(candidate)
        }
        // Unknown/extra glyph evidence vetoes acceptance rather than guessing a plausible eight-character string.
        if (selected.size != 8 || selected.any { it.label.isNullOrBlank() }) return PlateRead(null, 0f, 0f, selected.size)
        selected.sortBy { (it.bounds.left + it.bounds.right) / 2 }
        val plate = IranianPlate.parse(selected.joinToString("") { checkNotNull(it.label) })
        return PlateRead(plate, selected.map { it.confidence }.average().toFloat(), selected.minOf { it.confidence }, selected.size)
    }

    // The exported model can also report the dot inside ج as a tiny zero. It has low IoU
    // with the enclosing letter, so ordinary NMS misses it. Only a weaker, fully enclosed
    // zero fragment is suppressed; unknown, adjacent and other extra glyphs still veto.
    private fun enclosedLetterDot(candidate: Glyph, letter: Glyph): Boolean {
        if (candidate.label != "0" && candidate.label != "۰" && candidate.label != "٠") return false
        if (letter.label?.singleOrNull()?.let { it in 'ا'..'ی' } != true) return false
        val small = candidate.bounds; val large = letter.bounds
        return candidate.confidence <= letter.confidence && small.area <= large.area * .5f &&
            small.bottom - small.top <= (large.bottom - large.top) * .6f &&
            small.left >= large.left && small.top >= large.top && small.right <= large.right && small.bottom <= large.bottom
    }
}
