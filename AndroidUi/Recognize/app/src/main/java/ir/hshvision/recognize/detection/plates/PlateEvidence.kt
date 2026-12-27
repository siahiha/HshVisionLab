package ir.hshvision.recognize.detection.plates

/** At most 64 tiny metadata records; no image, glyph buffer or native output is retained. */
class PlateEvidence {
    private data class Entry(var lastSeen: Long, var lastAttempt: Long? = null, var candidate: String? = null,
        var matches: Int = 0, var lastSequence: Long = -1, var accepted: IranianPlate? = null,
        var acceptedAt: Long = 0, var confidence: Float = 0f, var lastEvidenceAt: Long = 0)
    private val tracks = linkedMapOf<Long, Entry>()
    private var generation: Long? = null
    private fun entry(track: Long, epoch: Long, now: Long): Entry {
        if (generation != epoch) { tracks.clear(); generation = epoch }
        tracks.entries.removeAll { now - it.value.lastSeen >= 5_000_000_000 }
        val result = tracks[track] ?: run {
            if (tracks.size >= 64) tracks.remove(tracks.entries.minBy { it.value.lastSeen }.key)
            Entry(now).also { tracks[track] = it }
        }
        result.lastSeen = now
        return result
    }
    fun shouldRead(track: Long, epoch: Long, now: Long): Boolean {
        val state = entry(track, epoch, now)
        val interval = if (state.accepted != null) 1_500_000_000 else 600_000_000
        if (state.lastAttempt?.let { now - it < interval } == true) return false
        state.lastAttempt = now
        return true
    }
    fun observe(track: Long, epoch: Long, sequence: Long, read: PlateRead, now: Long): Pair<IranianPlate, Float>? {
        val state = entry(track, epoch, now)
        val plate = read.plate
        if (now - state.lastEvidenceAt > 2_500_000_000) { state.candidate = null; state.matches = 0 }
        if (plate != null && read.confidence >= .65f && read.minimumGlyphConfidence >= .45f && sequence != state.lastSequence) {
            state.lastSequence = sequence
            state.lastEvidenceAt = now
            if (state.candidate == plate.canonical) state.matches = (state.matches + 1).coerceAtMost(2) else {
                state.candidate = plate.canonical; state.matches = 1; state.accepted = null
            }
            if (state.matches >= 2) { state.accepted = plate; state.acceptedAt = now; state.confidence = read.confidence }
        } else if (plate == null || read.confidence < .65f || read.minimumGlyphConfidence < .45f) {
            state.candidate = null; state.matches = 0
        }
        return accepted(track, epoch, now)
    }
    fun accepted(track: Long, epoch: Long, now: Long): Pair<IranianPlate, Float>? {
        val state = entry(track, epoch, now)
        if (now - state.acceptedAt > 3_000_000_000) state.accepted = null
        return state.accepted?.let { it to state.confidence }
    }
    fun clear() { tracks.clear() }
}
