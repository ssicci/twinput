# Twinput MCP server (prototype): let an AI assistant use your phone

`Twinput.Mcp.exe` is a small [Model Context Protocol](https://modelcontextprotocol.io) server. It lets an AI assistant such as Claude Desktop or Claude Code see and operate an Android phone connected to the PC by USB. You can ask for things like "send 'running 10 minutes late' to Minji on KakaoTalk" or "what is using my battery?". The assistant works through the phone step by step and reports back.

The assistant works on **your own screen**. You watch it open apps and press buttons as if you were doing it yourself with the mouse. When you ask for work in the background, it can use a **hidden screen** instead (`display: "virtual"`, a virtual display inside the phone). It opens apps there while you keep using the phone, and `phone_show_to_user` hands its result over to your screen.

It is a prototype. It runs on its own and is not part of the Twinput tray app, though both can run at the same time.

## Requirements

- Windows PC with the phone connected by USB, **USB debugging** on and this PC allowed ("Always allow from this computer"). This is the same setup Twinput's USB link uses.
- One phone connected. To use one of several, set `ANDROID_SERIAL` in the server's environment (adb's own variable).
- The build output includes `adb.exe` and `scrcpy-server` under `tools\`. Run `tools/fetch-tools.ps1` before building if the repository's `tools\` folder is empty.

## Build

```powershell
dotnet publish src/Twinput.Mcp -c Release -r win-x64 --self-contained true -o src/Twinput.Mcp/bin/publish
```

`src\Twinput.Mcp\bin\publish\` then holds `Twinput.Mcp.exe`, `twinput-mcp.json` and `tools\`. Keep them together; you can copy the whole folder anywhere.

Without an MCP client you can test it from a terminal. Steps given together run in one process, so the hidden screen survives between them; it closes, with its apps, when the process ends:

```powershell
.\Twinput.Mcp.exe --cli "settings battery" "screen battery.jpg" "back"
.\Twinput.Mcp.exe --cli "settings main" "tap 25" "type 블루투스"
```

## Register it

Replace `C:\path\to\publish` with the folder from the build step.

**Claude Code** (all projects for your user):

```powershell
claude mcp add twinput-phone --scope user -- "C:\path\to\publish\Twinput.Mcp.exe"
```

**Claude Desktop**: open Settings → Developer → Edit Config, which opens `claude_desktop_config.json`. Add:

```json
{
  "mcpServers": {
    "twinput-phone": {
      "command": "C:\\path\\to\\publish\\Twinput.Mcp.exe"
    }
  }
}
```

Restart Claude Desktop. The tools appear under the `twinput-phone` server.

## Tools

Most tools take `display` (`"main"`, the default, or `"virtual"`). Actions also take `include_image`.

| Tool | What it does |
|---|---|
| `phone_screen` | Look at a display: numbered element list (text, description, id end, flags, center point), foreground app and screen size. Adds a screenshot (JPEG, longer side about 1000 px) unless `image` is false. |
| `phone_tap`, `phone_long_press` | Tap or long-press an element number or a point. |
| `phone_swipe`, `phone_scroll` | Swipe between two points; scroll up, down, left or right (whole screen or inside one element). |
| `phone_type` | Type into the focused field, exactly as given, whatever keyboard language is active (Korean, English, emoji). `clear` replaces the field's text. It can tap an element first and press Enter afterwards, and warns when the field does not show the text. `mode: "keys"` presses hardware keyboard keys instead of pasting (US key positions, Korean as 2-set key positions; `hangul_toggle` presses the Korean/English key around Korean parts), for apps that ignore paste such as remote-desktop apps. |
| `phone_key_combo` | Press a key or combination on a hardware keyboard, for example `ctrl+l`, `shift+f10`, `ctrl+a, delete` (commas separate combos). Keys the phone keeps for itself (Esc = Back, Win combinations, Alt+Tab, Alt+F4) are refused unless `allow_phone_shortcuts` is set. |
| `phone_mouse_scroll`, `phone_mouse_click`, `phone_mouse_drag`, `phone_mouse_move` | Hardware mouse on your screen: wheel scroll (up, down, left, right, in ticks), left/right/middle click and double click, drag with a button held, and hover. Remote-desktop apps such as Parsec pass these on to the remote PC, where touch taps and swipes do not scroll or right-click. |
| `phone_do` | Several steps in one call, then one element list once the screen has settled: `tap <n>`, `tap <x> <y>`, `tap text:<text>`, `tap id:<resource id>`, `type <text>`, `key <name>` (or `back`, `home`, `enter`), `scroll up\|down\|left\|right`, `wait <ms>`; at most 12. `tap text:` and `tap id:` look at the screen as it is at that step, so they work after a step that changed it. When a step fails or the time runs out, the call stops there and says which steps were not done. |
| `phone_key` | Display keys: back, home, recents, enter, delete, tab. Phone-wide keys: wake, sleep, power, volume_up, volume_down, mute, notifications. |
| `phone_open_app` | Start an app by its label as shown on the phone (for example `카카오톡`, `설정`) or by package name. |
| `phone_open_settings` | Open a settings screen directly: battery, wifi, bluetooth, hotspot, display, sound, notifications, apps, app_details, location and more. |
| `phone_show_to_user` | Move the app open on the hidden screen to your screen, keeping its current page. If the app cannot be moved, it is started on your screen instead. |
| `phone_list_apps` | List launchable apps (label and package). |
| `phone_status` | Answers status questions without opening any screen: battery level and charging, Wi-Fi on/off and network name, Bluetooth, airplane mode, media and ring volume, screen on/off and locked, model, Android version, and the app on your screen and on the hidden screen. |

Every action waits for the screen to settle and returns the new element list, so the assistant rarely needs a separate look. If the list is identical to the one before the action, the result says the screen did not change, and the assistant is told not to repeat the action but to tell you what happened. The server's instructions tell it to read the element list first and ask for an image only when the list is not enough. All coordinates are in screenshot pixels, and element centers in the list use the same pixels.

## How it works

**The hidden screen.** The server starts its own copy of the scrcpy server (v5.0.1), the same program Twinput uses for its USB link, with `new_display`. That creates a virtual display that is never shown on the phone. scrcpy keeps the display only while it streams video, so the server reads the stream at 1 fps and throws it away. The display is created without system decorations, so it has no launcher or task bar of its own. On the hidden screen:

- apps start with `am start --display`, as a separate task (`MULTIPLE_TASK`), so an app you have open is not pulled off your screen;
- taps and keys go there with `input -d`, and screenshots come from `screencap -d`;
- the element list comes from a small helper (see below), or from `uiautomator dump` when the helper is missing.

**The element list.** The build includes `tools	winput-uidump.jar`, a dex file compiled from `src/Twinput.Mcp/Helper/UiDump.java` when an Android SDK and a JDK are found (`ANDROID_HOME` or `%LOCALAPPDATA%\Android\Sdk`). The server copies it to the phone and runs it with `app_process`. It reads the accessibility tree of the requested display at once. It does not wait for the screen to go idle as `uiautomator dump` does, and it does not need input focus. It reads every app window on that display, so both panes of a split screen are listed. Measured on the test phone: about 0.6 s per list, against about 2.5 s for `uiautomator dump`. It connects without switching off accessibility services you use (such as a screen reader); plain `uiautomator` turns them off while it runs. Without the SDK the jar is not built, and the server uses `uiautomator dump` (`TWINPUT_MCP_NO_HELPER=1` forces that).

**Keeping the screen on.** While the assistant works, and for 2 minutes after its last call, the server keeps the phone screen from timing out and locking. It runs a small scrcpy-server instance with `stay_awake`. That sets the system setting `stay_on_while_plugged_in`, and scrcpy's own clean-up process on the phone puts the previous value back when the instance ends, whatever the reason: stopped, the PC process killed, or the cable pulled. As a second safeguard, the previous value is also saved in `%LOCALAPPDATA%\Twinput\keep-screen-on.json`. If the setting is still on at the next start (for example, the phone rebooted meanwhile), it is put back then. The tray app's "keep screen on while connected" option works the same way and shares that file: when one of them stops while the other still keeps the screen on, the setting stays on, and the last one to stop puts your value back. Your setting is never changed for good. This only prevents the screen from timing out; it does not wake a screen that is already off or unlock the phone.

The display is phone-sized (at most 1080x2160) and never larger than your main screen. uiautomator clips element bounds to the main screen's size; on a test phone, elements below the main screen's height came back with empty bounds. That also means a two-pane layout on an unfolded foldable shows up as the normal one-pane phone layout here, with every element listed.

**Typing.** All text, English included, is put on the phone clipboard and pasted (`SET_CLIPBOARD` with paste). Key events would pass through the keyboard app's current layout: with the Korean layout active, "USB A to C" came out as "ㅕ뉴 ㅁ 새 ㅊ". A paste goes in exactly as given. The previous clipboard text is put back afterwards; set `restoreClipboard` to `false` to skip that. Text goes to whichever display the server's scrcpy instance belongs to. `clear: true` selects everything in the field first (Ctrl+A), so the paste replaces it; with empty text, the field is emptied. After typing, the result checks the focused field. It warns when the field does not show the typed text, or when no text field has input focus, because then the text and any delete went nowhere (seen with a search box that showed text without being focused).

**The latest picture of your screen.** While tools are being called, and for 30 seconds after the last one, the phone streams pictures of your screen at screenshot size (`screenrecord --output-format=frames`, raw RGB frames). The phone sends a frame only when the screen changes, so the latest frame is the current screen once no new frame has arrived for 250 ms. A screenshot then costs no capture (measured: a `phone_screen` call with an image took 0.9 s instead of about 1.55 s with `screencap`), and the frame timing tells `phone_do` when the screen has settled. The server falls back to `screencap` for the hidden screen, a dark screen, the first second after the stream starts, and right after the screen size or rotation changed (the stream is then restarted for the new size). scrcpy-server would send the same pictures only as compressed video, which would need a video decoder in the server. `TWINPUT_MCP_NO_FRAMES=1` turns the stream off.

**Running next to the tray app.** The two scrcpy instances share nothing:

- each has its own `scid`, so its own socket and adb forward port;
- each has its own jar path on the phone. scrcpy-server deletes its jar right after starting, so a shared path could break the other program's start;
- this server creates no input devices and turns clipboard auto-sync off.

## Safety

- **Confirmation first.** The server instructions and tool descriptions tell the assistant to describe, and get your confirmation for, anything hard to undo: sending messages, deleting, paying, changing settings, calling. This is guidance to the model, not something the server enforces, so keep an eye on what it does.
- **Protecting sensitive apps is the apps' job.** Twinput keeps no block list. Banking, brokerage and authentication apps protect themselves: many block screen capture or refuse to run while USB debugging is on.
- **Protected screens.** An app that blocks screen capture (FLAG_SECURE) gives a black screenshot, and the server says so. A brief black frame while a screen is changing is retried first. Such apps may also refuse to show content on the hidden screen.
- **Screen recording.** The frame stream (during tool calls and for 30 seconds after) mirrors your screen the way a screen recorder does. Android 15 and later can tell apps that they are being recorded, so an app that watches for that may react, for example by hiding its content (not checked with such an app yet). Protected (FLAG_SECURE) windows come out black, as in a screenshot.
- The server talks to the phone only over the local USB adb connection. Screenshots go to whatever AI service your assistant uses, so don't use it on screens you would not share.

## Five-second answers

The phone reacts to almost everything within 5 seconds, so **every tool call answers within 5 seconds**. The call returns whatever it has by then, and says what did not fit:

- Every adb command and every wait inside a call gets only what is left of those 5 seconds. A command that runs out is killed, together with its child processes.
- The element list is the slow part when the helper is missing. `uiautomator dump` first waits for the screen to stop changing; while a long-press menu, an animation or a video keeps it busy, it would wait about 11 seconds. The server cuts it off and stops the leftover process on the phone. A screenshot taken at the same time is sent instead, with a note such as "element list timed out after 3.6 s: the screen did not settle".
- Because the helper does not wait for the screen to settle, an element list that looks unchanged right after an action is read once more before the result says "the screen did not change".
- If a call somehow runs past the limit anyway, the server answers with a timeout message and cleans up in the background.
- The AI display and the app list take a few seconds to start the first time. They start in the background, and a call that comes too early says "starting, call again".

## Locked phone

Before an action on your screen, the server wakes a dark phone and clears the lock screen by itself, the way you would with Twinput's mouse and keyboard. When the screen is already on and no lock screen shows, it sends nothing.

1. A dark screen is woken with Shift on the hardware keyboard, falling back to the wake key.
2. Before touching the lock screen, the server asks the phone whether getting past it needs a credential (`dumpsys trust`: `deviceLocked`). When it does (a PIN, pattern or password, and Smart Lock or another trust agent is not keeping the phone unlocked), the server sends no swipe, tap or key at all: a swipe would only raise the PIN pad, and its first press could land on one of the keys. The action is not run, and the result says what the lock screen asks for ("The lock screen asks for a PIN, so the action was not done.").
3. Only when no credential is needed (no PIN set, or Smart Lock keeps the phone trusted) does the server drag the lock screen upward with the hardware mouse. If the lock screen is still there, it tries once more with a touch swipe; if it is still there after that, the action is not run.

The server never enters a PIN, pattern or password, and the server instructions tell the assistant to tell you instead. Waking and swiping fit in one call together with the action (measured on the test phone: dark screen, wake, swipe and opening a settings page in 4.6 s). If too little of the 5-second budget is left, the result says the phone is awake and unlocked and the action should be called again. `phone_status` and `phone_screen` report the screen and lock screen state.

## Call log

Each tool call writes a `start` line and an end line to `%LOCALAPPDATA%\Twinput.Mcp\mcp-calls.log`. The end line has the duration, error or not, any timeout or lock note, or `CANCELLED by the client`. A `start` without an end shows a call that never finished; no `start` at all means the request never reached the server. Arguments and screen content are never written. The file is kept under 1 MB.

The server serializes calls, but the lock is a lease that ends with the call's 5-second budget. A call that somehow overruns releases it at that point, so later calls never queue behind a stuck one.

## Limits

- **Focus is shared (only without the helper).** Android keeps one input focus for all displays, and `uiautomator dump` reads only the focused window. In that case, before reading the hidden screen, the server sends a touch-down followed by a cancel to its center. That moves focus to it without clicking anything. If you are typing on the phone at that moment, your keyboard may close until you tap your field again. The server also checks that the element list it got belongs to the right screen, and says so when it does not.
- **The "copied" message appears on your screen.** Every paste makes the phone show a short "copied" toast on your screen, even when the paste happens on the hidden screen. scrcpy-server sets the clipboard through the normal clipboard service and offers no way to suppress it. The paste is kept anyway because it is the only way the text goes in exactly as given, whatever the keyboard language.
- **Speed.** With the helper, an element list takes about 0.6 s, a key or tap with its new list about 1.2 s, and starting an app about 1.6-2.2 s. Without it, every list costs about 2.5 s (`uiautomator dump` starts a Java process and waits for an idle screen). Asking for an image adds about 0.5 s.
- **The assistant's manners.** The server instructions ask it to answer status questions from `phone_status` instead of opening screens. They also ask it to leave your own dialogs, tabs and unfinished work alone, and to use a new tab or screen instead.
- **Main screen.** With `display: "main"`, a two-pane layout (for example Settings on an unfolded foldable) lists only the focused pane. While a video or animation keeps your screen busy, the element list can be unavailable; the screenshot still works, and the server says why.
- **What gets closed.** Apps on the hidden screen are closed when the server stops. `phone_show_to_user` first tries to move the app with its current page (`am display move-stack`); when that is refused, it starts the app fresh on your screen.
- **Coordinates.** Coordinates and element numbers refer to the latest result for that display; after the screen changes, use the new list.
- USB only. One phone at a time.
