package io.github.ssicci.phoneedge.companion

/**
 * When to turn debugging off and when to put it back, from the app on screen. Pure logic, no Android.
 *
 * A picked app on screen engages the guard at once. Any other app on screen for [leaveDelayMs]
 * releases it; the delay rides over short passes through the launcher, our own shortcut screen
 * or a picked app's own sign-in screens in another package.
 */
class GuardPolicy(private val leaveDelayMs: Long = 2_000) {

    enum class Action { ENGAGE, RESTORE }

    var engaged = false
        private set
    private var leftAt: Long? = null
    private var holdUntil = 0L

    /** Restores the engaged state after the process was restarted. */
    fun resume(engaged: Boolean) {
        this.engaged = engaged
        leftAt = null
    }

    /** Engaged from outside (the "turn off and open" shortcut): ignore other apps until [until]. */
    fun engageExternally(now: Long, until: Long) {
        engaged = true
        leftAt = null
        holdUntil = until
        if (holdUntil < now) holdUntil = now
    }

    /** Released from outside (the feature was turned off). */
    fun release() {
        engaged = false
        leftAt = null
    }

    /** [pkg] is the app on screen now, or null when unknown. */
    fun onForeground(pkg: String?, picked: Set<String>, now: Long): Action? {
        if (pkg != null && pkg in picked) {
            leftAt = null
            if (engaged) return null
            engaged = true
            return Action.ENGAGE
        }
        if (!engaged || pkg == null || now < holdUntil) return null
        val since = leftAt ?: now.also { leftAt = it }
        if (now - since < leaveDelayMs) return null
        engaged = false
        leftAt = null
        return Action.RESTORE
    }

    /** What to switch back on, from what was on before. */
    data class Saved(val usb: Boolean, val wireless: Boolean, val usbDataAtEngage: Boolean)

    companion object {
        /**
         * USB debugging goes back to what it was, except when the USB link option is on and the cable
         * changed meanwhile: then it follows the cable, as that option would have done.
         * Wireless debugging goes back to what it was. Apart from that cable rule, nothing that was off is turned on.
         */
        fun restoreTargets(saved: Saved, usbAutoActive: Boolean, usbDataNow: Boolean): Pair<Boolean, Boolean> {
            val usb = if (usbAutoActive && usbDataNow != saved.usbDataAtEngage) usbDataNow else saved.usb
            return usb to saved.wireless
        }
    }
}
