package io.github.ssicci.phoneedge.companion

import android.app.Activity
import android.content.ActivityNotFoundException
import android.content.Intent
import android.net.ConnectivityManager
import android.net.NetworkCapabilities
import android.net.Uri
import android.os.Bundle
import android.os.Handler
import android.os.Looper
import android.provider.Settings
import android.view.View
import android.widget.Button
import android.widget.Switch
import android.widget.TextView

/**
 * Options for the USB link, all needing the WRITE_SECURE_SETTINGS grant over adb:
 * USB and wireless debugging switches, turning both off while a picked app is on screen,
 * and switching USB debugging with the cable.
 */
class UsbOptionsActivity : Activity() {

    private val handler = Handler(Looper.getMainLooper())
    private val ticker = object : Runnable {
        override fun run() {
            refresh()
            handler.postDelayed(this, 1000)
        }
    }

    private lateinit var permissionText: TextView
    private lateinit var grantHelp: View
    private lateinit var grantedPart: View
    private lateinit var usbSwitch: Switch
    private lateinit var wirelessSwitch: Switch
    private lateinit var debugNote: TextView
    private lateinit var guardSwitch: Switch
    private lateinit var usageText: TextView
    private lateinit var usageButton: Button
    private lateinit var guardAppsText: TextView
    private lateinit var guardStateText: TextView
    private lateinit var autoSwitch: Switch
    private lateinit var usbText: TextView
    private lateinit var autoBlockerText: TextView
    private var updating = false

    /** A switch the user just flipped and the value asked for, to tell if the system undid it. */
    private var pending: Pair<SecureToggle, Boolean>? = null
    private var reverted: SecureToggle? = null

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        setContentView(R.layout.activity_usb)
        MainActivity.applyInsets(findViewById(R.id.root))

        permissionText = findViewById(R.id.permission_text)
        grantHelp = findViewById(R.id.grant_help)
        grantedPart = findViewById(R.id.granted_part)
        usbSwitch = findViewById(R.id.usb_debug_switch)
        wirelessSwitch = findViewById(R.id.wireless_debug_switch)
        debugNote = findViewById(R.id.debug_note)
        guardSwitch = findViewById(R.id.guard_switch)
        usageText = findViewById(R.id.usage_text)
        usageButton = findViewById(R.id.usage_button)
        guardAppsText = findViewById(R.id.guard_apps_text)
        guardStateText = findViewById(R.id.guard_state_text)
        autoSwitch = findViewById(R.id.auto_switch)
        usbText = findViewById(R.id.usb_text)
        autoBlockerText = findViewById(R.id.auto_blocker_text)
        findViewById<TextView>(R.id.grant_command).text = getString(R.string.grant_command, packageName)

