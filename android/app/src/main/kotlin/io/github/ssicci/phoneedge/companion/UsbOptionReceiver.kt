package io.github.ssicci.phoneedge.companion

import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent

/**
 * Lets Twinput on the PC turn the USB link option on or off over adb:
 * `adb shell am broadcast -n io.github.ssicci.phoneedge.companion/.UsbOptionReceiver
 *  -a io.github.ssicci.phoneedge.companion.SET_USB_AUTO --ez enabled true`.
 * The manifest requires the sender to hold WRITE_SECURE_SETTINGS, which adb's shell has and
 * ordinary apps cannot get.
 */
class UsbOptionReceiver : BroadcastReceiver() {
    override fun onReceive(context: Context, intent: Intent) {
        if (intent.action != ACTION || !intent.hasExtra(EXTRA_ENABLED)) return
        val on = intent.getBooleanExtra(EXTRA_ENABLED, false)
        Prefs.setUsbAutoEnabled(context, on)
        Prefs.log(context, context.getString(if (on) R.string.log_auto_on else R.string.log_auto_off))
        CompanionService.start(context, reevaluate = on)
    }

    companion object {
        const val ACTION = "io.github.ssicci.phoneedge.companion.SET_USB_AUTO"
        const val EXTRA_ENABLED = "enabled"
    }
}
