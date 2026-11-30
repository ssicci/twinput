package io.github.ssicci.twinput.mcp;

import android.accessibilityservice.AccessibilityServiceInfo;
import android.app.UiAutomation;
import android.graphics.Rect;
import android.os.HandlerThread;
import android.os.Looper;
import android.util.SparseArray;
import android.view.accessibility.AccessibilityNodeInfo;
import android.view.accessibility.AccessibilityWindowInfo;

import java.lang.reflect.Constructor;
import java.lang.reflect.Method;
import java.util.List;

/**
 * Dumps the accessibility tree of one display right away, without waiting for the screen to become idle.
 *
 * Run as shell with app_process: CLASSPATH=/data/local/tmp/twinput-uidump.jar app_process / io.github.ssicci.twinput.mcp.UiDump [displayId]
 *
 * `uiautomator dump` waits up to about 10 s for an idle screen and fails while a menu, animation or web page keeps
 * changing; it also reads only the focused window. This reads every application window of the given display (so both
 * panes of a split screen and the AI's virtual display, without moving input focus) and prints the same XML format
 * as uiautomator, so the server parses both the same way.
 *
 * It connects with FLAG_DONT_SUPPRESS_ACCESSIBILITY_SERVICES so the user's own accessibility services (e.g. a screen
 * reader) stay on while it runs.
 */
public final class UiDump {
    private static final int FLAG_DONT_SUPPRESS_ACCESSIBILITY_SERVICES = 1;

    public static void main(String[] args) throws Exception {
        int displayId = args.length > 0 ? Integer.parseInt(args[0]) : 0;
        HandlerThread thread = new HandlerThread("twinput-uidump");
        thread.start();
        UiAutomation automation = connect(thread.getLooper());
        try {
            AccessibilityServiceInfo info = automation.getServiceInfo();
            info.flags |= AccessibilityServiceInfo.FLAG_RETRIEVE_INTERACTIVE_WINDOWS
                    | AccessibilityServiceInfo.FLAG_INCLUDE_NOT_IMPORTANT_VIEWS
                    | AccessibilityServiceInfo.FLAG_REPORT_VIEW_IDS;
            automation.setServiceInfo(info);

            List<AccessibilityWindowInfo> windows = null;
            for (int attempt = 0; attempt < 20 && (windows == null || windows.isEmpty()); attempt++) {
                SparseArray<List<AccessibilityWindowInfo>> all = automation.getWindowsOnAllDisplays();
                windows = all.get(displayId);
                if (windows == null || windows.isEmpty()) Thread.sleep(50);
            }

            StringBuilder out = new StringBuilder(64 * 1024);
            out.append("<?xml version='1.0' encoding='UTF-8' standalone='yes' ?><hierarchy rotation=\"0\" display=\"")
               .append(displayId).append("\">");
            boolean any = false;
            if (windows != null) {
                // Application windows (activities and their dialogs), top-most first. Status bar, navigation bar and
                // keyboard windows are left out: they are not what the task is about.
                for (AccessibilityWindowInfo w : windows) {
                    if (w.getType() != AccessibilityWindowInfo.TYPE_APPLICATION) continue;
                    AccessibilityNodeInfo root = w.getRoot();
                    if (root == null) continue;
                    dump(root, out, 0);
                    any = true;
                }
                if (!any) {
                    for (AccessibilityWindowInfo w : windows) {
                        AccessibilityNodeInfo root = w.getRoot();
                        if (root != null) dump(root, out, 0);
                    }
                }
            }
            out.append("</hierarchy>");
            System.out.println(out);
        } finally {
            try { Method m = UiAutomation.class.getDeclaredMethod("disconnect"); m.setAccessible(true); m.invoke(automation); }
            catch (Throwable ignored) { }
            thread.quitSafely();
        }
        System.exit(0);
    }

    /** Same steps as uiautomator's UiAutomationShellWrapper, through reflection because these APIs are hidden. */
    private static UiAutomation connect(Looper looper) throws Exception {
        Class<?> connectionClass = Class.forName("android.app.UiAutomationConnection");
        Constructor<?> cc = connectionClass.getDeclaredConstructor();
        cc.setAccessible(true);
        Object connection = cc.newInstance();
        Class<?> iConnection = Class.forName("android.app.IUiAutomationConnection");
        Constructor<UiAutomation> uc = UiAutomation.class.getDeclaredConstructor(Looper.class, iConnection);
        uc.setAccessible(true);
        UiAutomation automation = uc.newInstance(looper, connection);
        Method connect;
        try {
            connect = UiAutomation.class.getDeclaredMethod("connect", int.class);
            connect.setAccessible(true);
            connect.invoke(automation, FLAG_DONT_SUPPRESS_ACCESSIBILITY_SERVICES);
        } catch (NoSuchMethodException e) {
            connect = UiAutomation.class.getDeclaredMethod("connect");
            connect.setAccessible(true);
            connect.invoke(automation);
        }
        return automation;
    }

    private static void dump(AccessibilityNodeInfo n, StringBuilder out, int depth) {
        if (depth > 60 || !n.isVisibleToUser()) return; // like uiautomator: only what is on screen
        Rect r = new Rect();
        n.getBoundsInScreen(r);
        out.append("<node text=\"").append(esc(n.getText()))
           .append("\" resource-id=\"").append(esc(n.getViewIdResourceName()))
           .append("\" class=\"").append(esc(n.getClassName()))
           .append("\" package=\"").append(esc(n.getPackageName()))
           .append("\" content-desc=\"").append(esc(n.getContentDescription()))
           .append("\" checkable=\"").append(n.isCheckable())
           .append("\" checked=\"").append(n.isChecked())
           .append("\" clickable=\"").append(n.isClickable())
           .append("\" focused=\"").append(n.isFocused())
           .append("\" scrollable=\"").append(n.isScrollable())
           .append("\" long-clickable=\"").append(n.isLongClickable())
           .append("\" editable=\"").append(n.isEditable())
           .append("\" bounds=\"[").append(r.left).append(',').append(r.top).append("][")
           .append(r.right).append(',').append(r.bottom).append("]\">");
        for (int i = 0; i < n.getChildCount(); i++) {
            AccessibilityNodeInfo c = n.getChild(i);
            if (c != null) dump(c, out, depth + 1);
        }
        out.append("</node>");
    }

    private static String esc(CharSequence s) {
        if (s == null) return "";
        StringBuilder b = new StringBuilder(s.length());
        for (int i = 0; i < s.length(); i++) {
            char c = s.charAt(i);
            switch (c) {
                case '&': b.append("&amp;"); break;
                case '<': b.append("&lt;"); break;
                case '>': b.append("&gt;"); break;
                case '"': b.append("&quot;"); break;
                case '\n': b.append("&#10;"); break;
                default:
                    if (c < 0x20 && c != '\t') b.append(' '); else b.append(c);
            }
        }
        return b.toString();
    }
}
