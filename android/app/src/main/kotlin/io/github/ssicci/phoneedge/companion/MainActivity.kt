package io.github.ssicci.phoneedge.companion

import android.app.Activity
import android.content.ActivityNotFoundException
import android.content.Intent
import android.content.SharedPreferences
import android.content.pm.PackageManager
import android.net.Uri
import android.os.Bundle
import android.os.Handler
import android.os.Looper
import android.provider.Settings
import android.view.View
import android.view.WindowInsets
import android.widget.Button
import android.widget.TextView

/** First and main screen: dongle connection, the screen being reported, and the two settings it needs. */
class MainActivity : Activity() {

    private val handler = Handler(Looper.getMainLooper())
    private val ticker = object : Runnable {
        override fun run() {
            refresh()
            handler.postDelayed(this, 1000)
        }
    }
    private val prefsListener = SharedPreferences.OnSharedPreferenceChangeListener { _, key ->
        if (key == Prefs.KEY_LOG) refreshLog()
    }

    private lateinit var dongleText: TextView
    private lateinit var dongleHelp: TextView
    private lateinit var dongleButton: Button
    private lateinit var screenText: TextView
    private lateinit var permissionText: TextView
    private lateinit var permissionButton: Button
    private lateinit var batteryText: TextView
    private lateinit var batteryButton: Button
    private lateinit var logText: TextView
    private var askedThisLaunch = false

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        setContentView(R.layout.activity_main)
        applyInsets(findViewById(R.id.root))

        dongleText = findViewById(R.id.dongle_text)
        dongleHelp = findViewById(R.id.dongle_help)
        dongleButton = findViewById(R.id.dongle_button)
        screenText = findViewById(R.id.screen_text)
        permissionText = findViewById(R.id.permission_text)
        permissionButton = findViewById(R.id.permission_button)
        batteryText = findViewById(R.id.battery_text)
        batteryButton = findViewById(R.id.battery_button)
        logText = findViewById(R.id.log_text)

        permissionButton.setOnClickListener { askPermissions(fromButton = true) }
        batteryButton.setOnClickListener { openBatterySettings() }
        dongleButton.setOnClickListener { openBluetoothSettings() }
        findViewById<Button>(R.id.usb_options_button).setOnClickListener {
            startActivity(Intent(this, UsbOptionsActivity::class.java))
        }

        askPermissions(fromButton = false)
        CompanionService.start(this)
    }

    override fun onResume() {
        super.onResume()
        Prefs.of(this).registerOnSharedPreferenceChangeListener(prefsListener)
        // The user may have granted "Nearby devices" in Settings meanwhile.
        CompanionService.start(this)
        handler.post(ticker)
        refreshLog()
    }

    override fun onPause() {
        Prefs.of(this).unregisterOnSharedPreferenceChangeListener(prefsListener)
        handler.removeCallbacks(ticker)
        super.onPause()
    }

    override fun onRequestPermissionsResult(requestCode: Int, permissions: Array<out String>, grantResults: IntArray) {
        super.onRequestPermissionsResult(requestCode, permissions, grantResults)
        CompanionService.start(this)
        refresh()
    }

    private fun askPermissions(fromButton: Boolean) {
        val missing = Compat.runtimePermissions()
            .filter { checkSelfPermission(it) != PackageManager.PERMISSION_GRANTED }
        if (missing.isEmpty()) return
        val canAsk = missing.any { shouldShowRequestPermissionRationale(it) } || !askedThisLaunch
        if (fromButton && !canAsk) {
            // Denied twice: Android no longer shows the dialog, so open the app's settings.
            startActivity(Intent(Settings.ACTION_APPLICATION_DETAILS_SETTINGS, Uri.parse("package:$packageName")))
            return
        }
        askedThisLaunch = true
        requestPermissions(missing.toTypedArray(), REQUEST_PERMISSIONS)
    }

    private fun refresh() {
        val bluetooth = CompanionService.hasBluetoothPermission(this)
        permissionText.text = getString(if (bluetooth) R.string.nearby_ok else R.string.nearby_missing)
        permissionButton.visibility = if (bluetooth) View.GONE else View.VISIBLE

        val state = if (bluetooth) CompanionService.Live.dongle else DongleState.PermissionMissing
        dongleText.text = CompanionService.dongleText(this, state)
        val help = when (state) {
            DongleState.PermissionMissing -> R.string.dongle_permission_help
            DongleState.BluetoothOff -> R.string.dongle_bt_off_help
            DongleState.NotPaired -> R.string.dongle_not_paired_help
            DongleState.Searching -> R.string.dongle_searching_help
            is DongleState.NoService -> R.string.dongle_no_service_help
            is DongleState.Connected -> 0
        }
        dongleHelp.visibility = if (help == 0 && (state as? DongleState.Connected)?.info == null) View.GONE else View.VISIBLE
        dongleHelp.text = when {
            help != 0 -> getString(help)
            state is DongleState.Connected -> "${state.name} · ${state.info}"
            else -> ""
        }
        dongleButton.visibility =
            if (state == DongleState.BluetoothOff || state == DongleState.NotPaired) View.VISIBLE else View.GONE

        val report = CompanionService.Live.screen
        screenText.text = if (report == null) {
            getString(R.string.screen_unknown)
        } else {
            getString(
                R.string.screen_value, report.width, report.height, report.rotation * 90,
                getString(
                    when (report.fold) {
                        Fold.FOLDED -> R.string.fold_folded
                        Fold.HALF_OPEN -> R.string.fold_half
                        Fold.OPEN -> R.string.fold_open
                        Fold.UNKNOWN -> R.string.fold_unknown
                    },
                ),
            )
        }

        val unrestricted = DeviceChecks.isBatteryUnrestricted(this)
        batteryText.text = getString(if (unrestricted) R.string.battery_ok else R.string.battery_restricted)
        batteryButton.visibility = if (unrestricted) View.GONE else View.VISIBLE
    }

    private fun refreshLog() {
        val lines = Prefs.logLines(this)
        logText.text = if (lines.isEmpty()) getString(R.string.log_empty) else lines.joinToString("\n")
    }

    private fun openBatterySettings() {
        val pkg = Uri.parse("package:$packageName")
        try {
            startActivity(Intent(Settings.ACTION_REQUEST_IGNORE_BATTERY_OPTIMIZATIONS, pkg))
        } catch (_: ActivityNotFoundException) {
            startActivity(Intent(Settings.ACTION_APPLICATION_DETAILS_SETTINGS, pkg))
        }
    }

    private fun openBluetoothSettings() {
        try {
            startActivity(Intent(Settings.ACTION_BLUETOOTH_SETTINGS))
        } catch (_: ActivityNotFoundException) {
            startActivity(Intent(Settings.ACTION_SETTINGS))
        }
    }

    companion object {
        private const val REQUEST_PERMISSIONS = 1

        fun applyInsets(root: View) {
            root.setOnApplyWindowInsetsListener { v, insets ->
                val bars = insets.getInsets(WindowInsets.Type.systemBars() or WindowInsets.Type.displayCutout())
                v.setPadding(bars.left, bars.top, bars.right, bars.bottom)
                insets
            }
        }
    }
}
