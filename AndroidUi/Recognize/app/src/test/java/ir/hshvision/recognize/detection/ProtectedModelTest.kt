package ir.hshvision.recognize.detection

import ir.hshvision.recognize.detection.models.ProtectedModelDecoder
import java.security.MessageDigest
import javax.crypto.Cipher
import javax.crypto.spec.IvParameterSpec
import javax.crypto.spec.SecretKeySpec
import org.junit.Assert.*
import org.junit.Test

class ProtectedModelTest {
    @Test fun `parent package layout decrypts correctly and validates ciphertext integrity`() {
        val key = ByteArray(32) { it.toByte() }
        val iv = ByteArray(16) { (it + 1).toByte() }
        val plain = "unit-test graph placeholder".toByteArray()
        val cipher = Cipher.getInstance("AES/CBC/PKCS5Padding")
        cipher.init(Cipher.ENCRYPT_MODE, SecretKeySpec(key, "AES"), IvParameterSpec(iv))
        val packaged = "HSHM0001".toByteArray() + iv + cipher.doFinal(plain)
        val hash = MessageDigest.getInstance("SHA-256").digest(packaged).joinToString("") { "%02x".format(it) }
        assertArrayEquals(plain, ProtectedModelDecoder.decrypt(packaged, hash, key))
        packaged[25] = (packaged[25].toInt() xor 1).toByte()
        assertThrows(IllegalArgumentException::class.java) { ProtectedModelDecoder.decrypt(packaged, hash, key) }
    }
    @Test fun `malformed package and key never reach native session creation`() {
        assertThrows(IllegalArgumentException::class.java) { ProtectedModelDecoder.decrypt(ByteArray(24), "0".repeat(64), ByteArray(32)) }
    }
}
