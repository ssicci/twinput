package io.github.ssicci.phoneedge.companion

import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import android.content.IntentFilter
import android.database.ContentObserver
import android.os.Handler
import android.os.Looper
import android.os.SystemClock
import android.provider.Settings
import android.util.Log

/**
 * Optional, for the USB link only: turns USB debugging on for a USB data connection and off when
 * it goes away. Runs only while the option is on and WRITE_SECURE_SETTINGS has been granted over adb.
 * The USB broadcasts cannot be received by a manifest receiver, so they are registered here.
 */
class UsbAutoSwitch(private val context: Context, private val onChange: () -> Unit) {

    private val handler = Handler(Looper.getMainLooper())
    private val evaluateRunnable = Runnable { evaluate() }
    private var lastConnected: Boolean? = null
    var running = false
        private set

    private val receiver = object : BroadcastReceiver() {
        override fun onReceive(c: Context, intent: Intent) {
            val usbIntent = if (intent.action == UsbStatus.ACTION_USB_STATE) intent else null
            val status = UsbStatus.read(c, usbIntent)
            Log.i(TAG, "event ${intent.action?.substringAfterLast('.')} t=${SystemClock.elapsedRealtime()} ${status.describe()}")
            // Turning USB debugging on or off makes the phone re-enumerate on USB, which can report
            // "disconnected" for a moment while the cable stays in. So act on "connected" at once,
            // but wait a little before treating "disconnected" as real.
            val delay = when {
                status.isDataConnection -> 0L
                status.isPowered -> OFF_DELAY_STILL_POWERED_MS
                else -> OFF_DELAY_UNPLUGGED_MS
            }
            handler.removeCallbacks(evaluateRunnable)
            handler.postDelayed(evaluateRunnable, delay)
        }
    }

    private val adbObserver = object : ContentObserver(handler) {
        override fun onChange(selfChange: Boolean) {
            val on = SecureToggle.USB_DEBUGGING.read(context)
            Log.i(TAG, "adb_enabled=$on t=${SystemClock.elapsedRealtime()}")
            if (SystemClock.uptimeMillis() > UsbDebugging.selfWriteUntil && on != null) {
                val state = context.getString(if (on) R.string.state_on else R.string.state_off)
                Prefs.log(context, context.getString(R.string.log_changed_elsewhere, state))
            }
            onChange()
        }
    }

    /** Starts or stops to match the option and the permission. [reevaluate] re-applies the current state. */
    fun sync(reevaluate: Boolean = false) {
        val want = isActive(context)
        if (want && !running) {
            running = true
            val filter = IntentFilter().apply {
                addAction(UsbStatus.ACTION_USB_STATE)
                addAction(Intent.ACTION_POWER_CONNECTED)
                addAction(Intent.ACTION_POWER_DISCONNECTED)
            }
            // System broadcasts still reach a not-exported receiver.
            Compat.registerSystemReceiver(context, receiver, filter)
            context.contentResolver.registerContentObserver(
                Settings.Global.getUriFor(Settings.Global.ADB_ENABLED), false, adbObserver,
            )
            val prefs = Prefs.of(context)
            lastConnected = if (prefs.contains(KEY_LAST)) prefs.getBoolean(KEY_LAST, false) else null
        } else if (!want && running) {
            stop()
            return
        }
        if (running) {
            if (reevaluate) lastConnected = null
            handler.removeCallbacks(evaluateRunnable)
            handler.post(evaluateRunnable)
        }
    }

    fun stop() {
        if (!running) return
        running = false
        context.unregisterReceiver(receiver)
        context.contentResolver.unregisterContentObserver(adbObserver)
        handler.removeCallbacksAndMessages(null)
    }

    /** Acts only when the connection state changes, so manual changes in between are left alone. */
    private fun evaluate() {
        if (!running) return
        val status = UsbStatus.read(context)
        val connected = status.isDataConnection
        if (connected != lastConnected) {
            lastConnected = connected
            Prefs.of(context).edit().putBoolean(KEY_LAST, connected).apply()
            val what = context.getString(if (connected) R.string.log_usb_connected else R.string.log_usb_disconnected)
            Prefs.log(context, "$what (${status.describe()})")
            // While a picked app is on screen debugging stays off; the guard applies the cable when it lets go.
            if (!DebugGuard.isEngaged(context) && SecureToggle.USB_DEBUGGING.read(context) != connected) {
                UsbDebugging.set(context, connected, R.string.src_auto)
            }
        }
        onChange()
    }

    companion object {
        private const val TAG = "TwinputCompanion"
        private const val KEY_LAST = "last_connected"

        /** Cable pulled (no power): short wait so a flaky contact does not flip the setting. */
        const val OFF_DELAY_UNPLUGGED_MS = 1_000L

        /** Still powered but no data: usually the re-enumeration after an adb change. */
        const val OFF_DELAY_STILL_POWERED_MS = 6_000L

        /** The option is on and the permission is there; without the permission it stays quietly off. */
        fun isActive(context: Context): Boolean =
            Prefs.isUsbAutoEnabled(context) && SecureToggle.hasPermission(context)
    }
}
