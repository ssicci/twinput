package io.github.ssicci.phoneedge.companion

import android.Manifest
import android.annotation.SuppressLint
import android.content.BroadcastReceiver
import android.content.Context
import android.content.IntentFilter
import android.os.Build

/** The few calls that differ between Android 12 (minSdk 31) and newer versions. */
object Compat {

    /** Registers a receiver for system broadcasts (not exported where Android supports the flag). */
    @SuppressLint("UnspecifiedRegisterReceiverFlag") // Before Android 13 there is no flag, and none is needed.
    fun registerSystemReceiver(context: Context, receiver: BroadcastReceiver, filter: IntentFilter) {
        if (Build.VERSION.SDK_INT >= 33) {
            context.registerReceiver(receiver, filter, Context.RECEIVER_NOT_EXPORTED)
        } else {
            context.registerReceiver(receiver, filter)
        }
    }

    /** Runtime permissions the main screen asks for: "Nearby devices", and notifications from Android 13. */
    fun runtimePermissions(): List<String> =
        if (Build.VERSION.SDK_INT >= 33) {
            listOf(Manifest.permission.BLUETOOTH_CONNECT, Manifest.permission.POST_NOTIFICATIONS)
        } else {
            listOf(Manifest.permission.BLUETOOTH_CONNECT)
        }
}
