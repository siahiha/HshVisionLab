package ir.hshvision.recognize.detection.models

import android.content.res.AssetManager
import ai.onnxruntime.OnnxJavaType
import ai.onnxruntime.OnnxTensor
import ai.onnxruntime.OrtEnvironment
import ai.onnxruntime.OrtSession
import ai.onnxruntime.TensorInfo
import java.nio.ByteBuffer
import java.nio.ByteOrder
import java.nio.FloatBuffer

/** Worker-confined model session with one reused direct input buffer and bounded native outputs. */
class OnnxModelSession(assets: AssetManager, val spec: ModelSpec, keys: ModelKeyProvider) : AutoCloseable {
    private val environment = OrtEnvironment.getEnvironment()
    private val session: OrtSession
    val input: FloatBuffer = ByteBuffer.allocateDirect(spec.input.shape.fold(1L, Long::times).toInt() * 4)
        .order(ByteOrder.nativeOrder()).asFloatBuffer()
    private val inputTensor: OnnxTensor
    private var closed = false

    init {
        val model = assets.open("models/${spec.file}").use { stream ->
            val bytes = ByteArray(spec.bytes)
            var read = 0
            while (read < bytes.size) {
                val next = stream.read(bytes, read, bytes.size - read)
                require(next > 0)
                read += next
            }
            require(stream.read() == -1)
            val key = keys.keyFor(spec.id)
            try { ProtectedModelDecoder.decrypt(bytes, spec.sha256, key) } finally { key.fill(0); bytes.fill(0) }
        }
        try {
            OrtSession.SessionOptions().use { options ->
                options.setIntraOpNumThreads(1)
                options.setInterOpNumThreads(1)
                options.setExecutionMode(OrtSession.SessionOptions.ExecutionMode.SEQUENTIAL)
                options.setOptimizationLevel(OrtSession.SessionOptions.OptLevel.ALL_OPT)
                options.addConfigEntry("session.intra_op.allow_spinning", "0")
                options.addConfigEntry("session.inter_op.allow_spinning", "0")
                session = environment.createSession(model, options)
            }
        } finally { model.fill(0) }
        try {
            fun validate(info: Map<String, ai.onnxruntime.NodeInfo>, expected: List<TensorSpec>) {
                require(info.keys == expected.map { it.name }.toSet())
                expected.forEach {
                    val tensor = info[it.name]?.info as? TensorInfo ?: error("Invalid model tensor.")
                    require(tensor.type == OnnxJavaType.FLOAT && tensor.shape.contentEquals(it.shape.toLongArray()))
                }
            }
            validate(session.inputInfo, listOf(spec.input))
            validate(session.outputInfo, spec.outputs)
            inputTensor = OnnxTensor.createTensor(environment, input, spec.input.shape.toLongArray())
        } catch (failure: Exception) { session.close(); throw failure }
    }

    /** Output buffers are valid only inside [decode]; never store them in results or UI state. */
    fun <T> run(decode: (Map<String, FloatBuffer>) -> T): T {
        check(!closed)
        session.run(mapOf(spec.input.name to inputTensor)).use { result ->
            val outputs = spec.outputs.associate { output ->
                val tensor = result.get(output.name).orElseThrow { IllegalStateException("Missing model output.") } as OnnxTensor
                output.name to checkNotNull(tensor.floatBuffer) { "Invalid model output." }
            }
            return decode(outputs)
        }
    }
    override fun close() {
        if (closed) return
        closed = true
        try { inputTensor.close() } finally { session.close() }
    }
}
