package ir.hshvision.recognize.detection.models

import android.content.Context
import android.security.keystore.KeyGenParameterSpec
import android.security.keystore.KeyProperties
import android.util.AtomicFile
import java.io.File
import java.security.KeyStore
import javax.crypto.Cipher
import javax.crypto.KeyGenerator
import javax.crypto.SecretKey
import javax.crypto.spec.GCMParameterSpec

/** Device-bound wrapping of provisioned access; no exportable model key is included in the APK. */
class AndroidModelKeys(context: Context) : ModelKeyProvider {
    private val directory = File(context.applicationContext.filesDir, "model-access")
    private val incoming = File(directory, "pending.key")
    private val wrapped = AtomicFile(File(directory, "access.wrapped"))

    override fun keyFor(modelId: String): ByteArray = synchronized(lock) {
        try {
            val master = masterKey()
            if (incoming.isFile) {
                require(incoming.length() == 32L)
                val provisioned = incoming.readBytes()
                try {
                    val cipher = Cipher.getInstance("AES/GCM/NoPadding")
                    cipher.init(Cipher.ENCRYPT_MODE, master)
                    val sealed = cipher.iv + cipher.doFinal(provisioned)
                    check(directory.isDirectory || directory.mkdirs())
                    val output = wrapped.startWrite()
                    try { output.write(sealed); wrapped.finishWrite(output) }
                    catch (failure: Exception) { wrapped.failWrite(output); throw failure }
                    check(incoming.delete())
                } finally { provisioned.fill(0) }
            }
            val sealed = wrapped.openRead().use { input ->
                val bytes = ByteArray(60)
                var count = 0
                while (count < bytes.size) {
                    val read = input.read(bytes, count, bytes.size - count)
                    require(read > 0)
                    count += read
                }
                require(input.read() == -1)
                bytes
            }
            val cipher = Cipher.getInstance("AES/GCM/NoPadding")
            cipher.init(Cipher.DECRYPT_MODE, master, GCMParameterSpec(128, sealed, 0, 12))
            cipher.doFinal(sealed, 12, sealed.size - 12).also { require(it.size == 32) }
        } catch (_: Exception) {
            throw ModelAccessUnavailableException()
        }
    }

    private fun masterKey(): SecretKey {
        val store = KeyStore.getInstance("AndroidKeyStore").apply { load(null) }
        (store.getKey(alias, null) as? SecretKey)?.let { return it }
        return KeyGenerator.getInstance(KeyProperties.KEY_ALGORITHM_AES, "AndroidKeyStore").apply {
            init(KeyGenParameterSpec.Builder(alias, KeyProperties.PURPOSE_ENCRYPT or KeyProperties.PURPOSE_DECRYPT)
                .setBlockModes(KeyProperties.BLOCK_MODE_GCM).setEncryptionPaddings(KeyProperties.ENCRYPTION_PADDING_NONE)
                .setKeySize(256).build())
        }.generateKey()
    }

    companion object {
        private val lock = Any()
        private const val alias = "recognize-model-access-v1"
    }
}

class ModelAccessUnavailableException : IllegalStateException("Model access is unavailable.")
