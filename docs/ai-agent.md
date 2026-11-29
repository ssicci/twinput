# Twinput MCP server (prototype): let an AI assistant use your phone

`Twinput.Mcp.exe` is a small [Model Context Protocol](https://modelcontextprotocol.io) server. With it, an AI assistant such as Claude Desktop or Claude Code can see the screen of an Android phone connected to the PC by USB, then tap, swipe, type and open apps on it. You can ask for things like "send 'running 10 minutes late' to Minji on KakaoTalk" or "turn on the hotspot", and the assistant works through the phone step by step and tells you what happened.

It is a prototype. It runs on its own and is not part of the Twinput tray app, though both can run at the same time.

## Requirements

- Windows PC with the phone connected by USB, **USB debugging** on and this PC allowed ("Always allow from this computer"). This is the same setup Twinput's USB link uses.
- Only one phone connected. To use one of several, set `ANDROID_SERIAL` in the server's environment (adb's own variable).
- Build output includes `adb.exe` and `scrcpy-server` under `tools\`. Run `tools/fetch-tools.ps1` before building if the repository's `tools\` folder is empty.

## Build

```powershell
dotnet publish src/Twinput.Mcp -c Release -r win-x64 --self-contained true -o src/Twinput.Mcp/bin/publish
```

The folder `src\Twinput.Mcp\bin\publish\` then holds `Twinput.Mcp.exe`, `twinput-mcp.json` and `tools\`. Keep them together; you can copy the whole folder anywhere.

Without an MCP client you can test it from a terminal:

```powershell
.\Twinput.Mcp.exe --cli status
.\Twinput.Mcp.exe --cli screen screen.jpg
.\Twinput.Mcp.exe --cli type "안녕하세요"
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

| Tool | What it does |
|---|---|
| `phone_screen` | Screenshot (JPEG, longer side about 1000 px). Also returns a numbered list of on-screen elements with text, description, id end, clickable/editable flags and center point, plus the foreground app, screen size, rotation and screen on/off. |
| `phone_tap` | Tap an element number from the latest `phone_screen`, or a point. |
| `phone_long_press` | Long-press an element or point. |
| `phone_swipe` | Swipe between two points. |
| `phone_scroll` | Scroll up, down, left or right, either the whole screen or inside one element. |
| `phone_type` | Type text into the focused field. Korean, emoji and any Unicode work. It can tap an element first and press Enter afterwards. |
| `phone_key` | back, home, recents, wake, sleep, power, volume_up, volume_down, mute, enter, delete, tab, notifications. |
| `phone_open_app` | Launch an app by its label as shown on the phone (for example `카카오톡`, `설정`) or by package name. |
| `phone_list_apps` | List launchable apps (label and package), with an optional filter. |
| `phone_status` | Connection, model, Android version, battery, screen state, foreground app. |

All coordinates are in screenshot pixels. Element centers in the list use the same pixels, so the assistant never has to convert to the phone's real resolution.

### How Korean text is typed

`adb shell input text` only handles ASCII. `phone_type` instead starts a private instance of the scrcpy server, the same one Twinput uses for its USB link. Through that server it sets the phone clipboard and sends a paste (`SET_CLIPBOARD` with paste). Afterwards it puts the previous clipboard text back; set `restoreClipboard` to `false` to skip that.

This private server can run while the Twinput tray app is connected, because the two share nothing:

- It has its own `scid`, so it gets its own abstract socket and adb forward port.
- It uses its own copy on the phone (`/data/local/tmp/twinput-mcp-scrcpy-server.jar`). scrcpy-server deletes its jar right after starting, so sharing a path with the tray app could break the tray app's start.
- Video, audio, UHID devices and clipboard auto-sync are off, so it creates no input devices and never touches the clipboard unless asked.

## Safety

- **Financial apps are blocked.** `twinput-mcp.json` lists Korean banking, brokerage, card and payment apps. While one of them is in the foreground, taps, swipes, typing and editing keys are refused and the reason goes back to the assistant. Back, home and the screen keys still work, so it can leave the app. Opening a blocked app is refused too. The default list is best effort: check package names with `phone_list_apps`, then add to `blockedPackages` or `blockedPackagePrefixes`. Point `TWINPUT_MCP_CONFIG` at another file to use a different list.
- **Confirmation first.** The server instructions and the tool descriptions tell the assistant to describe, and get your confirmation for, anything hard to undo: sending messages, deleting, paying, changing settings, calling. This is guidance to the model, not something the server enforces, so keep watching the phone.
- **Protected screens.** Apps that block screen capture (FLAG_SECURE) give a black screenshot. The server says so, and says when the screen is simply off.
- The server only talks to the phone over the local USB adb connection. Screenshots go to whatever AI service your assistant uses, so don't use it on screens you would not share.

## Limits

- The element list comes from `uiautomator dump`. It is unavailable while a video or animation keeps the screen busy; the screenshot still works, and the server says why.
- A locked phone with a PIN or pattern must be unlocked by you. The assistant should not enter it.
- In chat apps the Enter key may send the message instead of starting a new line.
- Some banking apps refuse to run at all while USB debugging is on. That is unrelated to the blocklist.
- Coordinates and element numbers refer to the latest `phone_screen`. After the screen changes or rotates, the assistant must look again.
- USB only. One phone at a time.