        usbSwitch.setOnCheckedChangeListener { _, on -> if (!updating) flip(SecureToggle.USB_DEBUGGING, on) }
        wirelessSwitch.setOnCheckedChangeListener { _, on -> if (!updating) flip(SecureToggle.WIRELESS_DEBUGGING, on) }
        guardSwitch.setOnCheckedChangeListener { _, on ->
            if (updating) return@setOnCheckedChangeListener
            DebugGuard.setEnabled(this, on)
            GuardShortcuts.update(this)
            CompanionService.start(this)
            refresh()
        }
        autoSwitch.setOnCheckedChangeListener { _, on ->
            if (updating) return@setOnCheckedChangeListener
            Prefs.setUsbAutoEnabled(this, on)
            Prefs.log(this, getString(if (on) R.string.log_auto_on else R.string.log_auto_off))
            // Turning it on applies the current connection state right away.
            CompanionService.start(this, reevaluate = on)
        }
        usageButton.setOnClickListener { openUsageAccess() }
        findViewById<Button>(R.id.pick_apps_button).setOnClickListener {
            startActivity(Intent(this, AppPickerActivity::class.java))
        }
    }

    override fun onResume() {
        super.onResume()
        // Usage access may have been granted in Settings meanwhile.
        CompanionService.start(this)
        handler.post(ticker)
    }

    override fun onPause() {
        handler.removeCallbacks(ticker)
        super.onPause()
    }

    private fun flip(toggle: SecureToggle, on: Boolean) {
        reverted = null
        UsbDebugging.set(this, toggle, on, R.string.src_app)
        pending = toggle to on
        // The system may put the value back (for example wireless debugging without Wi-Fi).
        handler.postDelayed({
            val p = pending
            if (p != null && p.first == toggle) {
                if (toggle.read(this) != on) reverted = toggle
                pending = null
                refresh()
            }
        }, REVERT_CHECK_MS)
        refresh()
    }

    private fun refresh() {
        val granted = SecureToggle.hasPermission(this)
        permissionText.text = getString(if (granted) R.string.permission_ok else R.string.permission_missing)
        grantHelp.visibility = if (granted) View.GONE else View.VISIBLE
        grantedPart.visibility = if (granted) View.VISIBLE else View.GONE

        val usb = SecureToggle.USB_DEBUGGING.read(this) == true
        val wireless = SecureToggle.WIRELESS_DEBUGGING.read(this) == true
        val guardOn = DebugGuard.isEnabled(this)
        val usage = DebugGuard.hasUsageAccess(this)
        val picked = DebugGuard.pickedApps(this)
        updating = true
        if (pending?.first != SecureToggle.USB_DEBUGGING) usbSwitch.isChecked = usb
        if (pending?.first != SecureToggle.WIRELESS_DEBUGGING) wirelessSwitch.isChecked = wireless
        guardSwitch.isChecked = guardOn
        autoSwitch.isChecked = granted && Prefs.isUsbAutoEnabled(this)
        updating = false

        val notes = mutableListOf<String>()
        reverted?.let { notes += getString(R.string.note_reverted, getString(it.nameRes)) }
        if (SecureToggle.DEVELOPER_OPTIONS.read(this) == false) notes += getString(R.string.note_developer_off)
        if (wireless && !isOnWifi()) notes += getString(R.string.note_wireless_needs_wifi)
        if (wireless && isOnWifi()) notes += getString(R.string.note_wireless_network)
        debugNote.text = notes.joinToString("\n")
        debugNote.visibility = if (notes.isEmpty()) View.GONE else View.VISIBLE

        usageText.text = getString(if (usage) R.string.usage_ok else R.string.usage_missing)
        usageButton.visibility = if (usage) View.GONE else View.VISIBLE
        guardAppsText.text = if (picked.isEmpty()) {
            getString(R.string.guard_no_apps)
        } else {
            getString(R.string.guard_apps, picked.map { DebugGuard.appLabel(this, it) }.sorted().joinToString(", "))
        }
        val engaged = DebugGuard.engagedApp(this)
        guardStateText.text = when {
            !guardOn -> getString(R.string.guard_state_off)
            !usage || picked.isEmpty() -> getString(R.string.guard_state_incomplete)
            engaged != null -> getString(R.string.guard_state_engaged, DebugGuard.appLabel(this, engaged))
            else -> getString(R.string.guard_state_watching)
        }

        val status = UsbStatus.read(this)
        usbText.text = getString(
            when {
                status.isDataConnection -> R.string.usb_data
                status.isPowered -> R.string.usb_power_only
                else -> R.string.usb_none
            },
        )
        autoBlockerText.text = getString(
            when (DeviceChecks.autoBlocker(this)) {
                true -> R.string.auto_blocker_on
                false -> R.string.auto_blocker_off
                null -> R.string.auto_blocker_unknown
            },
        )
    }

    private fun isOnWifi(): Boolean {
        val cm = getSystemService(ConnectivityManager::class.java)
        @Suppress("DEPRECATION")
        return cm.allNetworks.any { cm.getNetworkCapabilities(it)?.hasTransport(NetworkCapabilities.TRANSPORT_WIFI) == true }
    }

    private fun openUsageAccess() {
        try {
            startActivity(Intent(Settings.ACTION_USAGE_ACCESS_SETTINGS, Uri.parse("package:$packageName")))
        } catch (_: ActivityNotFoundException) {
            startActivity(Intent(Settings.ACTION_USAGE_ACCESS_SETTINGS))
        }
    }

    private companion object {
        const val REVERT_CHECK_MS = 2_000L
    }
}
