package io.github.ssicci.phoneedge.companion

import android.app.Activity
import android.os.Bundle
import android.os.Handler
import android.os.Looper
import android.view.View
import android.widget.Switch
import android.widget.TextView

/** Optional settings for the USB link: switch USB debugging with the cable (needs a grant over adb). */
class UsbOptionsActivity : Activity() {

    private val handler = Handler(Looper.getMainLooper())
    private val ticker = object : Runnable {
        override fun run() {
            refresh()
            handler.postDelayed(this, 1000)
        }
    }

    private lateinit var autoSwitch: Switch
    private lateinit var permissionText: TextView
    private lateinit var grantHelp: View
    private lateinit var usbText: TextView
    private lateinit var adbText: TextView
    private lateinit var autoBlockerText: TextView
    private var updating = false

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        setContentView(R.layout.activity_usb)
        MainActivity.applyInsets(findViewById(R.id.root))

        autoSwitch = findViewById(R.id.auto_switch)
        permissionText = findViewById(R.id.permission_text)
        grantHelp = findViewById(R.id.grant_help)
        usbText = findViewById(R.id.usb_text)
        adbText = findViewById(R.id.adb_text)
        autoBlockerText = findViewById(R.id.auto_blocker_text)
        findViewById<TextView>(R.id.grant_command).text = getString(R.string.grant_command, packageName)

        autoSwitch.setOnCheckedChangeListener { _, on ->
            if (updating) return@setOnCheckedChangeListener
            Prefs.setUsbAutoEnabled(this, on)
            Prefs.log(this, getString(if (on) R.string.log_auto_on else R.string.log_auto_off))
            // Turning it on applies the current connection state right away.
            CompanionService.start(this, reevaluate = on)
        }
    }

    override fun onResume() {
        super.onResume()
        handler.post(ticker)
    }

    override fun onPause() {
        handler.removeCallbacks(ticker)
        super.onPause()
    }

    private fun refresh() {
        val granted = SecureToggle.hasPermission(this)
        updating = true
        autoSwitch.isEnabled = granted
        autoSwitch.isChecked = granted && Prefs.isUsbAutoEnabled(this)
        updating = false
        permissionText.text = getString(if (granted) R.string.permission_ok else R.string.permission_missing)
        grantHelp.visibility = if (granted) View.GONE else View.VISIBLE

        val usb = UsbStatus.read(this)
        usbText.text = getString(
            when {
                usb.isDataConnection -> R.string.usb_data
                usb.isPowered -> R.string.usb_power_only
                else -> R.string.usb_none
            },
        )
        adbText.text = getString(
            when (SecureToggle.USB_DEBUGGING.read(this)) {
                true -> R.string.adb_on
                false -> R.string.adb_off
                null -> R.string.adb_unknown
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
}
