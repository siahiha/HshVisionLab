package ir.hshvision.recognize.detection.plates

data class IranianPlate(val prefix: String, val letter: String, val serial: String, val regionCode: String) {
    val canonical: String get() = prefix + letter + serial + regionCode
    val display: String get() = canonical.map { if (it in '0'..'9') ('۰'.code + (it - '0')).toChar() else it }.joinToString("")
    companion object {
        private val pattern = Regex("^([0-9]{2})([ابجدرسصطعقلمونهیتپثژفکگشظز])([0-9]{3})([0-9]{2})$")
        fun parse(value: String): IranianPlate? {
            val normalized = buildString {
                value.forEach { ch ->
                    when (ch) {
                        in '۰'..'۹' -> append(('0'.code + (ch - '۰')).toChar())
                        in '٠'..'٩' -> append(('0'.code + (ch - '٠')).toChar())
                        'ي' -> append('ی')
                        'ك' -> append('ک')
                        'ھ' -> append('ه')
                        ' ', '\t', '\n', '\r', '-', '|', '\u200c', '\u200d', '\u200e', '\u200f', '\u202a', '\u202b', '\u202c', '\u2066', '\u2067', '\u2069' -> Unit
                        else -> append(ch)
                    }
                }
            }
            val match = pattern.matchEntire(normalized) ?: return null
            return IranianPlate(match.groupValues[1], match.groupValues[2], match.groupValues[3], match.groupValues[4])
        }
    }
}
