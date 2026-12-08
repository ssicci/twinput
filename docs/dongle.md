# Twinput dongle

The dongle is a **Waveshare ESP32-S3-Zero** plugged into the PC's USB port. To the phone it is a Bluetooth LE keyboard + mouse (HID over GATT). To the PC it is a USB serial port. Twinput writes mouse and keyboard state to the serial port and the dongle forwards it to the phone as HID reports.

The phone bonds with the dongle, not with the PC, so the dongle can move between PCs without pairing again.

## Firmware

Source: `firmware/` (ESP-IDF project). One source tree builds for two boards (firmware 0.6.0+):

| Board | Target | Status display | Notes |
|---|---|---|---|
| Waveshare ESP32-S3-Zero | `esp32s3` | WS2812 RGB LED, GPIO21 (`main/led.c`) | The reference board |
| ESP32-C3 with a 0.42" OLED | `esp32c3` | 72 × 40 SSD1306-compatible OLED, I2C 0x3C, SDA GPIO5, SCL GPIO6 (`main/oled.c`) | A cheaper board (ESP32-C3 rev 0.4, 4 MB embedded flash). Same USB id, so the app finds it unchanged |
| ESP32-C3-Zero (Waveshare design, e.g. TENSTAR) | `esp32c3` | WS2812 RGB LED, GPIO10 (`main/led.c`), same colours as the S3 board | The other LED on the board is the power LED |
| ESP32-C3 SuperMini and similar | `esp32c3` | Plain LED on GPIO8, active low (`main/oled.c`): blink patterns, below | Not tested on a real board yet |

All C3 boards run the same image: at boot it probes the OLED at 0x3C and uses it when it answers (`EVENT display=oled`). Otherwise it drives both LEDs, since the board cannot be told apart and a pin with nothing on it does nothing (`EVENT display=led`). GPIO8 patterns: short blink every 2 s = waiting, fast blink = pairing open, double blink = type the code on the PC, dim steady = connected, on / very fast blink for 2 s = paired / failed.

Both chips have Bluetooth LE 5 (no Classic) and the same built-in USB Serial/JTAG controller, so the protocol, pairing, companion service and report rate are the same: a Galaxy Z Fold7 pairs with keyboard passkey entry on both, gets a 7.5 ms connection interval, and 1 kHz input reaches the radio at about 590–680 reports/s on the C3 (650–720 on the S3). STATUS reports the chip (`chip=`), so the PC can choose the matching image for a firmware update.

