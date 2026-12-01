package io.github.ssicci.phoneedge.companion

import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test
import java.util.UUID

class CompanionProtocolTest {

    private fun bytes(vararg v: Int) = ByteArray(v.size) { v[it].toByte() }

    @Test
    fun screenMatchesTheDocumentedExample() {
        // docs/dongle.md: Fold7 folded, upright, cover screen 1080 x 2520 -> 01 38 04 D8 09 00 01 00
        val value = CompanionProtocol.encodeScreen(ScreenReport(1080, 2520, 0, Fold.FOLDED))
        assertArrayEquals(bytes(0x01, 0x38, 0x04, 0xD8, 0x09, 0x00, 0x01, 0x00), value)
    }

    @Test
    fun screenEncodesRotationAndOpenState() {
        val value = CompanionProtocol.encodeScreen(ScreenReport(2184, 1968, 1, Fold.OPEN))
        assertArrayEquals(bytes(0x01, 0x88, 0x08, 0xB0, 0x07, 0x01, 0x03, 0x00), value)
    }

    @Test
    fun screenClampsOutOfRangeValues() {
        val value = CompanionProtocol.encodeScreen(ScreenReport(70000, -5, 7, Fold.UNKNOWN))
        assertArrayEquals(bytes(0x01, 0xFF, 0xFF, 0x00, 0x00, 0x03, 0x00, 0x00), value)
    }

    @Test
    fun modelIsUtf8AndShortNamesAreUnchanged() {
        assertArrayEquals("SM-F966N".toByteArray(), CompanionProtocol.encodeModel("SM-F966N"))
    }

    @Test
    fun modelIsCutAtTwentyBytesWithoutSplittingACharacter() {
        val ascii = CompanionProtocol.encodeModel("ABCDEFGHIJKLMNOPQRSTUVWXYZ")
        assertEquals("ABCDEFGHIJKLMNOPQRST", String(ascii))
        // Hangul is 3 bytes in UTF-8: 6 characters = 18 bytes, the 7th would make 21.
        val korean = CompanionProtocol.encodeModel("갤럭시폴드칠입니다")
        assertEquals("갤럭시폴드칠", String(korean, Charsets.UTF_8))
        assertEquals(18, korean.size)
    }

    @Test
    fun foldStateComesFromTheFoldingFeature() {
        assertEquals(Fold.OPEN, Fold.from(Hinge.FLAT, isFoldable = true))
        assertEquals(Fold.HALF_OPEN, Fold.from(Hinge.HALF_OPENED, isFoldable = true))
        assertEquals(Fold.FOLDED, Fold.from(null, isFoldable = true))
        assertEquals(Fold.UNKNOWN, Fold.from(null, isFoldable = false))
    }

    @Test
    fun dongleCandidatesAreFoundByNameOrService() {
        assertTrue(CompanionProtocol.looksLikeDongle("Twinput", null))
        assertTrue(CompanionProtocol.looksLikeDongle("Twinput-1A2B", null))
        assertTrue(CompanionProtocol.looksLikeDongle("Renamed", listOf(CompanionProtocol.SERVICE)))
        assertFalse(CompanionProtocol.looksLikeDongle("Galaxy Buds", listOf(UUID.randomUUID())))
        assertFalse(CompanionProtocol.looksLikeDongle(null, null))
    }
}
