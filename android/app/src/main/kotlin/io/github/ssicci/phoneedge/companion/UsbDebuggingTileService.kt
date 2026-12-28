package io.github.ssicci.phoneedge.companion

import android.app.PendingIntent
import android.content.Intent
import android.os.Build
import android.service.quicksettings.Tile
import android.service.quicksettings.TileService

/** Quick Settings tile that turns one debugging setting on or off by hand (needs the adb grant). */
abstract class DebuggingTileService(private val toggle: SecureToggle) : TileService() {

    override fun onStartListening() {
        refresh()
    }

    override fun onClick() {
        if (!SecureToggle.hasPermission(this)) {
            openApp()
            return
        }
        val on = toggle.read(this) ?: false
        UsbDebugging.set(this, toggle, !on, R.string.src_tile)
        refresh()
    }

    private fun refresh() {
        val tile = qsTile ?: return
        val on = toggle.read(this)
        tile.state = when {
            !SecureToggle.hasPermission(this) || on == null -> Tile.STATE_UNAVAILABLE
            on -> Tile.STATE_ACTIVE
            else -> Tile.STATE_INACTIVE
        }
        tile.label = getString(toggle.nameRes)
        tile.subtitle = getString(if (on == true) R.string.state_on else R.string.state_off)
        tile.updateTile()
    }

    @Suppress("DEPRECATION")
    @android.annotation.SuppressLint("StartActivityAndCollapseDeprecated") // The Intent form is only used before Android 14.
    private fun openApp() {
        val intent = Intent(this, UsbOptionsActivity::class.java).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)
        if (Build.VERSION.SDK_INT >= 34) {
            startActivityAndCollapse(PendingIntent.getActivity(this, 0, intent, PendingIntent.FLAG_IMMUTABLE))
        } else {
            startActivityAndCollapse(intent)
        }
    }
}

class UsbDebuggingTileService : DebuggingTileService(SecureToggle.USB_DEBUGGING)

class WirelessDebuggingTileService : DebuggingTileService(SecureToggle.WIRELESS_DEBUGGING)
