package io.github.ssicci.phoneedge.companion

import android.app.usage.UsageEvents
import android.app.usage.UsageStatsManager
import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import android.content.IntentFilter
import android.os.Handler
import android.os.Looper
import android.os.PowerManager
import android.util.Log

/**
 * Finds the app on screen from "Usage access" events (no accessibility service) and hands it to
 * [DebugGuard]. Polls only while the screen is on.
 */
class ForegroundWatcher(private val context: Context, private val onChange: () -> Unit) {

    private val handler = Handler(Looper.getMainLooper())
    private val usage = context.getSystemService(UsageStatsManager::class.java)
    private val power = context.getSystemService(PowerManager::class.java)
    private var foreground: String? = null
    private var lastEventTime = 0L
    private var lastReported: String? = null
    var running = false
        private set

    private val poll = object : Runnable {
        override fun run() {
            check()
            if (running && power.isInteractive) handler.postDelayed(this, POLL_MS)
        }
    }

    private val screenReceiver = object : BroadcastReceiver() {
        override fun onReceive(c: Context, intent: Intent) {
            handler.removeCallbacks(poll)
            if (intent.action == Intent.ACTION_SCREEN_ON) handler.post(poll)
        }
    }

    /** Starts or stops to match [DebugGuard.isActive]. */
    fun sync() {
        val want = DebugGuard.isActive(context)
        if (want && !running) {
            running = true
            val filter = IntentFilter().apply {
                addAction(Intent.ACTION_SCREEN_ON)
                addAction(Intent.ACTION_SCREEN_OFF)
            }
            Compat.registerSystemReceiver(context, screenReceiver, filter)
            // Start from the last hour, so the app already on screen is known.
            lastEventTime = System.currentTimeMillis() - 60 * 60 * 1000L
            handler.post(poll)
        } else if (!want && running) {
            stop()
        }
    }

    fun stop() {
        if (!running) return
        running = false
        context.unregisterReceiver(screenReceiver)
        handler.removeCallbacks(poll)
    }

    private fun check() {
        val now = System.currentTimeMillis()
        try {
            val events = usage.queryEvents(lastEventTime - OVERLAP_MS, now)
            val e = UsageEvents.Event()
            var newest = lastEventTime
            while (events.getNextEvent(e)) {
                if (e.timeStamp <= lastEventTime) continue
                if (e.eventType == UsageEvents.Event.ACTIVITY_RESUMED) foreground = e.packageName
                if (e.timeStamp > newest) newest = e.timeStamp
            }
            lastEventTime = newest
        } catch (ex: RuntimeException) {
            Log.w(TAG, "usage events: $ex")
        }
        if (foreground != lastReported) {
            Log.i(TAG, "foreground ${foreground ?: "-"}")
            lastReported = foreground
        }
        val wasEngaged = DebugGuard.isEngaged(context)
        DebugGuard.onForeground(context, foreground)
        if (DebugGuard.isEngaged(context) != wasEngaged) onChange()
    }

    private companion object {
        const val TAG = "TwinputCompanion"
        const val POLL_MS = 500L
        const val OVERLAP_MS = 2_000L
    }
}
