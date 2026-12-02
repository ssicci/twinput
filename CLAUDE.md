# Twinput

A Windows tray app that sends the mouse and keyboard to a USB-connected Android phone when the laptop cursor crosses the right edge of the screen.
Terms follow `CONTEXT.md`. A `CONTEXT.md` in a parent folder, if any, does not apply to this project.

## Decisions

- Reference device: Samsung Galaxy Z Fold7 (Android 16, One UI 8). The phone is on the mobile network and the laptop is on the office Wi-Fi, so they are not on the same network.
- The first link is a USB cable + ADB. Mouse and keyboard input needs nothing installed on the phone.
- Optional phone companion app (decided 2026-11-25): banking and brokerage apps refuse to run while USB debugging is on, so a small Android app turns USB debugging on when a USB data connection appears and off when it goes away. Twinput grants it `WRITE_SECURE_SETTINGS` once over adb. adb's own "always allow this computer" authorization is what keeps other PCs out. The app needs a foreground service (persistent notification) and Samsung's "unrestricted" battery setting. Twinput must keep working without it. Since 2026-12-01 this USB-debugging switching is an option for the USB link only (see "Companion app's role" below).
- Phone input goes through the scrcpy server's (Apache 2.0) control protocol, which creates a UHID virtual mouse and keyboard. scrcpy's window and mirroring are not used.
- scrcpy's OTG (AOA) mode is excluded because it needs a USB driver swap on Windows.
- Wireless link (decided 2026-11-27): a **Waveshare ESP32-S3-Zero** dongle on the PC's USB port acts as a BLE keyboard + mouse (HID over GATT) to the phone, as another implementation of `IPhoneLink`. The laptop's built-in Bluetooth cannot do this: spike 3 (`spike/Twinput.BtHidSpike3`) showed Windows delivers read/subscribe requests for an app's custom GATT service but never for an app-published HID service (0x1812).
  - The phone bonds with the dongle, not with the PC, so the dongle can move between PCs without re-pairing. The dongle advertises as "Twinput" with a keyboard/mouse appearance.
  - Firmware (decided 2026-11-30): the dongle is meant to become a finished product sold with its firmware already installed, so users never flash a board themselves.
  - Firmware update (decided 2026-12-02): every Twinput release carries the dongle firmware built from the same commit (CI builds it; it is also a release asset). When a plugged-in Twinput dongle reports an older version, the app offers the update and writes it over the dongle's USB serial port (the ESP32-S3 ROM bootloader, entered with the DTR/RTS reset, so no BOOT button). The update keeps the dongle's pairings (NVS is not erased), shows progress, and can simply be retried after an interruption because the ROM bootloader cannot be overwritten. The app never writes firmware to a board that does not answer as a Twinput dongle; a blank board is flashed only through an explicit developer command (used to prepare dongles before handing them out).
  - Default experience needs no phone app: the phone screen size comes from a default or a model choice, and a hotkey returns to the laptop as a fallback. The phone companion app is optional; when installed it reports screen size and rotation to the dongle over BLE for exact edge crossing.
  - The dongle is the product's default link (decided 2026-11-30). The USB/adb link needs USB debugging, which banking and security apps treat as a risk, so Twinput must never present turning on USB debugging as the normal way to use the product. The USB/adb link stays as a secondary link.
  - Pairing (decided 2026-12-01): the dongle refuses new pairings by default. The tray menu's "Pair a new phone" opens pairing for 60 seconds. Pairing uses a passkey the way an ordinary Bluetooth keyboard pairs (decided 2026-12-02): the dongle acts as a keyboard-only device, the phone shows a 6-digit number, and the user types it into Twinput's pairing window on the PC, which hands it to the dongle. (The PC showing the number for the user to type on the phone was tried first and fails on the Galaxy Z Fold7.) Every dongle advertises the same name, "Twinput" (decided 2026-12-02): only a dongle with its pairing window open is listed, and pairing needs the number typed on the PC holding that dongle, so choosing someone else's dongle simply fails. This must be in place before any dongle is handed to another person.
  - Phone model choice (decided 2026-12-01): without the companion app, the screen size comes from a phone model the user picks in the app's settings; the companion app's reports override it.
  - Companion app's role (decided 2026-12-01): its main job is reporting screen size, orientation and fold state to the dongle over BLE through a platform-neutral custom GATT service (an iOS app must be able to use the same service). It must work without developer options or USB debugging: normal APIs, the "Nearby devices" permission, a foreground service and no battery restriction. The USB-debugging features (switching USB debugging, the `WRITE_SECURE_SETTINGS` grant over adb) become an option used only with the USB link. Users install it as an APK for now and from the Play Store later; it must work right after install without further steps. Until the Play Store (decided 2026-12-02): every release also publishes the signed APK as its own asset (`Twinput-Companion.apk`), and the tray menu's "Get the phone helper app…" shows a QR code for its download address, so installing it needs neither USB debugging nor developer options.
  - iOS (decided 2026-12-01): the dongle is standard HID over GATT, so iPhone and iPad are target devices, to be verified on real devices (iPhone needs AssistiveTouch for a pointer; Korean/English switching must be checked). An iOS companion app (CoreBluetooth) may come later and uses the same GATT service.
