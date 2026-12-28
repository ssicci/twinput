# Twinput Companion (phone app)

Twinput Companion is a small, optional Android app. Its main job is to **tell the Twinput dongle the phone's screen size, rotation and fold state**, so the pointer crosses between the PC and the phone at exactly the right edge even after rotating or folding. Without it, Twinput uses the phone model chosen in its settings.

It works right after install, with no developer options and no USB debugging: ordinary APIs, the "Nearby devices" permission, a foreground service and the Unrestricted battery setting.

A second, optional feature is only for the USB/adb link: it can turn USB debugging on when a USB data cable to the computer is connected and off when it is unplugged (banking apps refuse to run while USB debugging is on). It is off by default and needs a permission granted over adb.

Source: [`android/`](../android). Application id: `io.github.ssicci.phoneedge.companion` (kept from the PhoneEdge name so installed copies keep updating and keep their permission).

## How it works

### Dongle link (main feature)

1. A foreground service (`CompanionService`, type `connectedDevice`) runs all the time with one persistent notification ("Connected to the dongle", "Looking for the dongle…", …). It starts when the app is opened, after boot (`BOOT_COMPLETED`) and after the app is updated (`MY_PACKAGE_REPLACED`). It does not run while "Nearby devices" is denied and the USB option is off.
2. **Finding the dongle**: the phone is already bonded with the dongle as a Bluetooth keyboard/mouse (paired from Twinput's "Pair a new phone"). The app looks only at **bonded** LE devices whose name starts with `Twinput` or that list the companion service UUID. No scanning, so no location or `BLUETOOTH_SCAN` permission. For each candidate it opens a GATT client with `autoConnect=true` on the dongle's existing link; the one that has the companion service `6d3f0001-2a4b-4c8e-9a1f-7e5b3c9d2f10` is used. Bluetooth on/off, new bonds and ACL connections trigger a re-check.
3. **After every connect** (the dongle forgets everything on disconnect), it reads Info (`6d3f0004`, e.g. `Twinput fw=0.4.1 companion=1`, shown on the screen), writes Model (`6d3f0003`, `Build.MODEL` cut to 20 UTF-8 bytes) and writes Screen (`6d3f0002`, the 8-byte value in [docs/dongle.md](dongle.md#companion-service-phone-app--dongle)). Writes use Write With Response, one at a time, with a 5 s time limit.
4. **On every change** of size, rotation or fold state, Screen is written again (only if the value changed). Sources:
   - Size and rotation: `DisplayManager.DisplayListener` on the default display (on a Galaxy Fold the cover and main screens are both display 0). Size is `Display.getRealSize()`, the logical pixels the pointer moves in, already in the current orientation; rotation is `Display.getRotation()`.
   - Fold: Jetpack WindowManager (`androidx.window:window-java`) on a window context for the default display. `FoldingFeature` FLAT = open (3), HALF_OPENED = half open (2); no folding feature on a phone with a hinge sensor = folded (1, cover screen); otherwise unknown (0). Until the first layout report the value is unknown (0).
5. On disconnect (or a GATT error) the client is closed and reopened after 2 s with `autoConnect`, so it reconnects whenever the dongle's link comes back, without a time limit. A Service Changed indication (firmware 0.4.1+) makes it discover services again.
6. If the connected dongle has no companion service (firmware before 0.4.0, or a stale service cache), the app says the dongle needs a firmware update.

### USB link options (optional)

Under **USB link options** on the main screen, for people who use Twinput over a USB cable instead of the dongle. Everything here needs `WRITE_SECURE_SETTINGS`, granted once over adb; without it the screen shows how to grant it ("Twinput on the PC grants it once over USB", plus the `pm grant` command) instead of the switches, and nothing runs. A user who never opens this screen gets only the dongle link and no extra steps.

#### Debugging switches

Two switches turn **USB debugging** (`Settings.Global.adb_enabled`) and **wireless debugging** (`adb_wifi_enabled`, Android 11+, not in the public SDK) on and off directly, without going through developer options. Matching Quick Settings tiles ("USB debugging", "Wireless debugging") do the same; without the permission a tile is unavailable and opens this screen.

The system can refuse or ignore a change, so the screen shows what is actually set, two seconds after a change:

- If the value went back, it says "<name> was changed but the system put it back".
- With developer options off (`development_settings_enabled=0`) it warns that the system may undo changes.
- Wireless debugging on without Wi-Fi: the value stays `1` but adbd has no network to listen on (`dumpsys adb` shows `tls_port=0`), so the screen says it needs a Wi-Fi connection. On a Wi-Fi network not used for wireless debugging before, Android asks once on the phone whether to allow it.

#### Off while a picked app is open

Banking and brokerage apps refuse to run while USB or wireless debugging is on. The user picks apps from the list of launchable apps (Twinput ships no list of finance apps). While a picked app is on screen both are turned off; when the user leaves it, what was on before is turned back on.

1. **Which app is on screen** comes from "Usage access" (`PACKAGE_USAGE_STATS`, `UsageStatsManager.queryEvents`, `ACTIVITY_RESUMED` events), polled every 0.5 s while the screen is on and not at all while it is off. No accessibility service: Play policy restricts it, and banking apps treat an active accessibility service as possible remote control. The user allows usage access in Settings (the screen has a button); Twinput on the PC can also allow it over adb: `adb shell appops set io.github.ssicci.phoneedge.companion GET_USAGE_STATS allow`.
2. **Engage**: when a picked app comes on screen, the app saves the current USB and wireless debugging values and the USB data state, then turns off the ones that are on. The state is kept in preferences, so it survives the process being restarted.
3. **Restore**: when another app has been on screen for 2 s (a short pass through the launcher or a sign-in app in another package does not count), it turns back on what was on before. What the user had off stays off. With the cable option on, a cable change during the picked app wins: unplugged → USB debugging stays off; plugged in → it comes on after the picked app is left, not during. A picked app still running in the background can notice debugging come back and close itself (the banking app tested does, with a "closed automatically" message); the next start goes through the guard again, so this only costs the app's background session.
4. **Shortcuts**: an app that checks debugging the instant it starts can see it on before the 0.5 s poll reacts. Each picked app therefore gets a "Turn off debugging and open <app>" shortcut: long-press the companion's icon (dynamic shortcuts, up to four) or add one to the home screen from the picker. The shortcut opens `GuardLaunchActivity`, which turns debugging off first, holds the guard for 5 s while the app comes up, and then starts the app. It only works when the feature is fully set up (it never turns debugging off with nothing to turn it back on), and only for picked apps.
5. While engaged, the cable option does not turn USB debugging on, and the notification says "Debugging off while <app> is open".

#### Cable

USB debugging can follow the cable. Off by default.

1. While on, the service also registers, at run time, a receiver for `android.hardware.usb.action.USB_STATE` (sticky, not a public API) and for `ACTION_POWER_CONNECTED` / `ACTION_POWER_DISCONNECTED`. These broadcasts cannot be received by a receiver declared in the manifest. The service then also uses the `specialUse` type (as it does while the picked-app watcher runs).
2. **Data connection** = `USB_STATE` extra `connected=true`: a USB host (a computer) is talking to the phone over the data lines. A wall charger or a charge-only cable gives power (`EXTRA_PLUGGED != 0`) but `connected=false`, so it does **not** turn USB debugging on. (Measured; see below.)
3. On a change of the data-connection state the service writes `Settings.Global.ADB_ENABLED` (`1` on connect, `0` on disconnect) and logs it.
   - "Connected" is acted on at once.
   - "Disconnected" is acted on after 1 s if the phone is no longer powered (cable pulled), or after 6 s if it is still powered. Changing `adb_enabled` makes the phone re-enumerate on USB, which can report `connected=false` for a moment while the cable stays in; the delay keeps that from being taken as an unplug.
   - The service acts only on **transitions**. If you turn USB debugging off by hand while the cable is in (the switch, a tile, Settings, or Twinput's own "turn off USB debugging on exit"), it stays off until the next unplug/plug.
4. Twinput on the PC can turn the option on or off over adb, after granting the permission:
   `adb shell am broadcast -n io.github.ssicci.phoneedge.companion/.UsbOptionReceiver -a io.github.ssicci.phoneedge.companion.SET_USB_AUTO --ez enabled true`.
   The receiver requires the sender to hold `WRITE_SECURE_SETTINGS`, which the adb shell has and ordinary apps cannot get.

Developer options as a whole (`development_settings_enabled`) are only read, never changed.

Every state change (dongle connected or lost, model sent, USB connection, debugging changes and who made them, picked app opened or left) is kept in an in-app log of the last 20 events, shown on the main screen.

### Main screen

- **Dongle**: Connected (with the dongle's Info string) / Looking for the dongle / No paired dongle (with the pairing steps: Twinput tray menu "Pair a new phone", then the phone's Bluetooth settings, tap "Twinput", type the 6-digit number into Twinput on the PC; plus a button to Bluetooth settings) / Bluetooth off / Nearby devices permission needed / dongle needs a firmware update.
- **Screen reported**: width × height, rotation and fold state as last computed.
- **Setup**: "Nearby devices" (asked on first launch together with notifications; once Android stops showing the dialog the button opens the app's settings) and battery Unrestricted (button to the system dialog).
- **USB link options**: a separate screen with the USB and wireless debugging switches, the picked-app option (usage access, app picker with shortcuts, current state), the cable switch, the grant command when the permission is missing, and the Auto Blocker reminder.

## Permissions and why

| Permission | Why |
|---|---|
| `BLUETOOTH_CONNECT` ("Nearby devices") | List bonded devices and open a GATT client to the dongle. Asked on first launch. No `BLUETOOTH_SCAN`: the app never scans. |
| `FOREGROUND_SERVICE`, `FOREGROUND_SERVICE_CONNECTED_DEVICE` | The always-on service that keeps the GATT link to the dongle. |
| `FOREGROUND_SERVICE_SPECIAL_USE` | Only while the USB link option is on (receiving the USB broadcasts); none of the fixed types fits, so `specialUse` with a written reason (`PROPERTY_SPECIAL_USE_FGS_SUBTYPE`). |
| `RECEIVE_BOOT_COMPLETED` | Start the service after a reboot. Android 15+ still allows `connectedDevice` and `specialUse` services to start from `BOOT_COMPLETED`. |
| `POST_NOTIFICATIONS` | Show the status notification (asked on first launch; the service runs without it). |
| `REQUEST_IGNORE_BATTERY_OPTIMIZATIONS` | The battery button opens the system's one-tap "Unrestricted" dialog. Lint warns that Play policy limits this permission; for the Play Store the button can open the app's battery settings instead. |
| `PACKAGE_USAGE_STATS` ("Usage access") | Picked-app option only: which app is on screen. Allowed by the user in Settings, or over adb with `appops set ... GET_USAGE_STATS allow`. |
| `ACCESS_NETWORK_STATE` | Whether Wi-Fi is connected, to say when wireless debugging cannot work. |
| `WRITE_SECURE_SETTINGS` | USB link options only: write `adb_enabled` and `adb_wifi_enabled`. It cannot be requested in the app; it has the `development` protection flag, so it is granted once over adb: `adb shell pm grant io.github.ssicci.phoneedge.companion android.permission.WRITE_SECURE_SETTINGS`. The grant survives app updates and reboots, and is lost on uninstall. |

The app has no internet permission. Dependencies: the Android framework, the Kotlin standard library and Jetpack WindowManager (`androidx.window:window-java` 1.5.1, plus `androidx.core` 1.8.0, which it already brings).

## Security model

- **Dongle**: all companion characteristics require an encrypted link, so only a phone bonded with the dongle (passkey pairing, see docs/dongle.md) can write them. The app only writes screen geometry and the model name; it never reads input or sends keys.
- **USB link option, other computers**: stopped by adb's own authorization. Plugging the phone into an unknown computer turns USB debugging on, but that computer only sees `unauthorized` until someone taps "Allow" on the phone's RSA key prompt. Only computers already marked "Always allow from this computer" get adb access. Revoking USB debugging authorizations in Developer options removes them all.
- **USB link option, public USB charging ports**: a port that is only a charger (no data lines, or a wall adapter) gives `connected=false`, so USB debugging stays off. A port with a computer behind it (for example a hostile kiosk) does turn USB debugging on, and it is then protected only by the authorization prompt above: do not tap "Allow" on a prompt you do not expect. If you do not want even that, leave the option off, or use a charge-only cable.
- `adb_enabled=1` can be refused by a device policy that forbids debugging; the app logs the failure and does nothing else.
- The app never turns USB debugging on while unplugged, so banking apps see it off whenever the phone is not on a data cable.

## Samsung settings

- **Battery: Unrestricted.** Settings > Apps > Twinput Companion > Battery > Unrestricted (the app shows the state and a button). Unrestricted apps are also kept out of "Sleeping apps"; make sure the app is not in "Sleeping apps" / "Deep sleeping apps" (Settings > Battery > Background usage limits).
  Over adb the same allow list can be set with `adb shell cmd deviceidle whitelist +io.github.ssicci.phoneedge.companion`.
- **Auto Blocker** (Settings > Security and privacy > Auto Blocker) can turn USB debugging off by itself (it keeps `rampart_snapshot_adb_enabled`); it matters only for the USB link option. Its switch is stored in `Settings.Secure` `rampart_main_switch_enabled`, but an app targeting API 31+ gets nothing back for that non-public key (measured on the reference phone), so the app cannot detect it and shows a reminder instead.
- **Notification**: the status notification can be collapsed or its channel silenced; do not turn notifications for the app off entirely if you want to see the state.

## Build

Requirements (versions used):

| Tool | Version | Where |
|---|---|---|
| JDK | Temurin / OpenJDK 21.0.7 (17+ works) | `JAVA_HOME` |
| Android SDK Platform | 37.0 (API 37, Android 17) | `%LOCALAPPDATA%\Android\Sdk\platforms\android-37.0` |
| Android SDK Build-Tools | 37.0.0 | `%LOCALAPPDATA%\Android\Sdk\build-tools\37.0.0` |
| Android SDK Command-line Tools | 23.0 | `%LOCALAPPDATA%\Android\Sdk\cmdline-tools\latest*` |
| Gradle (wrapper, SHA-256 pinned) | 9.9.2 | downloaded by `gradlew` |
| Android Gradle Plugin | 9.5.2 (built-in Kotlin, no separate Kotlin plugin) | Google Maven |

SDK packages are installed with `sdkmanager "platforms;android-37.0" "build-tools;37.0.0"` from the official command-line tools (<https://developer.android.com/studio#command-line-tools-only>).

```powershell
cd android
# local.properties (not committed): sdk.dir=C:/Users/<you>/AppData/Local/Android/Sdk  (or set ANDROID_HOME)
.\gradlew.bat assembleDebug
# -> android\app\build\outputs\apk\debug\app-debug.apk
.\gradlew.bat testDebugUnitTest   # JVM unit tests: Screen/Model byte encoding, fold mapping, dongle candidates
```

- `minSdk 31` (Android 12): "Nearby devices" (`BLUETOOTH_CONNECT`) replaces the location-based Bluetooth permissions from Android 12 on, and foreground-service start rules, the boot exemption and mandatory `PendingIntent` mutability flags are uniform from there. The few calls that differ on Android 12-13 (receiver flags, the notification permission, foreground service types) are in `Compat` and `CompanionService`. Phones older than Android 12 no longer get Samsung security updates and are not a target.
- `targetSdk 37` / `compileSdk 37`: the current stable API level (the reference phone reports API 37).
- `gradle.properties` sets `android.overridePathCheck=true` because AGP refuses to build under a path with non-ASCII characters on Windows by default; the build works there.

### Version

The app version always equals Twinput's: Gradle reads `<Version>X.Y.Z</Version>` from the repository's `Directory.Build.props`.

- `versionName` = `X.Y.Z`
- `versionCode` = `X*10000 + Y*100 + Z` (0.4.0 → 400, 1.2.3 → 10203). Minor and patch must stay below 100; the build fails otherwise.

Bump the version only in `Directory.Build.props`.

### Release signing

Android installs an update over an existing app only when both are signed with the same key. Release builds therefore use one long-lived key:

| | |
|---|---|
| Keystore | PKCS12, alias `phoneedge-companion`, kept **outside the repository on the maintainer's PC** (store and key password are the same) |
| Certificate | `CN=Twinput Companion` |
| SHA-256 fingerprint | `42:69:FA:0B:05:97:14:76:65:DA:03:9F:9A:00:15:FA:8A:51:4D:1B:A2:94:C7:37:4A:03:8C:9F:BB:30:FC:09` |
| GitHub Actions secrets | `COMPANION_KEYSTORE_BASE64`, `COMPANION_KEYSTORE_PASSWORD`, `COMPANION_KEY_ALIAS`, `COMPANION_KEY_PASSWORD` |

`app/build.gradle.kts` reads the signing values **only from environment variables**:

| Variable | Value |
|---|---|
| `COMPANION_KEYSTORE_FILE` | Path to the keystore file (in CI: the base64 secret decoded to a temporary file) |
| `COMPANION_KEYSTORE_PASSWORD` | Keystore password |
| `COMPANION_KEY_ALIAS` | `phoneedge-companion` |
| `COMPANION_KEY_PASSWORD` | Key password (same as the keystore password) |

If any is missing, or the file does not exist, `assembleRelease` stops at once with an error naming them. `assembleDebug` never needs them.

```powershell
cd android
.\gradlew.bat assembleRelease
# -> android\app\build\outputs\apk\release\app-release.apk (minified, about 260 KB)
```

Check a release APK before shipping or installing it:

```powershell
& "$env:LOCALAPPDATA\Android\Sdk\build-tools\37.0.0\apksigner.bat" verify --print-certs android\app\build\outputs\apk\release\app-release.apk
```

The `certificate SHA-256 digest` must equal the fingerprint above.

**If the key is lost or replaced**, no new APK can update the installed app (Android reports a signature mismatch). Each phone must then:

1. Uninstall the old app (`adb uninstall io.github.ssicci.phoneedge.companion`). The in-app log and settings are lost.
2. Install the APK signed with the new key.
3. Grant `WRITE_SECURE_SETTINGS` again (`adb shell pm grant ...`), and set battery to Unrestricted again; both are removed with the uninstall.

Then publish the new fingerprint here and in the release notes, and replace the four GitHub secrets. Keep an offline backup of the keystore and its password to avoid this.

Debug builds are signed with each PC's own debug key, so a debug APK cannot be replaced by a release APK (or one from another PC) without the same uninstall → install → grant steps.

## Measured results

### Dongle link

Not measured on a phone yet (2026-12-02): the dongle was on another PC and the phone was not connected over adb. Only the JVM unit tests (byte encoding against the docs/dongle.md example, fold mapping, candidate selection) and the builds have run. To check on a phone: the notification should read "Connected to the dongle", the main screen should show the dongle's Info string and the reported screen, and the dongle's serial log should show the Screen value change when the phone is rotated or folded. Also unverified: that a window context of type `TYPE_APPLICATION_OVERLAY` can be created without the overlay permission on One UI (if not, the fold state is reported as unknown) and that One UI delivers `FoldingFeature` to a window context.

Seen in passing on 2026-12-28 (release 0.18.1, dongle firmware 0.6.0): the main screen showed "Connected to the dongle", the dongle's Info string and the reported screen (1968 × 2184, rotation 0°, unfolded), and logcat showed new Screen values being sent as the phone changed state. No systematic rotate/fold test was run.

### Debugging switches and picked-app guard

2026-12-28, Galaxy Z Fold7 (Android 17 / API 37), release 0.18.1 installed over 0.12.0 with `adb install -r` (the `WRITE_SECURE_SETTINGS` grant was kept), usage access allowed with `appops set`. Banking app used: a Korean banking app, checked only for whether it refuses to start (no sign-in by the tester).

| Test | Result |
|---|---|
| Screen state | Permission row "granted"; both switches matched `adb_enabled=1` / `adb_wifi_enabled=1` |
| Wireless debugging switch off → on | `adb_wifi_enabled` 1 → 0 → 1; not put back by the system |
| Wi-Fi on but not connected; Wi-Fi off 10 s, then on | `adb_wifi_enabled` stayed 1 throughout; the screen showed the "needs a Wi-Fi connection" note |
| Banking app with debugging on (baseline) | Toast "USB or wireless debugging is on" and the app closed itself |
| Shortcut path (`am start` of `OPEN_GUARDED` for the picked app) | Wireless then USB debugging off in 1–2 ms each, before the app started; the banking app opened normally to its sign-in screen (no refusal). adb dropped, as expected |
| Leaving the app (Home) | Launcher seen in the foreground, restore 2.0 s later; USB and wireless debugging back on in 2 ms each; the PC listed the phone again about 5 s after Home. The banking app, left in the background, then showed that it had closed itself automatically |
| Dynamic shortcut | One dynamic shortcut registered for the picked app (`dumpsys shortcut`) |

Not measured: opening a picked app straight from its own icon (the 0.5 s poll racing the app's start-up check); the USB debugging switch on its own (it cuts adb; the guard test covered the same write path); developer options off; the Quick Settings tiles (`cmd statusbar click-tile` did nothing because the tiles were not added to the panel); pinning a home-screen shortcut (needs a tap on the phone's confirmation). A detached `setsid` shell started over adb is killed when adbd stops, so a phone-side timer cannot bring adb back during such tests; someone has to press Home.

Earlier the same day the phone dropped off adb while being unlocked. Logcat showed the USB mode as charging only (`sec_charging`) after the cable was reconnected, until it changed to file transfer (`mtp,adb`), and the companion's log had no debugging changes, so the companion did not cause it.

### USB link option

2026-11-25, Galaxy Z Fold7 (SM-F966N, device reports Android 17 / API 37), debug build, battery set to Unrestricted, screen off with the app in the background, PC already "always allowed". Phone times are from the app's logcat, PC times from polling `adb devices` every 200 ms; the two clocks agreed within about 0.1 s.

| Test | Result |
|---|---|
| `pm grant ... WRITE_SECURE_SETTINGS` | App shows "granted"; writes work |
| Writing `adb_enabled` | 2–6 ms per write (6 writes) |
| Unplug from PC (×3) | `ACTION_POWER_DISCONNECTED` first, `USB_STATE connected=false` 2.8 s later, USB debugging off 1.0 s after that: **3.8 s** from unplug to off each time |
| Plug into PC (×3) | `USB_STATE connected=true` arrives first (before power), USB debugging on within 2–5 ms; the PC lists the phone as `device` (never `unauthorized`) **1.8 / 2.7 / 3.2 s** after the plug |
| Re-enumeration after turning adb on | `configured` goes false then true; `connected` stays true, so the 6 s "still powered" delay was never needed |
| Wall charger | `plugged=ac`, `connected=false`: USB debugging stayed off |
| Charge-only cable | Not tested (none at hand); expected to behave like the wall charger since no data lines means no `connected=true` |
| Auto Blocker switch | `rampart_main_switch_enabled` exists in `Settings.Secure` (0 on this phone) but the app reads nothing, so the app shows the reminder |

Most of the 3.8 s on unplug is Samsung's 2.8 s delay before `USB_STATE` reports the disconnect. If faster is needed, `ACTION_POWER_DISCONNECTED` (which arrives at once) could be used as the unplug signal; not done because the current behaviour is the one measured.
