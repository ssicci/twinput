package io.github.ssicci.phoneedge.companion

import io.github.ssicci.phoneedge.companion.GuardPolicy.Action
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

class GuardPolicyTest {

    private val bank = "com.example.bank"
    private val picked = setOf(bank)

    @Test
    fun pickedAppEngagesOnceAndLeavingRestoresAfterTheDelay() {
        val p = GuardPolicy(leaveDelayMs = 2000)
        assertNull(p.onForeground("com.example.launcher", picked, 0))
        assertEquals(Action.ENGAGE, p.onForeground(bank, picked, 100))
        assertNull(p.onForeground(bank, picked, 600))
        assertNull(p.onForeground("com.example.launcher", picked, 1000))
        assertNull(p.onForeground("com.example.launcher", picked, 2999))
        assertEquals(Action.RESTORE, p.onForeground("com.example.launcher", picked, 3000))
        assertFalse(p.engaged)
    }

    @Test
    fun aShortPassThroughAnotherAppDoesNotRestore() {
        val p = GuardPolicy(leaveDelayMs = 2000)
        p.onForeground(bank, picked, 0)
        assertNull(p.onForeground("com.example.auth", picked, 500))
        assertNull(p.onForeground(bank, picked, 1500))
        assertNull(p.onForeground("com.example.auth", picked, 2000))
        assertNull(p.onForeground("com.example.auth", picked, 3500))
        assertTrue(p.engaged)
    }

    @Test
    fun unknownForegroundNeitherEngagesNorRestores() {
        val p = GuardPolicy(leaveDelayMs = 0)
        assertNull(p.onForeground(null, picked, 0))
        p.onForeground(bank, picked, 10)
        assertNull(p.onForeground(null, picked, 99_999))
        assertTrue(p.engaged)
    }

    @Test
    fun shortcutHoldIgnoresOtherAppsUntilItEnds() {
        val p = GuardPolicy(leaveDelayMs = 0)
        p.engageExternally(now = 0, until = 5000)
        assertNull(p.onForeground("io.github.ssicci.phoneedge.companion", picked, 100))
        assertNull(p.onForeground("com.example.launcher", picked, 4999))
        assertNull(p.onForeground(bank, picked, 5100)) // already engaged: no second ENGAGE
        assertEquals(Action.RESTORE, p.onForeground("com.example.launcher", picked, 6000))
    }

    @Test
    fun engagedStateSurvivesARestart() {
        val p = GuardPolicy(leaveDelayMs = 0)
        p.resume(engaged = true)
        assertNull(p.onForeground(bank, picked, 0))
        assertEquals(Action.RESTORE, p.onForeground("com.example.launcher", picked, 1))
    }

    @Test
    fun restorePutsBackOnlyWhatWasOn() {
        val saved = GuardPolicy.Saved(usb = true, wireless = false, usbDataAtEngage = true)
        assertEquals(true to false, GuardPolicy.restoreTargets(saved, usbAutoActive = false, usbDataNow = true))
        val allOff = GuardPolicy.Saved(usb = false, wireless = false, usbDataAtEngage = true)
        assertEquals(false to false, GuardPolicy.restoreTargets(allOff, usbAutoActive = true, usbDataNow = true))
    }

    @Test
    fun restoreFollowsTheCableWhenTheCableOptionIsOnAndTheCableChanged() {
        // Unplugged while the bank app was open: USB debugging stays off.
        val wasOn = GuardPolicy.Saved(usb = true, wireless = true, usbDataAtEngage = true)
        assertEquals(false to true, GuardPolicy.restoreTargets(wasOn, usbAutoActive = true, usbDataNow = false))
        // Plugged in while the bank app was open: the cable option turns it on afterwards, not during.
        val wasOff = GuardPolicy.Saved(usb = false, wireless = false, usbDataAtEngage = false)
        assertEquals(true to false, GuardPolicy.restoreTargets(wasOff, usbAutoActive = true, usbDataNow = true))
        // Without the cable option the cable is ignored.
        assertEquals(true to true, GuardPolicy.restoreTargets(wasOn, usbAutoActive = false, usbDataNow = false))
    }
}
