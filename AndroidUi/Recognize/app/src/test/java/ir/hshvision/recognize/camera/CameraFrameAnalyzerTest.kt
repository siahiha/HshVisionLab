package ir.hshvision.recognize.camera

import androidx.camera.core.ImageProxy
import java.lang.reflect.Proxy
import java.util.concurrent.CountDownLatch
import java.util.concurrent.Executors
import java.util.concurrent.TimeUnit
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertSame
import org.junit.Assert.assertThrows
import org.junit.Assert.assertTrue
import org.junit.Test

class CameraFrameAnalyzerTest {
    @Test
    fun `original frame remains open during delivery and is released on return`() {
        val frame = TestFrame()
        var delivered = false
        val analyzer = CameraFrameAnalyzer(onFrame = { image ->
            assertSame(frame.image, image)
            assertEquals(640, image.width)
            assertEquals(0, frame.closeCount)
            delivered = true
        }, onFailure = { throw AssertionError(it) })

        analyzer.analyze(frame.image)

        assertTrue(delivered)
        assertEquals(1, frame.closeCount)
    }

    @Test
    fun `consumer failure releases frames and reports only once`() {
        val first = TestFrame()
        val latest = TestFrame()
        var failures = 0
        var deliveries = 0
        val analyzer = CameraFrameAnalyzer(onFrame = {
            deliveries++
            throw IllegalStateException("test consumer failure")
        }, onFailure = { failures++ })

        analyzer.analyze(first.image)
        analyzer.analyze(latest.image)

        assertEquals(1, deliveries)
        assertEquals(1, failures)
        assertEquals(1, first.closeCount)
        assertEquals(1, latest.closeCount)
    }

    @Test
    fun `frame already scheduled when page closes is released without delivery`() {
        val frame = TestFrame()
        var delivered = false
        val analyzer = CameraFrameAnalyzer(onFrame = { delivered = true }, onFailure = { throw AssertionError(it) })

        analyzer.close()
        analyzer.close()
        analyzer.analyze(frame.image)

        assertFalse(delivered)
        assertEquals(1, frame.closeCount)
    }

    @Test
    fun `closing during an active consumer lets its frame finish and rejects the next frame`() {
        val active = TestFrame()
        val next = TestFrame()
        val entered = CountDownLatch(1)
        val finish = CountDownLatch(1)
        val executor = Executors.newSingleThreadExecutor()
        var deliveries = 0
        val analyzer = CameraFrameAnalyzer(onFrame = {
            deliveries++
            entered.countDown()
            check(finish.await(5, TimeUnit.SECONDS))
            assertEquals(0, active.closeCount)
        }, onFailure = { throw AssertionError(it) })

        try {
            val running = executor.submit { analyzer.analyze(active.image) }
            assertTrue(entered.await(5, TimeUnit.SECONDS))
            analyzer.close()
            finish.countDown()
            running.get(5, TimeUnit.SECONDS)
            analyzer.analyze(next.image)
            assertEquals(1, deliveries)
            assertEquals(1, active.closeCount)
            assertEquals(1, next.closeCount)
        } finally {
            finish.countDown()
            executor.shutdownNow()
        }
    }

    @Test
    fun `error reporting failure cannot leak an image`() {
        val frame = TestFrame()
        val analyzer = CameraFrameAnalyzer(onFrame = { throw IllegalArgumentException() },
            onFailure = { throw IllegalStateException("test error handler failure") })

        assertThrows(IllegalStateException::class.java) { analyzer.analyze(frame.image) }
        assertEquals(1, frame.closeCount)
    }

    private class TestFrame {
        var closeCount = 0
            private set
        val image = Proxy.newProxyInstance(ImageProxy::class.java.classLoader, arrayOf(ImageProxy::class.java)) { _, method, _ ->
            when (method.name) {
                "close" -> { closeCount++; null }
                "getWidth" -> 640
                else -> throw UnsupportedOperationException(method.name)
            }
        } as ImageProxy
    }
}
