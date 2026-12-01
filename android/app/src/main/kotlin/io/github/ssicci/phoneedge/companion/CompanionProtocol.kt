package io.github.ssicci.phoneedge.companion

import java.util.UUID

/** Fold state as the dongle's Screen value encodes it (docs/dongle.md, "Companion service"). */
enum class Fold(val code: Int) {
    UNKNOWN(0),
    FOLDED(1),
    HALF_OPEN(2),
    OPEN(3),
    ;

    companion object {
        /**
         * [hinge] is the state of the folding feature that covers the whole display, or null when
         * the display has none. On a foldable, "no folding feature" means the cover screen is in use.
         */
        fun from(hinge: Hinge?, isFoldable: Boolean): Fold = when (hinge) {
            Hinge.FLAT -> OPEN
            Hinge.HALF_OPENED -> HALF_OPEN
            null -> if (isFoldable) FOLDED else UNKNOWN
        }
    }
}

/** Jetpack WindowManager's FoldingFeature.State, without the Android dependency (for unit tests). */
enum class Hinge { FLAT, HALF_OPENED }

/** The display the mouse pointer is on, in its current orientation. */
data class ScreenReport(val width: Int, val height: Int, val rotation: Int, val fold: Fold) {
    fun describe(): String = "${width}x$height rot=$rotation fold=${fold.name.lowercase()}"
}

/** The dongle's custom GATT service ("Twinput companion", firmware 0.4.0+). */
object CompanionProtocol {
    val SERVICE: UUID = UUID.fromString("6d3f0001-2a4b-4c8e-9a1f-7e5b3c9d2f10")
    val SCREEN: UUID = UUID.fromString("6d3f0002-2a4b-4c8e-9a1f-7e5b3c9d2f10")
    val MODEL: UUID = UUID.fromString("6d3f0003-2a4b-4c8e-9a1f-7e5b3c9d2f10")
    val INFO: UUID = UUID.fromString("6d3f0004-2a4b-4c8e-9a1f-7e5b3c9d2f10")

    /** Every dongle advertises this name (firmware 0.2.0 and 0.2.1 used "Twinput-XXXX"). */
    const val DONGLE_NAME = "Twinput"
    const val SCREEN_VERSION = 1
    const val MODEL_MAX_BYTES = 20

    /** Screen value version 1: version, width, height (uint16 LE), rotation, fold, reserved. */
    fun encodeScreen(report: ScreenReport): ByteArray {
        val w = report.width.coerceIn(0, 0xFFFF)
        val h = report.height.coerceIn(0, 0xFFFF)
        return byteArrayOf(
            SCREEN_VERSION.toByte(),
            (w and 0xFF).toByte(), (w ushr 8).toByte(),
            (h and 0xFF).toByte(), (h ushr 8).toByte(),
            (report.rotation and 3).toByte(),
            report.fold.code.toByte(),
            0,
        )
    }

    /** UTF-8 model name cut to [MODEL_MAX_BYTES] without splitting a character. */
    fun encodeModel(model: String): ByteArray {
        val out = StringBuilder()
        var bytes = 0
        var i = 0
        while (i < model.length) {
            val cp = model.codePointAt(i)
            val n = String(Character.toChars(cp)).toByteArray(Charsets.UTF_8).size
            if (bytes + n > MODEL_MAX_BYTES) break
            out.appendCodePoint(cp)
            bytes += n
            i += Character.charCount(cp)
        }
        return out.toString().toByteArray(Charsets.UTF_8)
    }

    /** A bonded device that may be a Twinput dongle (confirmed once its service is found). */
    fun looksLikeDongle(name: String?, serviceUuids: Collection<UUID>?): Boolean =
        name?.startsWith(DONGLE_NAME) == true || serviceUuids?.contains(SERVICE) == true
}
