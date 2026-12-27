package ir.hshvision.recognize.detection.models

import android.content.res.AssetManager
import ir.hshvision.recognize.detection.ColorOrder
import ir.hshvision.recognize.detection.ResizeMode
import ir.hshvision.recognize.detection.TensorContract
import org.json.JSONObject

data class TensorSpec(val name: String, val shape: List<Long>) {
    init {
        require(name.isNotBlank() && shape.isNotEmpty() && shape.size <= 5)
        var elements = 1L
        shape.forEach { dimension ->
            require(dimension in 1..1_000_000 && elements <= 16_000_000 / dimension)
            elements *= dimension
        }
    }
}
data class ModelSpec(val id: String, val file: String, val bytes: Int, val sha256: String,
    val input: TensorSpec, val outputs: List<TensorSpec>, val preprocessing: TensorContract, val decoder: String) {
    init {
        require(id.matches(Regex("[a-z0-9-]+")) && file.matches(Regex("[A-Za-z0-9_.-]+\\.hshmodel")))
        require(bytes in 40..32 * 1024 * 1024 && sha256.matches(Regex("[a-f0-9]{64}")))
        require(input.shape == listOf(1L, 3L, preprocessing.height.toLong(), preprocessing.width.toLong()))
        require(outputs.isNotEmpty() && outputs.size <= 8 && outputs.map { it.name }.distinct().size == outputs.size)
    }
}

class ModelCatalog private constructor(private val models: Map<String, ModelSpec>) {
    fun require(id: String): ModelSpec = checkNotNull(models[id]) { "Required model is unavailable." }
    companion object {
        fun read(assets: AssetManager): ModelCatalog {
            val json = assets.open("models/catalog.json").bufferedReader().use { JSONObject(it.readText()) }
            require(json.getInt("schemaVersion") == 1)
            val entries = json.getJSONArray("models")
            require(entries.length() in 1..32)
            val models = (0 until entries.length()).map { index ->
                val model = entries.getJSONObject(index)
                fun tensor(value: JSONObject): TensorSpec {
                    val shape = value.getJSONArray("shape")
                    return TensorSpec(value.getString("name"), (0 until shape.length()).map { shape.getLong(it) })
                }
                val input = tensor(model.getJSONObject("input"))
                require(input.shape.size == 4)
                val config = model.getJSONObject("preprocessing")
                require(model.getString("packageFormat") == "HSHM0001")
                require(model.getJSONObject("input").getString("type") == "float32")
                val outputs = model.getJSONArray("outputs")
                ModelSpec(model.getString("id"), model.getString("file"), model.getInt("packageBytes"), model.getString("sha256"),
                    input, (0 until outputs.length()).map {
                        val output = outputs.getJSONObject(it)
                        require(output.getString("type") == "tensor(float)")
                        tensor(output)
                    }, TensorContract(input.shape[3].toInt(), input.shape[2].toInt(), ColorOrder.valueOf(config.getString("order")),
                        when (config.getString("resize")) {
                            "stretch" -> ResizeMode.Stretch
                            "top_left_letterbox" -> ResizeMode.TopLeftLetterbox
                            "center_letterbox" -> ResizeMode.CenterLetterbox
                            else -> error("Unknown preprocessing contract.")
                        }, config.getDouble("scale").toFloat(), padding = config.getInt("padding")), model.getString("decoder"))
            }
            require(models.map { it.id }.distinct().size == models.size)
            return ModelCatalog(models.associateBy { it.id })
        }
    }
}
