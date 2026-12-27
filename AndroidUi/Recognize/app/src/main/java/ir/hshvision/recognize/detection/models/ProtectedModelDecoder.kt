package ir.hshvision.recognize.detection.models

import java.security.MessageDigest
import javax.crypto.Cipher
import javax.crypto.spec.IvParameterSpec
import javax.crypto.spec.SecretKeySpec

/** The provisioning layer returns a fresh AES-256 key; no fallback key is embedded in the APK. */
fun interface ModelKeyProvider { fun keyFor(modelId: String): ByteArray }

object ProtectedModelDecoder {
    fun decrypt(packageBytes: ByteArray, expectedSha256: String, key: ByteArray): ByteArray {
        require(packageBytes.size in 40..32 * 1024 * 1024 && (packageBytes.size - 24) % 16 == 0)
        require(packageBytes.copyOfRange(0, 8).contentEquals("HSHM0001".toByteArray(Charsets.US_ASCII)))
        require(key.size == 32 && expectedSha256.matches(Regex("[a-f0-9]{64}")))
        val actual = MessageDigest.getInstance("SHA-256").digest(packageBytes).joinToString("") { "%02x".format(it) }
        require(MessageDigest.isEqual(actual.toByteArray(Charsets.US_ASCII), expectedSha256.toByteArray(Charsets.US_ASCII)))
        val cipher = Cipher.getInstance("AES/CBC/PKCS5Padding")
        cipher.init(Cipher.DECRYPT_MODE, SecretKeySpec(key, "AES"), IvParameterSpec(packageBytes, 8, 16))
        return cipher.doFinal(packageBytes, 24, packageBytes.size - 24)
    }
}
