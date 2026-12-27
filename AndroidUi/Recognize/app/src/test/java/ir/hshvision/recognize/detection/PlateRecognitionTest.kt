package ir.hshvision.recognize.detection

import ir.hshvision.recognize.detection.plates.*
import java.nio.FloatBuffer
import org.junit.Assert.*
import org.junit.Test

class PlateRecognitionTest {
    private val labels: List<String?> = (0..9).map { it.toString() } + listOf("ب") + List(23) { null }
    private val transform = ImageTransform(384, 128, 1f, 1f, 0, 0)
    private val sample = checkNotNull(IranianPlate.parse("12ب34511"))
    private fun glyphs(ids: List<Int>, duplicate: Boolean = false): FloatBuffer {
        val count = ids.size + if (duplicate) 1 else 0
        val data = FloatBuffer.allocate(count * 38)
        for (i in ids.indices) {
            data.put(i, 20f + i * 36); data.put(count + i, 64f)
            data.put(count * 2 + i, 24f); data.put(count * 3 + i, 70f)
            data.put(count * (4 + ids[i]) + i, .95f)
        }
        if (duplicate) {
            val i = count - 1
            data.put(i, 20f); data.put(count + i, 64f)
            data.put(count * 2 + i, 24f); data.put(count * 3 + i, 70f)
            data.put(count * 5 + i, .8f)
        }
        return data
    }
    @Test fun `normalizes both digit alphabets and preserves the physical plate order`() {
        assertEquals(sample, IranianPlate.parse("\u2066۱۲ ب ٣٤٥ | ۱۱\u2069"))
        assertEquals("۱۲ب۳۴۵۱۱", sample.display)
        assertEquals("11", sample.regionCode)
        for (invalid in listOf("12ب3451", "12ب345111", "123ب4511", "12A34511", "ب1234511"))
            assertNull(IranianPlate.parse(invalid))
    }
    @Test fun `OCR uses channel major classes and suppresses duplicate boxes`() {
        val ids = listOf(1, 2, 10, 3, 4, 5, 1, 1)
        assertEquals(sample, PlateDecoders.read(glyphs(ids, duplicate = true), 9, labels, transform).plate)
    }
    @Test fun `unknown extra missing and misplaced glyphs cannot create a valid read`() {
        for (ids in listOf(listOf(1,2,11,3,4,5,1,1), listOf(1,2,10,3,4,5,1,1,2),
            listOf(1,2,10,3,4,5,1), listOf(1,10,2,3,4,5,1,1))) {
            assertNull(PlateDecoders.read(glyphs(ids), ids.size, labels, transform).plate)
        }
    }
    @Test fun `weaker zero fragment fully inside a Persian letter is not an extra character`() {
        val data = glyphs(listOf(1,2,10,3,4,5,1,1,0))
        data.put(8,92f); data.put(9+8,64f)
        data.put(18+8,8f); data.put(27+8,12f)
        data.put(36+8,.9f)
        assertEquals(sample,PlateDecoders.read(data,9,labels,transform).plate)
        // A small zero outside the letter cannot be discarded to manufacture a valid plate.
        data.put(8,340f)
        assertNull(PlateDecoders.read(data,9,labels,transform).plate)
    }
    @Test fun `localizer maps rectangular stretched input to the vehicle and rejects nonfinite output`() {
        val data = FloatBuffer.wrap(floatArrayOf(208f, 208f, Float.NaN, 176f,176f,176f,
            208f,208f,208f, 88f,88f,88f, .9f,.8f,.99f))
        val boxes = PlateDecoders.localize(data, 3, ImageTransform(832, 176, 2f, .5f, 0, 0))
        assertEquals(1, boxes.size)
        assertEquals(DetectionBox(208f,66f,624f,110f), boxes.single().bounds)
    }
    @Test fun `crop borrows pixels and maps plate geometry back to source coordinates`() {
        val image = object : RgbImage {
            override val width = 100; override val height = 50
            override fun rgb(x: Int, y: Int) = x + y * 100
        }
        val crop = CroppedImage(image, DetectionBox(20.5f,10.5f,60.2f,30.2f))
        assertEquals(41, crop.width); assertEquals(21, crop.height)
        assertEquals(1020, crop.rgb(0,0))
        assertEquals(DetectionBox(21f,12f,30f,15f), crop.sourceBounds(DetectionBox(1f,2f,10f,5f)))
    }
    @Test fun `registration needs region and letter and falls back conservatively for shared assignments`() {
        val places = PlateIssuingPlaces(listOf(
            PlatePlaceAssignment("11","ب","تهران","تهران"),
            PlatePlaceAssignment("11","ج","مثال","شهر اول"),
            PlatePlaceAssignment("11","ج","مثال","شهر دوم"),
            PlatePlaceAssignment("11","د","مثال","شهر اول", true),
            PlatePlaceAssignment("11","س","استان اول","شهر اول"),
            PlatePlaceAssignment("11","س","استان دوم","شهر دوم"),
        ))
        assertEquals(IssuingPlace("تهران",PlacePrecision.City), places.lookup(sample))
        assertEquals(IssuingPlace("استان مثال",PlacePrecision.Province), places.lookup(sample.copy(letter="ج")))
        assertEquals(PlacePrecision.Province, places.lookup(sample.copy(letter="د")).precision)
        assertEquals(IssuingPlace(null,PlacePrecision.Shared), places.lookup(sample.copy(letter="س")))
        assertEquals(IssuingPlace(null,PlacePrecision.Unknown), places.lookup(sample.copy(regionCode="12")))
    }
    @Test fun `acceptance requires independent consistent reads and expires across time tracks and sessions`() {
        val evidence = PlateEvidence()
        val read = PlateRead(sample,.9f,.8f,8)
        assertNull(evidence.observe(1,1,1,read,0))
        assertNull(evidence.observe(1,1,1,read,700_000_000))
        assertEquals(sample, evidence.observe(1,1,2,read,800_000_000)?.first)
        assertNull(evidence.accepted(2,1,900_000_000))
        assertNull(evidence.accepted(1,1,3_800_000_001))
        assertNull(evidence.observe(1,2,3,read,4_000_000_000))
        assertNull(evidence.observe(1,2,4,read.copy(plate=sample.copy(prefix="13")),4_700_000_000))
        assertNull(evidence.observe(1,2,5,read.copy(confidence=.5f),5_400_000_000))
        assertNull(evidence.observe(1,2,6,read,6_100_000_000))
    }
    @Test fun `OCR attempts are throttled independently for each tracked vehicle`() {
        val evidence = PlateEvidence()
        assertTrue(evidence.shouldRead(1,1,0))
        assertFalse(evidence.shouldRead(1,1,599_999_999))
        assertTrue(evidence.shouldRead(2,1,1))
        assertTrue(evidence.shouldRead(1,1,600_000_000))
        assertTrue(evidence.shouldRead(1,2,600_000_001))
    }
}
