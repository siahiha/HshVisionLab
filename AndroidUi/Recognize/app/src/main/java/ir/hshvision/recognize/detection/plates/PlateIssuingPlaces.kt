package ir.hshvision.recognize.detection.plates

import android.content.res.AssetManager
import org.json.JSONObject

enum class PlacePrecision { City, Province, Shared, Unknown }
data class IssuingPlace(val name: String?, val precision: PlacePrecision)
data class PlatePlaceAssignment(val code: String, val letter: String, val province: String, val area: String, val uncertain: Boolean = false)

/** Offline registration-place lookup, not a vehicle's current location or an owner lookup. */
class PlateIssuingPlaces(assignments: List<PlatePlaceAssignment>) {
    private val byIdentity = assignments.groupBy { it.code to it.letter }
    fun lookup(plate: IranianPlate): IssuingPlace {
        val entries = byIdentity[plate.regionCode to plate.letter].orEmpty()
        if (entries.isEmpty()) return IssuingPlace(null, PlacePrecision.Unknown)
        val cities = entries.map { it.area }.distinct()
        val provinces = entries.map { it.province }.distinct()
        if (cities.size == 1 && provinces.size == 1 && entries.none { it.uncertain }) return IssuingPlace(cities.single(), PlacePrecision.City)
        if (provinces.size == 1) return IssuingPlace("استان ${provinces.single()}", PlacePrecision.Province)
        return IssuingPlace(null, PlacePrecision.Shared)
    }
    companion object {
        fun read(assets: AssetManager): PlateIssuingPlaces {
            val json = assets.open("plates/issuing-places.json").bufferedReader().use { JSONObject(it.readText()) }
            require(json.getInt("schemaVersion") == 1)
            val entries = json.getJSONArray("entries")
            require(entries.length() in 1..4096)
            val assignments = mutableListOf<PlatePlaceAssignment>()
            for (index in 0 until entries.length()) {
                val entry = entries.getJSONObject(index)
                val places = entry.getJSONArray("places")
                require(places.length() in 1..32)
                for (p in 0 until places.length()) {
                    val place = places.getJSONObject(p)
                    val province = place.getString("province"); val area = place.getString("area")
                    require(province.length in 1..64 && area.length in 1..96)
                    assignments.add(PlatePlaceAssignment(entry.getString("code"), entry.getString("letter"),
                        province, area, entry.getBoolean("uncertain")))
                }
            }
            return PlateIssuingPlaces(assignments)
        }
    }
}
