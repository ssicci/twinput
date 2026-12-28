package io.github.ssicci.phoneedge.companion

import android.app.Activity
import android.content.Intent
import android.graphics.drawable.Drawable
import android.os.Bundle
import android.view.Gravity
import android.view.View
import android.view.ViewGroup
import android.widget.BaseAdapter
import android.widget.Button
import android.widget.CheckBox
import android.widget.ImageView
import android.widget.LinearLayout
import android.widget.ListView
import android.widget.TextView
import android.widget.Toast

/** Lets the user pick the apps during which debugging is turned off (Twinput has no built-in list). */
class AppPickerActivity : Activity() {

    private class App(val pkg: String, val label: String, val icon: Drawable)

    private val apps = mutableListOf<App>()
    private val picked = mutableSetOf<String>()
    private lateinit var adapter: Adapter

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        title = getString(R.string.picker_title)
        val root = LinearLayout(this).apply { orientation = LinearLayout.VERTICAL }
        val hint = TextView(this).apply {
            text = getString(R.string.picker_hint)
            val p = dp(16)
            setPadding(p, p, p, dp(8))
        }
        val list = ListView(this)
        adapter = Adapter()
        list.adapter = adapter
        root.addView(hint)
        root.addView(list, LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, 0, 1f))
        setContentView(root)
        MainActivity.applyInsets(root)

        picked += DebugGuard.pickedApps(this)
        Thread {
            val pm = packageManager
            val launcher = Intent(Intent.ACTION_MAIN).addCategory(Intent.CATEGORY_LAUNCHER)
            val found = pm.queryIntentActivities(launcher, 0)
                .map { it.activityInfo.applicationInfo }
                .distinctBy { it.packageName }
                .filter { it.packageName != packageName }
                .map { App(it.packageName, pm.getApplicationLabel(it).toString(), pm.getApplicationIcon(it)) }
                .sortedWith(compareByDescending<App> { it.pkg in picked }.thenBy { it.label.lowercase() })
            runOnUiThread {
                apps.clear()
                apps += found
                adapter.notifyDataSetChanged()
            }
        }.start()
    }

    private fun save() {
        DebugGuard.setPickedApps(this, picked.toSet())
        GuardShortcuts.update(this)
        CompanionService.start(this)
    }

    private fun dp(v: Int) = (v * resources.displayMetrics.density).toInt()

    private inner class Adapter : BaseAdapter() {
        override fun getCount() = apps.size
        override fun getItem(position: Int) = apps[position]
        override fun getItemId(position: Int) = position.toLong()

        override fun getView(position: Int, convertView: View?, parent: ViewGroup?): View {
            val row = (convertView as? LinearLayout) ?: LinearLayout(this@AppPickerActivity).apply {
                orientation = LinearLayout.HORIZONTAL
                gravity = Gravity.CENTER_VERTICAL
                setPadding(dp(16), dp(4), dp(8), dp(4))
                addView(ImageView(context), LinearLayout.LayoutParams(dp(36), dp(36)))
                addView(CheckBox(context).apply { setPadding(dp(8), 0, 0, 0) }, LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f))
                addView(Button(context, null, android.R.attr.borderlessButtonStyle).apply { text = getString(R.string.picker_shortcut) })
            }
            val app = apps[position]
            (row.getChildAt(0) as ImageView).setImageDrawable(app.icon)
            val box = row.getChildAt(1) as CheckBox
            val shortcut = row.getChildAt(2) as Button
            box.setOnCheckedChangeListener(null)
            box.text = app.label
            box.isChecked = app.pkg in picked
            shortcut.visibility = if (box.isChecked) View.VISIBLE else View.INVISIBLE
            box.setOnCheckedChangeListener { _, on ->
                if (on) picked += app.pkg else picked -= app.pkg
                shortcut.visibility = if (on) View.VISIBLE else View.INVISIBLE
                save()
            }
            shortcut.setOnClickListener {
                if (!GuardShortcuts.pin(this@AppPickerActivity, app.pkg)) {
                    Toast.makeText(this@AppPickerActivity, R.string.picker_shortcut_failed, Toast.LENGTH_LONG).show()
                }
            }
            return row
        }
    }
}
