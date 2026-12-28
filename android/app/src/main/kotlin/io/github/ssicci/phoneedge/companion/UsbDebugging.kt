package io.github.ssicci.phoneedge.companion

import android.content.Context
import android.os.SystemClock

/** Turns USB or wireless debugging on or off and records it in the in-app log. */
object UsbDebugging {
    /** Until this uptime, a change of the debugging settings is ours and not "changed by something else". */
    @Volatile
    var selfWriteUntil = 0L

    /** USB debugging. [sourceRes] names who asked, e.g. R.string.src_auto. Returns true on success. */
    fun set(context: Context, on: Boolean, sourceRes: Int): Boolean =
        set(context, SecureToggle.USB_DEBUGGING, on, sourceRes)

    fun set(context: Context, toggle: SecureToggle, on: Boolean, sourceRes: Int): Boolean {
        val start = SystemClock.uptimeMillis()
        selfWriteUntil = start + 3000
        val error = toggle.write(context, on)
        val ms = SystemClock.uptimeMillis() - start
        val source = context.getString(sourceRes)
        val name = context.getString(toggle.nameRes)
        val state = context.getString(if (on) R.string.state_on else R.string.state_off)
        if (error == null) {
            Prefs.log(context, context.getString(R.string.log_set_ok, source, name, state, ms))
        } else {
            Prefs.log(context, context.getString(R.string.log_set_failed, source, name, state, error))
        }
        return error == null
    }
}