- Product name (decided 2026-11-27): **Twinput** (twin + input; Korean "트윈풋"), formerly PhoneEdge. The Velopack package id is `Twinput`; Twinput imports an old PhoneEdge install's settings on first run. The companion app keeps its Android application id `io.github.ssicci.phoneedge.companion` so installed copies keep updating and keep their permission.
- AI phone agent (`src/Twinput.Mcp`, decided 2026-11-29): Twinput does not keep its own block list of finance or authentication apps. Protecting those apps is the apps' own job (screen-capture blocking, debugging detection); the server only carries the general instruction to confirm irreversible actions with the user.
  - Default display (decided 2026-11-30): the user's own screen (`main`). The user expects to watch the assistant work the phone as if clicking with the mouse; the hidden virtual display is an opt-in.
  - Time budget (decided 2026-11-29): a phone reacts to an action within about 5 seconds, so every tool call returns within 5 seconds with whatever it has (marking what timed out) instead of waiting longer; no tool waits or retries without a hard limit.
- Language: C# / .NET 8. The app targets `net8.0-windows10.0.19041.0`.

## Folders and ownership

| Path | Owner | Contents |
|---|---|---|
| `src/Twinput.Contracts/` | Management session | The contract between the two modules. Other sessions must not edit it |
| `src/Twinput.Phone/`, `tests/Twinput.Phone.Tests/`, `spike/`, `tools/` (except the items below), `docs/phase0.md` | Phone engine session (Opus) | ADB, scrcpy server, UHID, phone cursor tracking |
| `src/Twinput.Mcp/`, `tests/Twinput.Mcp.Tests/` | Phone engine session (Opus) | Prototype MCP server that lets an AI assistant see and operate the phone over adb |
| `src/Twinput.App/`, `tests/Twinput.App.Tests/` | Windows input app session (Sonnet) | Hooks, edge detection, HID conversion, tray UI, update UI |
| `android/`, `docs/companion.md` | Phone companion app session (Opus) | Android app (Kotlin), its build and signing setup |
| `firmware/`, `docs/dongle.md` | Dongle firmware session (Opus) | ESP32-S3-Zero firmware (BLE keyboard + mouse), its build and flashing. It runs on another PC where the board is plugged in, so with the user's approval it pushes its own paths to the `dongle-firmware` branch (decided by the user 2026-11-30); the management session merges it |
| `.github/`, `scripts/`, `Directory.Build.props`, `CHANGELOG.md`, `README.md`, `README.ko.md`, `THIRD-PARTY-NOTICES.md`, `docs/images/`, `tools/*.ps1`, `tools/versions.json` | Windows input app session (Sonnet) | Installer, release automation, documentation |

## Rules for every session

- Create and edit files only in your own paths. Read other paths only.
- If the contract (`IPhoneLink`) must change, do not edit it. Describe the needed change and the reason in your final report.
- Do not create a `.sln` file. Each session builds and tests only its own `.csproj`.
- Repository: https://github.com/ssicci/twinput (public; renamed from `phone-edge`, the local folder keeps its old name). Only the management session commits, pushes, tags and releases. Other sessions only edit files and do not change repository state with git commands (read-only commands such as `git status` and `git diff` are fine).
- The repository is public: do not put phone serial numbers, user paths or company information in code, tests or documents.
- Do not touch files outside this folder (`phone-edge/`).
- **Language**:
  - Documents (`.md`) are written in English. The exceptions are `README.ko.md` (the Korean README, which must keep the same structure as `README.md`) and `CHANGELOG.md`, which is English followed by Korean for each version (a `---` line separates them) because the app's update window shows the part in the current language.
  - The app UI is shown in Korean or English (Windows display language by default, selectable from the tray menu). Every user-visible string lives in `src/Twinput.App/Resources/Strings.resx` (English, the default) and `Strings.ko.resx` (Korean). Add every new string to **both** files and reach it through `L.T("Key")`; never hard-code UI text. Logs and the phone engine's `Detail` text stay untranslated (developer-facing).
  - Session reports to the user are in Korean.
- Documentation images live in `docs/images/en/` and `docs/images/ko/` (one set per language). Regenerate the PNGs with `pwsh scripts/make-docs-images.ps1` after changing the app UI or any text. The SVG diagrams are hand-written, one copy per language.
- WinForms windows in this tray app are opened with `Show()` (modeless). A button's `DialogResult` does not close a modeless window, so every closing button must set `DialogResult` and call `Close()` in its `Click` handler, and its test must assert that the window actually closed (this bug shipped twice: the help window in 0.3 and the phone position window in 0.7.0).
- Token economy: read only the files you need, do not write separate planning or analysis documents, and keep the final report within 15 lines (done / not done / how it was verified / requests to the management session).