| Item | Value |
|---|---|
| ESP-IDF | v5.5.6 (Bluedroid host, `esp_hid` component) |
| BLE name | `Twinput-` + a suffix (firmware 0.5.0+): by default the last 4 hex digits (uppercase) of the Bluetooth public address, e.g. `Twinput-3F2A`; the user can set the suffix over the serial port (`L`, see below). Firmware 0.2.2–0.4.3 advertised `Twinput` on every dongle, 0.2.0 and 0.2.1 `Twinput-XXXX`. Only a dongle whose pairing window is open is listed by phones, and pairing ends with the passkey typed on the PC that holds the dongle, so picking another person's dongle simply fails |
| Name rules | Suffix: 1–12 ASCII letters, digits, `-` or `_` (same as `DongleNames.IsValidSuffix`), so the full name is at most 20 characters. Stored in NVS (namespace `twinput`, key `name_sfx`), so it survives power cycles and firmware updates and follows the dongle to other PCs. Used for the GAP Device Name, the HID device name, the advertisement and the scan response. A stored value that breaks the rules is ignored (default name) |
| Appearance | `0x03C1` (HID keyboard). BLE has no combined keyboard/mouse value; the mouse is announced by the report map |
| Services | HID (0x1812), Battery (0x180F, always 100 %), Device Information (0x180A), Twinput companion (custom, firmware 0.4.0+, see below) |
| Pairing | Closed by default: new phones are refused and the dongle is not listed as discoverable; bonded phones keep reconnecting. `P <seconds>` opens pairing; a new phone then pairs with LE Secure Connections and keyboard passkey entry, like a Bluetooth keyboard: the dongle declares KeyboardOnly, the phone shows a 6-digit passkey and the user types it on the PC, which sends `N <digits>`. Just Works is refused (firmware 0.2.1+; 0.2.0 used display-only, which failed on Android; before 0.2.0, Just Works with no window) |
| Advertising | Connectable, every 20–30 ms (Apple recommends 20 ms). Advertising data (built byte by byte since 0.5.0): flags (general discoverable only while pairing is open), appearance, HID service UUID, TX power, then the name. These take 14 of the 31 bytes, so a name up to 15 characters (suffix up to 7) is advertised in full; a longer one is advertised as a Shortened Local Name (its first 15 characters). Scan response: the full name (at most 22 bytes), which iOS and Android read when they scan actively. Firmware 0.4.2 removed the Peripheral Preferred Connection Interval field (7.5–15 ms, against Apple's connection-parameter rules) and added the scan response and TX power, after an iPhone did not list a dongle with an open pairing window that a Galaxy Z Fold7 listed (0.4.1). Whether that fixes the iPhone is still to be confirmed on the iPhone |
| Connection interval | The dongle asks for 7.5–10 ms on connect and again after encryption (Galaxy Z Fold7 grants 7.5 ms) |
| Bonds | Stored in the dongle's NVS; survive power cycles and firmware updates that do not erase NVS |
| USB | The chip's built-in USB Serial/JTAG controller (ESP32-S3 and ESP32-C3 alike) (VID `303A`, PID `1001`), a CDC-ACM serial port. No driver is needed on Windows 10/11 |

Using the built-in USB Serial/JTAG controller (instead of a TinyUSB CDC device) keeps the same port usable by `esptool` for flashing, so Twinput can update the firmware without the user pressing the BOOT button. Firmware logs go to UART0 (GPIO43/44), never to the USB port.

### Status LED

The board's WS2812 RGB LED (GPIO21, GRB order) shows the dongle's state (firmware 0.3.0+). Brightness is kept low.

| LED | State |
|---|---|
| Amber, short blink every 2 s | Waiting for the paired phone (or Bluetooth not connected) |
| Blue, fast blink | Pairing window open |
| Purple, fast blink | A new phone is pairing: type the passkey it shows on the PC |
| Green, dim, steady | Phone connected |
| Green / red for 2 s | Pairing succeeded / failed |

The LED uses Espressif's `led_strip` component (pinned in `firmware/dependencies.lock`); the dongle works on if the LED cannot start.

### Status OLED (ESP32-C3 board)

The C3 board shows the same states as text, refreshed only when they change; contrast is kept low because the panel is on all day. The panel uses columns 28–99 of the controller's 128 and 40 rows (multiplex 0x27). The dongle works on if the display does not answer (`EVENT display=none` at boot; `EVENT display=oled` when it does).

| Line | Content |
|---|---|
| 1 | The advertised name, e.g. `Twinput-2852` |
| 3–4 | `Waiting` / `for phone`, `Pairing` / `57s left`, `Type code` / `on the PC`, `Connected`, or `Paired!` / `Failed` for 2 s |
| 5 | `fw <version>` |

### Build and flash

Each chip builds in its own folder; the S3 keeps the default `build/` (as CI builds it):

```powershell
# ESP-IDF environment (path of your ESP-IDF install)
. $env:IDF_PATH\export.ps1
cd firmware
idf.py set-target esp32s3                     # S3, first time only
idf.py build
idf.py -p COM5 flash                          # COM port of the dongle

idf.py -B build-c3 -D SDKCONFIG=build-c3/sdkconfig set-target esp32c3   # C3, first time only
idf.py -B build-c3 -D SDKCONFIG=build-c3/sdkconfig -p COM6 build flash
```

`sdkconfig.defaults` holds no target. Component versions (`led_strip` for the WS2812 LED) are pinned per chip: `dependencies.lock` (S3) and `dependencies.lock.esp32c3` (C3), selected in the top-level `CMakeLists.txt`. A new board should be erased once (`idf.py erase-flash`) to remove its factory demo and NVS.

The ESP-IDF toolchain fails when the source path contains non-ASCII characters, even through a junction (CMake resolves it). Copy `firmware/` to an ASCII path first (for example `robocopy firmware C:\esp\tw-src /MIR /XD build`) and build there.

To flash a prebuilt image without ESP-IDF (what Twinput does), use `esptool` with the files and offsets listed in `build/flasher_args.json`:

```powershell
python -m esptool --chip esp32s3 -p COM5 -b 460800 write_flash "@flash_args"   # run inside build/
```

### Firmware update

Every Twinput release carries the firmware built from the same commit, and the app updates a plugged-in dongle that reports an older version. No ESP-IDF, Python or esptool is needed on the user's PC, and the user never presses the BOOT button.

**Image.** CI (`.github/workflows/ci.yml` and `release.yml`, job `firmware`, container `espressif/idf:v5.5.6`) builds `firmware/` and merges bootloader, partition table and app into one file from flash address `0x0` with `esptool merge_bin @flash_args`. The file is named `Twinput-Dongle-<version>.bin`, where the version is `TW_FW_VERSION` in `firmware/main/twinput.h`. A release puts it in the app's `tools/firmware/` folder and also uploads it as a release asset of the same name. CI checks that every data partition in the image is empty (`0xFF`): `merge_bin` fills the gap between the partition table and the app with `0xFF`, so the file must never be written as one block.

**What is written.** The app reads the partition table inside the image (at `0x8000`) and writes everything except the data partitions: with the current table (`PARTITION_TABLE_SINGLE_APP_LARGE`) that is `0x0`–`0x9000` (bootloader and partition table) and the app from `0x10000`. NVS (`0x9000`, the phone pairings) and `phy_init` are never touched, so phones stay paired after an update.

**How it is written** (`src/Twinput.Phone/Dongle/Flash/`, written from Espressif's published serial protocol; esptool is not used or shipped):

1. The normal connection closes the port and stops probing (the link reports Disconnected while writing).
2. The DTR/RTS reset sequence of the USB Serial/JTAG controller resets the chip into its ROM download mode.
3. `SYNC`; the chip is checked to be an ESP32-S3 (`0x40001000` reads `9`); the RTC and super watchdogs are kept from resetting the chip during the write (the ROM loader does not feed them over USB Serial/JTAG); `SPI_ATTACH`; `SPI_SET_PARAMS` with the flash size from the bootloader header.
4. For each range: `FLASH_DEFL_BEGIN` (the ROM erases the range), zlib-compressed 1 KB blocks with `FLASH_DEFL_DATA`, then `SPI_FLASH_MD5` compared with the image.
5. "Force download boot" is cleared and an RTS pulse restarts the chip into the new firmware; the normal connection finds it again.

The app writes only to a port where a Twinput dongle answered `STATUS` during this run. If a write fails or is cancelled, the chip is reset and the update can simply be started again: the ROM bootloader cannot be overwritten, and a dongle left without working firmware still enters download mode through the same reset (the app retries on the port where it last saw the dongle).

**Blank boards (developer).** The app never writes to a board that does not answer as a Twinput dongle. To prepare new dongles, use the console tool:

```powershell
dotnet run --project tools/Twinput.DongleFlash -- --port COM7 --image Twinput-Dongle-0.4.1.bin --erase-all
```

Measured with the CI image of firmware 0.4.1 (845 KB, about 465 KB compressed): updating a paired dongle through the app's path took 9.5 s from the reset to the restart, the Galaxy Z Fold7 reconnected about a second later with its pairing kept (`bonds=1`, `auth=ok`), and the companion app reported its screen again. Two blank ESP32-S3-Zero boards flashed with `--erase-all` came up with `fw=0.4.1 name=Twinput bonds=0` (0.5.0+: `name=Twinput-XXXX`).

It first asks the board for `STATUS`: a Twinput dongle with paired phones (`bonds` ≥ 1) is refused unless `--force` is given, so nobody's working dongle is wiped by mistake. `--erase-all` erases the whole flash first (pairings included), as a new board should be. After writing it waits for the board to restart and prints its `STATUS` (expect `bonds=0`, and `name=Twinput-XXXX` from 0.5.0; `--erase-all` also erases a stored name).

**ESP32-C3 dongles (not supported yet).** The updater accepts only an ESP32-S3 (step 3), and CI builds only the S3 image, so the app refuses a C3 dongle instead of writing the wrong image. Supporting it needs: CI building `esp32c3` as well (its own merged image name), the app choosing the image by STATUS `chip=`, and the ROM loader handling the C3 (its chip-detect value and watchdog registers differ from the S3's). Until then C3 dongles are flashed with ESP-IDF or esptool.

### Report map

| Report ID | Direction | Layout |
|---|---|---|
| 1 | Input | Keyboard: modifiers (1 byte), reserved (1 byte), 6 key codes (Keyboard/Keypad page 0x07) |
| 1 | Output | Keyboard LEDs (5 bits: Num, Caps, Scroll, Compose, Kana) |
| 2 | Input | Mouse: buttons (5 bits + 3 padding), X (int16 LE), Y (int16 LE), wheel (int8) |
| 3 | Input | Consumer Control (firmware 0.5.0+): one usage of the Consumer page 0x0C (uint16 LE, 0–0x3FF, array), 0 = nothing pressed. Twinput sends volume up `E9`, volume down `EA`, mute `E2`, play/pause `CD`, next `B5`, previous `B6`, stop `B7` |

Report IDs 1 and 2 are unchanged since 0.1. **Phones may need to pair again after updating to 0.5.0**: a bonded phone caches the report map, so until it reads the new one media keys do nothing (keyboard and mouse keep working). The dongle sends a Service Changed indication once per firmware version (see "Companion service"), which makes many phones read the services again; if media keys still do nothing, forget the dongle on the phone and pair again. Still to be confirmed on a Galaxy Z Fold7 and an iPhone.

## Companion service (phone app → dongle)

A custom GATT service, firmware 0.4.0+, through which the optional phone app reports the screen the pointer is on, so the PC can follow rotation and folding. It is platform-neutral: an Android app and a future iOS app (CoreBluetooth) use it the same way. The phone is already bonded and connected as a keyboard/mouse; the app opens a GATT client connection to the same device (by its bonded address, or by scanning for names starting with `Twinput`) on the same link. All characteristics require an encrypted link, so only a bonded phone can use them; no extra pairing is needed.

| Item | UUID | Properties | Content |
|---|---|---|---|
| Service | `6d3f0001-2a4b-4c8e-9a1f-7e5b3c9d2f10` | | |
| Screen | `6d3f0002-2a4b-4c8e-9a1f-7e5b3c9d2f10` | Write, Write Without Response (encrypted) | 8 bytes, below |
| Model | `6d3f0003-2a4b-4c8e-9a1f-7e5b3c9d2f10` | Write (encrypted) | UTF-8 model name, at most 20 bytes (one write with the default MTU), e.g. `SM-F966N` |
| Info | `6d3f0004-2a4b-4c8e-9a1f-7e5b3c9d2f10` | Read (encrypted) | ASCII, e.g. `Twinput fw=0.4.0 companion=1` (the app can check the service version) |

Screen value, version 1 (little-endian):

| Byte | Field | Meaning |
|---|---|---|
| 0 | version | `1` |
| 1–2 | width | Width in pixels of the display the mouse pointer is on, **in the current orientation** (the coordinate space the pointer moves in) |
| 3–4 | height | Height in pixels, current orientation |
| 5 | rotation | Quarter turns from the display's natural orientation: 0, 1 (90°), 2 (180°), 3 (270°) |
| 6 | fold | 0 unknown, 1 folded (cover screen), 2 half open, 3 open |
| 7 | reserved | `0` (may be left out: 7 bytes are accepted) |

Example: a Fold7 folded, upright, cover screen 1080 × 2520 → `01 38 04 D8 09 00 01 00`.

Firmware updates that change services: Android and iOS cache a bonded device's services. Once per firmware version, the dongle sends a Service Changed indication on the first encrypted connection (firmware 0.4.1+; the announced version is kept in NVS), so the phone reads the new list. Seen in testing with 0.4.0: the phone did not list this service until its cache was refreshed by hand.

When to write: once after connecting, then on every change of the pointer display's size, rotation or fold state (Android: `DisplayManager.DisplayListener` plus Jetpack WindowManager for folding). Write the model once after connecting. The dongle forgets both when the phone disconnects, so write them again after every reconnect.

On the PC the phone app's report beats a size learned over USB, which beats the phone model chosen in Twinput, which beats the default (Fold7 unfolded).

## Serial protocol (version 1)

The serial port carries ASCII text lines. Each line ends with `\n` (a preceding `\r` is ignored). Fields are separated by one or more spaces. Baud rate settings are ignored (USB). Lines longer than 127 characters are discarded with an `ERR` reply.

The host should ignore any line it does not recognise: the ESP32-S3 boot ROM prints a few lines to the port after a reset.

**Open the port with DTR and RTS deasserted** (.NET `SerialPort`: `DtrEnable = false`, `RtsEnable = false`, the defaults; pyserial: set `dtr = False` and `rts = False` before `open()`). The USB Serial/JTAG controller treats DTR/RTS changes as esptool's reset sequence, so asserting them reboots the dongle and drops the BLE link. Flashing uses exactly that to enter the bootloader.

### Commands (host → dongle)

| Command | Meaning | Reply |
|---|---|---|
| `M <dx> <dy> <buttons> <wheel>` | One mouse input, the same meaning as `IPhoneLink.SendMouse`. `dx`, `dy`: decimal relative movement, right/down positive (−32768…32767). `buttons`: decimal bit set of buttons held now (1 Left, 2 Right, 4 Middle, 8 Back, 16 Forward). `wheel`: decimal notches, up positive (−127…127) | none |
| `K <mod> [k1 … k6]` | Full keyboard state, the same meaning as `IPhoneLink.SendKeyboard`. All values are **hex** bytes (`0`–`FF`). `mod`: bit 0–7 = LCtrl, LShift, LAlt, LGui, RCtrl, RShift, RAlt, RGui. `k1…k6`: HID usages held now (page 0x07); missing keys count as 0, more than 6 is an error | none |
| `R` | Release everything: sends an empty keyboard report and a mouse report with no buttons (use on leaving phone mode) | none |
| `S` | Status query | one `STATUS` line |
| `P <seconds>` | Open pairing for 1–600 seconds; `P 0` closes it. Opening again restarts the time. Pairing closes by itself after one pairing (success or failure) or when the time is up | `OK`, then `EVENT pairing=open seconds=<n>` (or `EVENT pairing=closed`) |
| `N <6 digits>` | Keyboard entry: the passkey the phone shows, typed by the user on the PC. Only after `EVENT pairing=enter` | `OK`, or `ERR nothing to answer` |
| `N yes` / `N no` | Numeric comparison answer (only with `I 1`, after `EVENT pairing=compare`) | `OK`, or `ERR nothing to answer` |
| `I <0-4>` | Diagnostic: IO capability for new pairings (0 DisplayOnly, 1 DisplayYesNo, 2 KeyboardOnly = default, 3 NoInputNoOutput, 4 KeyboardDisplay). Not stored; back to 2 at boot | `OK`, `EVENT iocap=<n>` |
| `O <hex bytes>` | Diagnostic (C3 board): raw display controller commands, 1–7 bytes, e.g. `O A5` lights every pixel. Used to tell a broken panel from a wrong setup | `OK`, or `ERR display` |
| `B` | Forget all bonds (the phone must pair again; it must also be removed in the phone's Bluetooth settings) | `OK` |
| `C <usage> <1\|0>` | Media key, firmware 0.5.0+: `usage` is a **hex** Consumer page usage (`1`–`3FF`, e.g. `E9` volume up), `1` pressed, `0` released. The report holds one usage, so a new press replaces a held key and releasing a key that is not the held one does nothing. `R`, a disconnect and a reconnect also release it. Older firmware answers `ERR unknown command` | none |
| `L <suffix>` / `L` | Dongle name, firmware 0.5.0+: stores the suffix (name rules above) and applies `Twinput-<suffix>` at once (GAP name, advertisement, scan response; advertising goes on, the controller uses the new data from its next advertising event). `L` alone clears it, back to the default name. A connected phone may show the old name until it reads the name again | `EVENT name=<full name>` then `OK`, or `ERR bad name` |

`M`, `K`, `C` and `R` are fire-and-forget so the input hook never waits; only a malformed command produces a reply (`ERR …`). Since 0.5.0 `R` also releases a held media key; Twinput still sends `C <usage> 0` for each key it pressed before `R`.

### Replies and events (dongle → host)

| Line | Meaning |
|---|---|
| `STATUS proto=1 fw=<version> chip=<esp32s3\|esp32c3> ble=<state> bonds=<n> queue=<n> name=<name> pairing=<open\|closed> left=<s> uptime=<s> reset=<n> disc=<n> auth=<n> interval=<ms> sent=<n>` | Reply to `S`. `chip` (firmware 0.6.0+): the board's chip, for choosing a firmware image. `ble` is `off`, `advertising` or `connected`. `bonds`: number of bonded phones (0 while the Bluetooth stack is still starting). `name`, `pairing`, `left` (seconds until pairing closes): firmware 0.2.0+; `name` is the full advertised name, from 0.5.0 `Twinput-<suffix>` (hosts treat it as the settable dongle name only from fw 0.5.0, since 0.2.2–0.4.3 report `Twinput`); a host treats a STATUS without `pairing=` as firmware without pairing control. `queue`: reports waiting to be sent over BLE. Diagnostics: `uptime` in seconds since boot, `reset` = ESP-IDF `esp_reset_reason()`, `disc` = last BLE disconnect reason (HCI code, −1 = none), `auth` = last pairing/encryption result (0 = success, else SMP failure reason, −1 = none), `interval` = current BLE connection interval in ms (0.00 when not connected), `sent` = reports handed to BLE since boot, `ids` = bonds that hold the phone's identity key (IRK; firmware 0.4.3+). More `key=value` fields may be added; hosts must ignore unknown ones |
| `EVENT ble=<state>` | Sent unsolicited whenever the BLE state changes |
| `EVENT pairing=open seconds=<n>` / `EVENT pairing=closed` | Pairing window opened / closed (by `P`, by time, or after one pairing) |
| `EVENT pairing=enter` | A new phone started pairing and shows a passkey: ask the user to type it on the PC and send `N <digits>` |
| `EVENT pairing=passkey passkey=<6 digits>` | Display-only variant (`I 0`): show this passkey on the PC; the user types it on the phone. Leading zeros are significant |
| `EVENT pairing=compare passkey=<6 digits>` | Numeric comparison (`I 1`): the phone shows the same number; answer `N yes` or `N no` |
| `EVENT pairing=paired` / `EVENT pairing=failed reason=0x<hex>` | Result of that pairing (a wrong passkey fails). `pairing=closed` follows |
| `EVENT pairing=rejected` | A phone tried to pair while pairing was closed |
| `EVENT screen w=<px> h=<px> rot=<0-3> fold=<0-3>` | The phone app reported its screen (companion service). STATUS repeats the last report as `screen=<w>x<h> rot= fold=` (`screen=none` without one since the phone connected) |
| `EVENT model name=<text>` | The phone app reported the phone model (spaces and `=` become `_`) |
| `EVENT name=<full name>` | Reply to `L` (firmware 0.5.0+): the name now in use |
| `EVENT disconnect reason=0x<hex>`, `EVENT auth=ok`, `EVENT auth=fail reason=0x<hex> …` | Diagnostic events. Auth failure reasons are Bluedroid's: `0x4D` + the SMP code, e.g. `0x51` confirm value, `0x66` = SMP_CONN_TOUT (the link ended during a security procedure). From 0.4.3 `auth=fail` also carries `addr=` (address kind, not the address), `bonded_at_connect=`, `bonds=`, `ids=` |
| `EVENT connect addr=<kind> bonded=<0\|1> bonds=<n> ids=<n>` | A phone connected (0.4.3+). `kind`: `public`, `random-static`, `rpa` (a private address the dongle could not resolve), `resolved-public`, `resolved-random` |
| `EVENT sec request (…)`, `EVENT bond=removed-by-stack reason=0x<hex>`, `EVENT key type=0x<hex>` | 0.4.3+: the dongle asked a bonded phone to encrypt because it had not done so itself; Bluedroid deleted a phone's bond after an auth failure; a key received while pairing (`0x2` = the phone's identity key) |
| `OK` | Command done |
| `ERR <reason>` | The last command was rejected and ignored |

A host finds the dongle by opening each serial port with VID `303A`, sending `S` and waiting (about 300 ms) for a line starting with `STATUS proto=`.

### Example

```
> S
< STATUS proto=1 fw=0.1.2 ble=connected bonds=1 queue=0 …
> M 120 -40 0 0          (cursor right and up)
> M 0 0 1 0              (left button down)
> M 0 0 0 0              (left button up)
> K 2 B                  (Shift + h → "H")
> K 0                    (all keys up)
> M 0 0 0 -3             (scroll down three notches)
```

### Delivery to the phone

BLE delivers reports in connection events, one every connection interval (7.5 ms on the Fold7). Mouse reports are sent without waiting for each one's confirmation, with up to three in flight, so every connection event carries reports; waiting for each confirmation (as `esp_hidd_dev_input_set` does) skipped every other event and capped the mouse at 66 reports/s. Measured with 1 kHz input: about 700 reports/s reach the radio. Keyboard reports still go through `esp_hidd_dev_input_set`.

The dongle keeps one queue of reports in arrival order:

- A mouse input whose buttons match the last queued, not yet sent mouse report is merged into it (movement and wheel are added, clamped to the report range). A change of buttons always becomes a new report, so short clicks are never lost.
- Keyboard reports are never merged.
- When the BLE link is down, the queue is emptied and new input is dropped; nothing is replayed on reconnect.

### Pairing security

- Every new pairing passes through the passkey step (Just Works is refused); while pairing is closed that step refuses and disconnects. This also covers a phone that still holds keys the dongle forgot: it reconnected and Bluedroid started a pairing without the SEC_REQ check.
- While pairing is closed, a phone's Pairing Request is refused, the dongle asks only bonded phones for encryption (Bluedroid lets a pairing that the dongle itself asked for skip the request check), and a phone whose encryption fails is disconnected.
- Upgrading from firmware before 0.2.0 keeps the stored bonds (NVS is not erased): phones paired with Just Works keep reconnecting, because the HID service needs encryption but not MITM. Pair them again (forget on both sides, then `P`) to get a passkey-protected bond.
- The dongle reports `ble=connected` only once the link is encrypted (a bonded phone, or a pairing that just finished), so a phone that is merely connected never counts as ready.
- Measured on a Galaxy Z Fold7 (Android 16): keyboard entry pairs; a wrong passkey fails (`reason=0x51`, confirm value); with pairing closed the dongle is not listed and reconnect attempts with forgotten keys are refused; after a dongle reset the bonded phone reconnects in 2-3 s. The display-only variant failed within the same second the passkey was made, with SC and legacy pairing alike.
- Reconnecting (firmware 0.4.3): a bonded phone encrypts the link by itself when it reconnects, and the dongle waits for it. Earlier firmware sent a Security Request right away. While that request was pending, a link that dropped (a phone at the edge of range) ended as an auth failure `0x66` (SMP_CONN_TOUT), and ESP-IDF's Bluedroid deletes a phone's bond keys from NVS on every BLE auth failure (`btc_dm_ble_auth_cmpl_evt`). After one such drop the phone could never reconnect: the dongle had no key, and an iPhone, told the key was missing, dropped its side of the pairing too. This was seen with an iPhone (a log showed `bonds=1`, two `0x66` failures, then `bonds=0`). Now the dongle asks only if a bonded phone has not encrypted within 5 s (`EVENT sec request`). Still to be confirmed with the iPhone (away for more than 15 minutes, then back).
- Only one phone is connected at a time, and the dongle does not advertise while connected. To pair another phone, the connected one must disconnect first (Bluetooth off on that phone).

### Keyboard layout

The dongle sends key positions (HID usages), not characters. The phone turns them into characters with its own physical keyboard layout, so with a Korean layout active `K 2 B` types `ㅗ`, not `H`. The user switches languages on the phone (usually Shift+Space, or Settings → General management → Physical keyboard), or Twinput forwards the PC's Korean/English key (usage 0x90, Lang1).

## Testing

`firmware/tools/dongle_cmd.py` sends protocol lines from a PC (needs pyserial; the ESP-IDF Python environment has it):

```powershell
python firmware/tools/dongle_cmd.py COM5 S
python firmware/tools/dongle_cmd.py COM5 --square 600      # cursor moves in a square
python firmware/tools/dongle_cmd.py COM5 --type "Hello 123" # US-layout text
```

## Tested with

- Samsung Galaxy Z Fold7 (Android 16, One UI 8): pairing (Just Works), cursor movement, key input, wheel (both directions), right click and the Back side button verified. After a dongle reset the phone reconnects on its own within about a second.
  - Right click (`2`) is a secondary click: apps that handle it, such as Chrome, open a context menu. Android turns it into Back only where the app does not handle it. Use the Back side button (`8`) for a reliable Back.
