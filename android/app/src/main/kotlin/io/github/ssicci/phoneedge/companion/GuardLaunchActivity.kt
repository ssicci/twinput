package io.github.ssicci.phoneedge.companion

import android.app.Activity
import android.content.Intent
import android.os.Bundle
import android.widget.Toast

/**
 * Target of the "turn off debugging and open" shortcuts: turns USB and wireless debugging off
 * first, then opens the picked app, so the app never sees debugging on even if it checks at once.
 * It only ever turns debugging off and opens apps the user picked.
 */
class GuardLaunchActivity : Activity() {

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        val pkg = intent.getStringExtra(EXTRA_PACKAGE)
        val launch = pkg?.let { packageManager.getLaunchIntentForPackage(it) }
        when {
            pkg == null || launch == null || pkg !in DebugGuard.pickedApps(this) -> {
                startActivity(Intent(this, UsbOptionsActivity::class.java))
            }
            !DebugGuard.isActive(this) -> {
                // Without the watcher nothing would turn debugging back on afterwards.
                Toast.makeText(this, R.string.shortcut_not_ready, Toast.LENGTH_LONG).show()
                startActivity(Intent(this, UsbOptionsActivity::class.java))
            }
            else -> {
                DebugGuard.engageForShortcut(this, pkg)
                CompanionService.start(this)
                startActivity(launch.addFlags(Intent.FLAG_ACTIVITY_NEW_TASK))
            }
        }
        finish()
    }

    companion object {
        const val ACTION = "io.github.ssicci.phoneedge.companion.OPEN_GUARDED"
        const val EXTRA_PACKAGE = "package"
    }
}
