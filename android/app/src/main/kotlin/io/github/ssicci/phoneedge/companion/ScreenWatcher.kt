package io.github.ssicci.phoneedge.companion

import android.content.Context
import android.content.pm.PackageManager
import android.graphics.Point
import android.hardware.display.DisplayManager
import android.os.Handler
import android.os.Looper
import android.util.Log
import android.view.Display
import android.view.WindowManager
import androidx.core.util.Consumer
import androidx.window.java.layout.WindowInfoTrackerCallbackAdapter
import androidx.window.layout.FoldingFeature
import androidx.window.layout.WindowInfoTracker
import androidx.window.layout.WindowLayoutInfo

/**
 * Follows the size, rotation and fold state of the display the mouse pointer is on (the default
 * display; on a Galaxy Fold the cover and main screens both appear as display 0).
 */
class ScreenWatcher(private val context: Context, private val onChange: (ScreenReport) -> Unit) {

    private val handler = Handler(Looper.getMainLooper())
    private val displays = context.getSystemService(DisplayManager::class.java)
    private val isFoldable = context.packageManager.hasSystemFeature(PackageManager.FEATURE_SENSOR_HINGE_ANGLE)
    private var hinge: Hinge? = null
    private var layoutKnown = false
    private var last: ScreenReport? = null
    private var tracker: WindowInfoTrackerCallbackAdapter? = null
    private var windowContext: Context? = null

    private val displayListener = object : DisplayManager.DisplayListener {
        override fun onDisplayAdded(displayId: Int) {}
        override fun onDisplayRemoved(displayId: Int) {}
        override fun onDisplayChanged(displayId: Int) {
            if (displayId == Display.DEFAULT_DISPLAY) emit()
        }
    }

    private val layoutListener = Consumer<WindowLayoutInfo> { info ->
        val feature = info.displayFeatures.filterIsInstance<FoldingFeature>().firstOrNull()
        hinge = when (feature?.state) {
            FoldingFeature.State.FLAT -> Hinge.FLAT
            FoldingFeature.State.HALF_OPENED -> Hinge.HALF_OPENED
            else -> null
        }
        layoutKnown = true
        emit()
    }

    fun start() {
        displays.registerDisplayListener(displayListener, handler)
        try {
            // Jetpack WindowManager needs a visual context; a window context covers the whole display
            // without adding a window, so it works from a service.
            val display = displays.getDisplay(Display.DEFAULT_DISPLAY)
            val wc = context.createWindowContext(display, WindowManager.LayoutParams.TYPE_APPLICATION_OVERLAY, null)
            val adapter = WindowInfoTrackerCallbackAdapter(WindowInfoTracker.getOrCreate(wc))
            adapter.addWindowLayoutInfoListener(wc, context.mainExecutor, layoutListener)
            windowContext = wc
            tracker = adapter
        } catch (e: RuntimeException) {
            Log.w(TAG, "fold state unavailable: $e")
        }
        emit()
    }

    fun stop() {
        displays.unregisterDisplayListener(displayListener)
        tracker?.removeWindowLayoutInfoListener(layoutListener)
        tracker = null
        windowContext = null
    }

    @Suppress("DEPRECATION") // getRealSize: the logical size the pointer moves in, also from a service.
    fun current(): ScreenReport {
        val display = displays.getDisplay(Display.DEFAULT_DISPLAY)
        val size = Point()
        display.getRealSize(size)
        val fold = if (layoutKnown) Fold.from(hinge, isFoldable) else Fold.UNKNOWN
        return ScreenReport(size.x, size.y, display.rotation, fold)
    }

    private fun emit() {
        val now = current()
        if (now == last) return
        last = now
        onChange(now)
    }

    private companion object {
        const val TAG = "TwinputCompanion"
    }
}
