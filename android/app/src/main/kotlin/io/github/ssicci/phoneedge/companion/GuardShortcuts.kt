package io.github.ssicci.phoneedge.companion

import android.content.Context
import android.content.Intent
import android.content.pm.ShortcutInfo
import android.content.pm.ShortcutManager
import android.graphics.Bitmap
import android.graphics.Canvas
import android.graphics.drawable.Icon

/** "Turn off debugging and open <app>" shortcuts for the picked apps. */
object GuardShortcuts {

    private fun info(context: Context, pkg: String): ShortcutInfo? {
        val pm = context.packageManager
        val app = try { pm.getApplicationInfo(pkg, 0) } catch (_: Exception) { return null }
        val label = pm.getApplicationLabel(app).toString()
        val intent = Intent(context, GuardLaunchActivity::class.java)
            .setAction(GuardLaunchActivity.ACTION)
            .putExtra(GuardLaunchActivity.EXTRA_PACKAGE, pkg)
        return ShortcutInfo.Builder(context, "guard:$pkg")
            .setShortLabel(context.getString(R.string.shortcut_short, label))
            .setLongLabel(context.getString(R.string.shortcut_long, label))
            .setIcon(Icon.createWithBitmap(iconBitmap(pm.getApplicationIcon(app))))
            .setIntent(intent)
            .build()
    }

    private fun iconBitmap(d: android.graphics.drawable.Drawable): Bitmap {
        val size = 192
        val bmp = Bitmap.createBitmap(size, size, Bitmap.Config.ARGB_8888)
        d.setBounds(0, 0, size, size)
        d.draw(Canvas(bmp))
        return bmp
    }

    /** Asks the launcher to put a shortcut on the home screen (the launcher asks the user). */
    fun pin(context: Context, pkg: String): Boolean {
        val sm = context.getSystemService(ShortcutManager::class.java)
        val shortcut = info(context, pkg) ?: return false
        return sm.isRequestPinShortcutSupported && sm.requestPinShortcut(shortcut, null)
    }

    /** Long-press shortcuts on the app icon for the first few picked apps; old pins of removed apps are disabled. */
    fun update(context: Context) {
        val sm = context.getSystemService(ShortcutManager::class.java)
        val picked = DebugGuard.pickedApps(context)
        val list = picked.sorted().mapNotNull { info(context, it) }.take(sm.maxShortcutCountPerActivity.coerceAtMost(4))
        try {
            sm.dynamicShortcuts = list
            val gone = sm.pinnedShortcuts.map { it.id }.filter { it.removePrefix("guard:") !in picked }
            if (gone.isNotEmpty()) sm.disableShortcuts(gone, context.getString(R.string.shortcut_removed))
            sm.enableShortcuts(picked.map { "guard:$it" })
        } catch (_: IllegalStateException) {
            // Rate-limited while in the background; the next change tries again.
        }
    }
}
