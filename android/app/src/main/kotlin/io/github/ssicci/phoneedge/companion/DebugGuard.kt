package io.github.ssicci.phoneedge.companion

import android.app.AppOpsManager
import android.content.Context
import android.os.Process
import android.os.SystemClock

/**
 * USB link option: turns USB and wireless debugging off while an app the user picked is on screen
 * (banking and brokerage apps refuse to run with debugging on) and puts back what was on afterwards.
 * Twinput ships no list of apps; the user picks them.
 */
object DebugGuard {
    private const val KEY_ENABLED = "guard_enabled"
    private const val KEY_APPS = "guard_apps"
    private const val KEY_ENGAGED = "guard_engaged"
    private const val KEY_SAVED_USB = "guard_saved_usb"
    private const val KEY_SAVED_WIRELESS = "guard_saved_wireless"
    private const val KEY_USB_AT_ENGAGE = "guard_usb_at_engage"
    private const val KEY_APP = "guard_app"

    /** After the shortcut, other apps (our own screen, the launcher) are ignored this long. */
    private const val SHORTCUT_HOLD_MS = 5_000L

    private val policy = GuardPolicy()
    private var resumed = false

    fun isEnabled(context: Context): Boolean = Prefs.of(context).getBoolean(KEY_ENABLED, false)

    fun pickedApps(context: Context): Set<String> =
        Prefs.of(context).getStringSet(KEY_APPS, emptySet())?.toSet() ?: emptySet()

    fun setPickedApps(context: Context, apps: Set<String>) {
        Prefs.of(context).edit().putStringSet(KEY_APPS, apps).apply()
    }

    @Suppress("DEPRECATION") // checkOpNoThrow's replacement needs API 37; this works on every supported version.
    fun hasUsageAccess(context: Context): Boolean {
        val ops = context.getSystemService(AppOpsManager::class.java)
        val mode = ops.unsafeCheckOpNoThrow(AppOpsManager.OPSTR_GET_USAGE_STATS, Process.myUid(), context.packageName)
        return mode == AppOpsManager.MODE_ALLOWED
    }

    /** Everything needed to watch the screen: option on, apps picked, both permissions. */
    fun isActive(context: Context): Boolean =
        isEnabled(context) && pickedApps(context).isNotEmpty() &&
            SecureToggle.hasPermission(context) && hasUsageAccess(context)

    fun isEngaged(context: Context): Boolean {
        resume(context)
        return policy.engaged
    }

    /** The picked app that engaged the guard, while engaged. */
    fun engagedApp(context: Context): String? =
        if (isEngaged(context)) Prefs.of(context).getString(KEY_APP, null) else null

    fun setEnabled(context: Context, on: Boolean) {
        Prefs.of(context).edit().putBoolean(KEY_ENABLED, on).apply()
        Prefs.log(context, context.getString(if (on) R.string.log_guard_on else R.string.log_guard_off))
        if (!on && isEngaged(context)) restore(context)
    }

    /** Called by the foreground watcher with the app now on screen. */
    @Synchronized
    fun onForeground(context: Context, pkg: String?) {
        resume(context)
        when (policy.onForeground(pkg, pickedApps(context), SystemClock.uptimeMillis())) {
            GuardPolicy.Action.ENGAGE -> engage(context, pkg!!)
            GuardPolicy.Action.RESTORE -> restore(context)
            null -> {}
        }
    }

    /** The "turn off debugging and open" shortcut, before it starts [pkg]. */
    @Synchronized
    fun engageForShortcut(context: Context, pkg: String) {
        resume(context)
        val now = SystemClock.uptimeMillis()
        val wasEngaged = policy.engaged
        policy.engageExternally(now, now + SHORTCUT_HOLD_MS)
        if (!wasEngaged) engage(context, pkg)
    }

    private fun resume(context: Context) {
        if (resumed) return
        resumed = true
        policy.resume(Prefs.of(context).getBoolean(KEY_ENGAGED, false))
    }

    private fun engage(context: Context, pkg: String) {
        val usb = SecureToggle.USB_DEBUGGING.read(context) == true
        val wireless = SecureToggle.WIRELESS_DEBUGGING.read(context) == true
        Prefs.of(context).edit()
            .putBoolean(KEY_ENGAGED, true)
            .putBoolean(KEY_SAVED_USB, usb)
            .putBoolean(KEY_SAVED_WIRELESS, wireless)
            .putBoolean(KEY_USB_AT_ENGAGE, UsbStatus.read(context).isDataConnection)
            .putString(KEY_APP, pkg)
            .commit()
        Prefs.log(context, context.getString(R.string.log_guard_engaged, appLabel(context, pkg)))
        if (wireless) UsbDebugging.set(context, SecureToggle.WIRELESS_DEBUGGING, false, R.string.src_guard)
        if (usb) UsbDebugging.set(context, SecureToggle.USB_DEBUGGING, false, R.string.src_guard)
    }

    @Synchronized
    private fun restore(context: Context) {
        val prefs = Prefs.of(context)
        policy.release()
        val saved = GuardPolicy.Saved(
            usb = prefs.getBoolean(KEY_SAVED_USB, false),
            wireless = prefs.getBoolean(KEY_SAVED_WIRELESS, false),
            usbDataAtEngage = prefs.getBoolean(KEY_USB_AT_ENGAGE, false),
        )
        prefs.edit().putBoolean(KEY_ENGAGED, false).remove(KEY_APP).commit()
        val (usb, wireless) = GuardPolicy.restoreTargets(
            saved, UsbAutoSwitch.isActive(context), UsbStatus.read(context).isDataConnection,
        )
        Prefs.log(context, context.getString(R.string.log_guard_released))
        if (usb && SecureToggle.USB_DEBUGGING.read(context) != true) {
            UsbDebugging.set(context, SecureToggle.USB_DEBUGGING, true, R.string.src_guard)
        }
        if (wireless && SecureToggle.WIRELESS_DEBUGGING.read(context) != true) {
            UsbDebugging.set(context, SecureToggle.WIRELESS_DEBUGGING, true, R.string.src_guard)
        }
    }

    fun appLabel(context: Context, pkg: String): String =
        try {
            val pm = context.packageManager
            pm.getApplicationLabel(pm.getApplicationInfo(pkg, 0)).toString()
        } catch (_: Exception) {
            pkg
        }
}
