package io.github.ssicci.phoneedge.companion

import android.Manifest
import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.app.Service
import android.content.Context
import android.content.Intent
import android.content.pm.PackageManager
import android.content.pm.ServiceInfo
import android.os.Build
import android.os.IBinder

/**
 * The app's one foreground service. Its main job is the dongle link: report the screen size,
 * rotation and fold state to the Twinput dongle over BLE. When the USB link option is on (and
 * permitted) it also switches USB debugging with the cable.
 */
class CompanionService : Service() {

    private lateinit var dongle: DongleLink
    private lateinit var screen: ScreenWatcher
    private lateinit var usb: UsbAutoSwitch
    private lateinit var guard: ForegroundWatcher

    override fun onCreate() {
        super.onCreate()
        createChannel()
        dongle = DongleLink(this) { state ->
            Live.dongle = state
            updateNotification()
        }
        screen = ScreenWatcher(this) { report ->
            Live.screen = report
            dongle.setScreen(CompanionProtocol.encodeScreen(report))
            updateNotification()
        }
        usb = UsbAutoSwitch(this) { updateNotification() }
        guard = ForegroundWatcher(this) { updateNotification() }
    }

    override fun onStartCommand(intent: Intent?, flags: Int, startId: Int): Int {
        val bluetooth = hasBluetoothPermission(this)
        val usbActive = UsbAutoSwitch.isActive(this) || DebugGuard.isActive(this)
        // startForegroundService() must be answered with startForeground() even when there is nothing to do.
        if (Build.VERSION.SDK_INT >= 34) {
            var types = 0
            if (bluetooth) types = types or ServiceInfo.FOREGROUND_SERVICE_TYPE_CONNECTED_DEVICE
            if (usbActive || types == 0) types = types or ServiceInfo.FOREGROUND_SERVICE_TYPE_SPECIAL_USE
            startForeground(NOTIFICATION_ID, buildNotification(), types)
        } else {
            // Before Android 14 types are optional and specialUse does not exist.
            startForeground(NOTIFICATION_ID, buildNotification())
        }
        if (!bluetooth && !usbActive) {
            stopSelf()
            return START_NOT_STICKY
        }
        if (!Live.running) {
            Live.running = true
            screen.start()
            dongle.start()
            Prefs.log(this, getString(R.string.log_service_started))
        } else {
            dongle.refresh()
        }
        usb.sync(reevaluate = intent?.action == ACTION_REEVALUATE)
        guard.sync()
        return START_STICKY
    }

    override fun onDestroy() {
        if (Live.running) {
            screen.stop()
            dongle.stop()
        }
        usb.stop()
        guard.stop()
        Live.running = false
        super.onDestroy()
    }

    override fun onBind(intent: Intent?): IBinder? = null

    private fun createChannel() {
        val channel = NotificationChannel(CHANNEL_ID, getString(R.string.channel_name), NotificationManager.IMPORTANCE_LOW)
        channel.setShowBadge(false)
        getSystemService(NotificationManager::class.java).createNotificationChannel(channel)
    }

    private fun updateNotification() {
        getSystemService(NotificationManager::class.java).notify(NOTIFICATION_ID, buildNotification())
    }

    private fun buildNotification(): Notification {
        val title = dongleText(this, Live.dongle)
        val open = PendingIntent.getActivity(this, 0, Intent(this, MainActivity::class.java), PendingIntent.FLAG_IMMUTABLE)
        val builder = Notification.Builder(this, CHANNEL_ID)
            .setSmallIcon(R.drawable.ic_usb)
            .setContentTitle(title)
            .setContentIntent(open)
            .setOngoing(true)
            .setForegroundServiceBehavior(Notification.FOREGROUND_SERVICE_IMMEDIATE)
        val guardApp = DebugGuard.engagedApp(this)
        if (guardApp != null) {
            builder.setContentText(getString(R.string.notif_guard_engaged, DebugGuard.appLabel(this, guardApp)))
        } else if (::usb.isInitialized && usb.running) {
            val adb = getString(if (SecureToggle.USB_DEBUGGING.read(this) == true) R.string.adb_on else R.string.adb_off)
            builder.setContentText(getString(R.string.notif_usb_option, adb))
        }
        return builder.build()
    }

    /** Process-wide state the screen reads. */
    object Live {
        @Volatile var running = false
        @Volatile var dongle: DongleState = DongleState.Searching
        @Volatile var screen: ScreenReport? = null
    }

    companion object {
        private const val CHANNEL_ID = "status"
        private const val NOTIFICATION_ID = 1
        const val ACTION_REEVALUATE = "io.github.ssicci.phoneedge.companion.REEVALUATE"

        fun hasBluetoothPermission(context: Context): Boolean =
            context.checkSelfPermission(Manifest.permission.BLUETOOTH_CONNECT) == PackageManager.PERMISSION_GRANTED

        fun start(context: Context, reevaluate: Boolean = false) {
            val intent = Intent(context, CompanionService::class.java)
            if (reevaluate) intent.action = ACTION_REEVALUATE
            context.startForegroundService(intent)
        }

        fun dongleText(context: Context, state: DongleState): String = when (state) {
            DongleState.PermissionMissing -> context.getString(R.string.dongle_permission)
            DongleState.BluetoothOff -> context.getString(R.string.dongle_bt_off)
            DongleState.NotPaired -> context.getString(R.string.dongle_not_paired)
            DongleState.Searching -> context.getString(R.string.dongle_searching)
            is DongleState.NoService -> context.getString(R.string.dongle_no_service)
            is DongleState.Connected -> context.getString(R.string.dongle_connected)
        }
    }
}
