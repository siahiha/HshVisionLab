package ir.hshvision.recognize.detection

import java.nio.ByteBuffer
import java.nio.FloatBuffer
import org.junit.Assert.*
import org.junit.Test

class PreprocessingTest {
    private fun image(w: Int = 2, h: Int = 1) = object : RgbImage {
        override val width = w; override val height = h
        override fun rgb(x: Int, y: Int) = if (x == 0) 0xFF0000 else 0x0000FF
    }
    @Test fun `NCHW ordering and normalization follow individual model contracts`() {
        val rgb = FloatBuffer.allocate(6)
        TensorPreprocessor.write(image(), TensorContract(2, 1, ColorOrder.RGB, ResizeMode.Stretch, 1f / 255), rgb)
        assertArrayEquals(floatArrayOf(1f, 0f, 0f, 0f, 0f, 1f), rgb.array(), .0001f)
        val bgr = FloatBuffer.allocate(6)
        TensorPreprocessor.write(image(), TensorContract(2, 1, ColorOrder.BGR, ResizeMode.Stretch), bgr)
        assertArrayEquals(floatArrayOf(0f, 255f, 0f, 0f, 255f, 0f), bgr.array(), .001f)
    }
    @Test fun `top-left letterbox and centered letterbox have distinct reversible coordinates`() {
        val target = FloatBuffer.allocate(4 * 4 * 3)
        val top = TensorPreprocessor.write(image(), TensorContract(4, 4, ColorOrder.BGR, ResizeMode.TopLeftLetterbox), target)
        assertEquals(114f, target.get(12), .001f)
        assertEquals(0, top.padY)
        assertEquals(DetectionBox(0f, 0f, 2f, 1f), top.sourceBox(0f, 0f, 4f, 2f))
        val center = TensorPreprocessor.write(image(), TensorContract(4, 4, ColorOrder.BGR, ResizeMode.CenterLetterbox), target)
        assertEquals(1, center.padY)
        assertEquals(DetectionBox(0f, 0f, 2f, 1f), center.sourceBox(0f, 1f, 4f, 3f))
    }
    @Test fun `stretch uses different axis scales and clips boxes to source`() {
        val transform = TensorPreprocessor.write(image(), TensorContract(4, 4, ColorOrder.RGB, ResizeMode.Stretch), FloatBuffer.allocate(48))
        assertEquals(.5f, transform.scaleX, .001f); assertEquals(.25f, transform.scaleY, .001f)
        assertEquals(DetectionBox(0f, 0f, 2f, 1f), transform.sourceBox(-10f, -10f, 10f, 10f))
        assertNull(transform.sourceBox(Float.NaN, 0f, 1f, 1f))
    }
    @Test fun `padded and interleaved YUV planes preserve their buffer positions`() {
        val y = ByteBuffer.wrap(byteArrayOf(9, 16, -21, 99, 99, 16, -21, 99, 99)).apply { position(1) }
        val uv = ByteBuffer.wrap(byteArrayOf(9, -128, 22)).apply { position(1) }
        val pixels = Yuv420Image(2, 2, Yuv420Image.Plane(y, 4, 1), Yuv420Image.Plane(uv, 2, 2), Yuv420Image.Plane(uv, 2, 2))
        assertEquals(0, pixels.rgb(0, 0)); assertEquals(0xFFFFFF, pixels.rgb(1, 0))
        assertEquals(0xFFFFFF, pixels.rgb(1, 1))
        assertEquals(1, y.position()); assertEquals(1, uv.position())
    }
    @Test fun `crop and clockwise rotation are applied before model sampling`() {
        val luma = ByteBuffer.wrap(byteArrayOf(16, 16, -21, 16, 16, 16, -21, 16))
        val chroma = ByteBuffer.wrap(byteArrayOf(-128, -128))
        val pixels = Yuv420Image(4, 2, Yuv420Image.Plane(luma, 4, 1), Yuv420Image.Plane(chroma, 2, 1),
            Yuv420Image.Plane(chroma, 2, 1), cropLeft = 1, cropTop = 0, cropWidth = 2, cropHeight = 2, rotationDegrees = 90)
        assertEquals(0, pixels.rgb(0, 0)); assertEquals(0xFFFFFF, pixels.rgb(0, 1))
        assertEquals(0, pixels.rgb(1, 0)); assertEquals(0xFFFFFF, pixels.rgb(1, 1))
    }
}
