# Changelog / 변경 내용

Each version has a `## [X.Y.Z] - date` entry: the English notes first, then a `---` line and the Korean notes. `## [Unreleased]` collects the changes for the next release; `scripts/release.ps1 X.Y.Z` renames it to the new version and date. The app's update window (current language only) and the GitHub release notes show the entry as written (the app UI is available in Korean and English).
버전마다 `## [X.Y.Z] - 날짜` 항목을 두고, 영문 설명 다음에 `---` 줄과 한글 설명을 씁니다. `## [Unreleased]`에는 다음 릴리스의 변경 내용을 모아 두고, `scripts/release.ps1 X.Y.Z`가 이를 새 버전과 날짜로 바꿉니다. 업데이트 창에는 현재 언어 부분만, GitHub 릴리스 노트에는 이 내용이 그대로 나옵니다.

## [0.19.0] - 2026-12-28

This release carries the same dongle firmware as 0.17.0 (0.6.0).

### Added
- **Debugging switches in the phone helper app.** For people who use the USB cable connection: the helper app's **USB link options** screen now turns USB debugging and wireless debugging on and off directly, without going through Android's developer options. Quick Settings tiles do the same.
- **Debugging off while banking apps are open.** In the same screen, pick the apps that refuse to run with debugging on (for example banking or brokerage apps). While one of them is on screen, the helper app turns USB and wireless debugging off, and turns back on what was on once you leave the app. It needs **Usage access**, which the screen asks for. Each picked app also gets a "Turn off debugging and open" shortcut (long-press the helper app's icon) for apps that check at the very moment they start. Twinput ships no list of apps; you pick them.
- A picked app left running in the background may close itself when debugging comes back on; just open it again.

---

이번 버전의 동글 펌웨어는 0.17.0과 같습니다(0.6.0).

### 추가
- **폰 도우미 앱에서 디버깅 켜고 끄기.** USB 케이블 연결을 쓰는 분을 위해, 도우미 앱의 **USB 연결 옵션** 화면에서 USB 디버깅과 무선 디버깅을 안드로이드 개발자 옵션을 거치지 않고 바로 켜고 끌 수 있습니다. 빠른 설정 타일로도 할 수 있습니다.
- **은행 앱을 쓰는 동안 디버깅 끄기.** 같은 화면에서 디버깅이 켜져 있으면 실행되지 않는 앱(예: 은행·증권 앱)을 고르세요. 고른 앱이 화면에 있는 동안 도우미 앱이 USB 디버깅과 무선 디버깅을 끄고, 앱에서 나오면 켜져 있던 것을 다시 켭니다. **사용 정보 접근** 권한이 필요하며 화면에서 안내합니다. 실행하자마자 디버깅을 확인하는 앱을 위해, 고른 앱마다 "디버깅 끄고 열기" 바로가기도 생깁니다(도우미 앱 아이콘을 길게 누르기). Twinput은 앱 목록을 따로 갖고 있지 않으며, 직접 고르시면 됩니다.
- 고른 앱을 백그라운드에 둔 채 나오면, 디버깅이 다시 켜질 때 그 앱이 스스로 종료될 수 있습니다. 다시 열면 됩니다.

## [0.18.1] - 2026-12-28

### Fixed
- **Right Shift on the phone.** While typing on the phone, the right Shift key did nothing when Windows reported it with the "extended" flag. Modifier keys (Shift, Ctrl, Alt, Windows) are now told apart by their key code, so both the left and right ones always reach the phone.

---

### 수정
- **폰에서 오른쪽 Shift.** 폰에 입력하는 동안, Windows가 오른쪽 Shift를 "확장" 표시와 함께 알려 주면 그 키가 동작하지 않았습니다. 이제 수정키(Shift, Ctrl, Alt, Windows)를 키 코드로 구별하므로 왼쪽·오른쪽 모두 폰에 전달됩니다.

## [0.18.0] - 2026-12-11

This release carries the same dongle firmware as 0.17.0 (0.6.0).

### Added
- **Update ESP32-C3 dongles from the app.** The settings window (**Dongle** page) now updates ESP32-C3 dongles too, the same way as ESP32-S3-Zero dongles: the app picks the right firmware for the board and keeps its pairings. Dongles flashed with ESP-IDF tools no longer need them for later updates.

### Fixed
- **Dark mode.** With Windows set to the dark app mode, the settings window showed white text on a light background and was hard to read. The settings window, the update window and the right-click menu now follow Windows light/dark, including the title bar, and switch right away when you change the Windows setting.

---

이번 버전의 동글 펌웨어는 0.17.0과 같습니다(0.6.0).

### 추가
- **ESP32-C3 동글도 앱에서 업데이트.** 이제 설정 창(**동글** 페이지)에서 ESP32-C3 동글도 ESP32-S3-Zero 동글과 똑같이 업데이트할 수 있습니다. 앱이 보드에 맞는 펌웨어를 골라 쓰고, 페어링은 그대로 유지됩니다. ESP-IDF 도구로 펌웨어를 올렸던 동글도 다음 업데이트부터는 도구가 필요 없습니다.

### 수정
- **어두운 테마.** Windows 앱 모드를 어둡게 해 두면 설정 창이 밝은 배경 위에 흰 글자로 나와 읽기 어려웠습니다. 이제 설정 창, 업데이트 창, 오른쪽 클릭 메뉴가 제목 표시줄까지 Windows의 밝게/어둡게 설정을 따르고, 설정을 바꾸면 바로 바뀝니다.

## [0.17.0] - 2026-12-09

This release carries dongle firmware 0.6.0. For an ESP32-S3-Zero dongle the only change is that it now reports its chip type, so updating is optional.

### Added
- **Cheaper dongle boards.** The dongle firmware now also runs on ESP32-C3 boards: boards with a 0.42" OLED show the dongle's state as text, and the ESP32-C3-Zero and SuperMini show it on their LED. Pairing, the phone helper app and the PC app work the same way. For now an ESP32-C3 dongle is flashed with ESP-IDF tools (see `docs/dongle.md`); updating it from the settings window comes in a later version.

---

이번 버전에는 동글 펌웨어 0.6.0이 들어 있습니다. ESP32-S3-Zero 동글은 칩 종류를 알려 주는 것 말고는 바뀐 점이 없어 업데이트하지 않아도 됩니다.

### 추가
- **더 저렴한 동글 보드.** 동글 펌웨어가 ESP32-C3 보드에서도 동작합니다. 0.42인치 OLED가 달린 보드는 동글 상태를 글자로 보여 주고, ESP32-C3-Zero와 SuperMini는 LED로 보여 줍니다. 페어링, 폰 도우미 앱, PC 앱은 그대로 쓰면 됩니다. ESP32-C3 동글은 당분간 ESP-IDF 도구로 펌웨어를 올립니다(`docs/dongle.md` 참고). 설정 창에서 업데이트하는 기능은 다음 버전에 추가됩니다.

## [0.16.0] - 2026-12-08

This release carries dongle firmware 0.5.0. Update the dongle from the settings window (**Dongle** page) after installing.

### Added
- **Media keys go to the phone.** While the pointer is on the phone, the keyboard's volume knob and media keys (volume up/down, mute, play/pause, next/previous track, stop) control the phone instead of the PC. Needs dongle firmware 0.5.0.
- **Name your dongle.** Each dongle now shows up on phones as "Twinput-" plus a short code (by default the last 4 characters of its Bluetooth address, e.g. "Twinput-3F2A"), so you can tell your dongle apart from others when pairing. Change the part after "Twinput-" in the settings window (**Dongle** page): letters, digits, "-" and "_", up to 12 characters. The name is stored in the dongle, so it stays the same on other PCs.

### Known issue
- Right after the dongle update, a phone may stay connected without working as a keyboard and mouse (seen once on a Galaxy). If the pointer does nothing on the phone, open the phone's Bluetooth settings and tap the Twinput device once; after that it reconnects by itself as before. If media keys still do nothing, remove the dongle from the phone's Bluetooth settings and pair it again.

---

이번 버전에는 동글 펌웨어 0.5.0이 들어 있습니다. 설치한 뒤 설정 창(**동글** 페이지)에서 동글을 업데이트하세요.

### 추가
- **미디어 키가 폰으로 갑니다.** 포인터가 폰에 있는 동안 키보드의 볼륨 노브와 미디어 키(볼륨 올림/내림, 음소거, 재생/일시정지, 다음/이전 곡, 정지)가 PC 대신 폰을 조절합니다. 동글 펌웨어 0.5.0이 필요합니다.
- **동글 이름 정하기.** 이제 동글이 폰에 "Twinput-"과 짧은 코드(기본값은 블루투스 주소의 마지막 4자리, 예: "Twinput-3F2A")로 보여서, 페어링할 때 내 동글을 다른 동글과 구별할 수 있습니다. 설정 창(**동글** 페이지)에서 "Twinput-" 뒷부분을 바꿀 수 있습니다(영문, 숫자, "-", "_", 최대 12자). 이름은 동글에 저장되므로 다른 PC에서도 그대로입니다.

### 알려진 문제
- 동글을 업데이트한 직후, 폰이 연결은 되어 있는데 키보드·마우스로 동작하지 않을 수 있습니다(Galaxy에서 한 번 확인). 폰에서 포인터가 움직이지 않으면 폰의 블루투스 설정에서 Twinput 기기를 한 번 누르세요. 그 뒤로는 예전처럼 저절로 다시 연결됩니다. 그래도 미디어 키가 동작하지 않으면 폰의 블루투스 설정에서 동글을 삭제하고 다시 페어링하세요.

## [0.15.2] - 2026-12-07

### Changed
- The edge crossing effect is back to the lighter look of 0.15.0 (thin glow and small dotted arrows); the stronger look of 0.15.1 was too distracting.

---

### 변경
- 경계 전환 표시를 0.15.0의 가벼운 모양(얇은 빛과 작은 점 화살표)으로 되돌렸습니다. 0.15.1의 강한 표시는 너무 거슬렸습니다.

## [0.15.1] - 2026-12-07

### Changed
- The edge crossing effect is easier to notice: a thicker, solid accent-colored band, larger arrows with a faint shadow so they show on light backgrounds, and full brightness held for most of the half second instead of a brief peak.

---

### 변경
- 경계 전환 표시가 더 눈에 잘 띕니다. 띠가 더 두껍고 진한 강조색이 되었고, 화살표가 커졌으며 밝은 배경에서도 보이도록 옅은 그림자가 생겼습니다. 0.5초 동안 잠깐 밝아졌다 사라지는 대신 대부분의 시간을 최대 밝기로 유지합니다.

## [0.15.0] - 2026-12-07

### Added
- **Edge crossing effect.** When the pointer moves to the phone or comes back, the phone's edge on the PC screen glows briefly (0.5 s) with small dotted arrows pointing the way focus went, so you can tell at a glance which side now has the mouse and keyboard. It also shows on an emergency return. Turn it off in the settings window (**Input** page, **Show edge crossing effect**).

---

### 추가
- **경계 전환 표시.** 포인터가 폰으로 넘어가거나 돌아올 때, PC 화면의 폰 쪽 경계선이 잠깐(0.5초) 빛나면서 포커스가 넘어간 방향으로 작은 점 화살표가 나타납니다. 지금 마우스와 키보드가 어느 쪽에 있는지 한눈에 알 수 있습니다. 비상 복귀할 때도 나타납니다. 설정 창(**입력** 페이지, **경계 전환 표시**)에서 끌 수 있습니다.

## [0.14.2] - 2026-12-03

This release carries dongle firmware 0.4.3. Update the dongle from the settings window (**Dongle** page) after installing.

### Fixed
- A phone that went out of range sometimes could not reconnect, and had to be removed from the phone's Bluetooth settings and paired again (seen on iPhone). When a paired phone reconnected, the dongle immediately asked it to start security; if the link dropped at that moment, the Bluetooth stack treated it as a failed pairing and deleted the phone's keys. Firmware 0.4.3 lets the paired phone encrypt the link by itself and asks only if it has not done so after 5 seconds. Not yet confirmed on a phone.
- The dongle now reports more detail when a connection or pairing fails, to help find the cause.

---

이 릴리스에는 동글 펌웨어 0.4.3이 들어 있습니다. 설치한 뒤 설정 창(**동글** 페이지)에서 동글을 업데이트하세요.

### 수정
- 범위 밖으로 나갔던 폰이 돌아와도 다시 연결되지 않아, 폰의 블루투스 설정에서 삭제하고 다시 페어링해야 하는 경우가 있었습니다(아이폰에서 확인). 페어링된 폰이 다시 연결되면 동글이 곧바로 보안 절차를 요청했는데, 그 순간 연결이 끊기면 블루투스 스택이 이를 페어링 실패로 보고 그 폰의 키를 지웠습니다. 펌웨어 0.4.3은 페어링된 폰이 스스로 연결을 암호화하도록 기다리고, 5초가 지나도 하지 않을 때만 요청합니다. 실제 폰에서는 아직 확인하지 못했습니다.
- 연결이나 페어링이 실패할 때 동글이 원인을 찾는 데 도움이 되는 정보를 더 자세히 알립니다.

## [0.14.1] - 2026-12-02

This release carries dongle firmware 0.4.2. Update the dongle from the settings window (**Dongle** page) after installing.

### Fixed
- iPhones did not list the Twinput dongle while pairing was open (Android phones did). Firmware 0.4.2 changes only the dongle's advertisement to follow Apple's accessory rules: it no longer advertises a preferred connection interval (the connection interval is still requested after connecting), it puts its name in the scan response too, and it advertises its TX power. Not yet confirmed on an iPhone.

---

이 릴리스에는 동글 펌웨어 0.4.2가 들어 있습니다. 설치한 뒤 설정 창(**동글** 페이지)에서 동글을 업데이트하세요.

### 수정
- 페어링이 열려 있어도 아이폰의 블루투스 목록에 Twinput 동글이 나오지 않았습니다(Android 폰에는 나왔습니다). 펌웨어 0.4.2는 동글의 광고만 애플 액세서리 규칙에 맞게 바꿉니다: 희망 연결 간격을 더 이상 광고하지 않고(연결 간격은 연결한 뒤 그대로 요청합니다), 이름을 스캔 응답에도 넣으며, 송신 세기를 광고합니다. 아이폰에서는 아직 확인하지 못했습니다.

## [0.14.0] - 2026-12-02

### Changed
- **New settings window.** Left-clicking the tray icon now opens one settings window in the Windows 11 Settings style (Mica background, light/dark following Windows, navigation on the left, cards of settings on the right). Every setting and feature the tray menu and the separate windows used to hold is there, and **changes apply and are saved at once** (there is no Save or Cancel button):
  - **Connection:** the status card (how the phone is connected, or the cause, the numbered steps, **Try again**, the pointer acceleration fix, **Open log file** and **Details**), **Pair a new phone** (with the passkey box, progress and errors on the card) and **Pause**.
  - **Phone:** **Phone model** (list or **Custom size**), **Phone position** (drag the phone onto a free monitor edge) and **Keep phone screen on while connected** (USB cable connection only).
  - **Dongle:** the firmware version and the update card (notes, progress, retry), and **Forget all…** for the paired phones.
  - **Helper app:** the QR code and address for the phone helper app, and **Install over USB** (USB cable connection only).
  - **Input:** sliders for the accidental entry guard (skipped ends, push distance, reset after pausing) and the emergency return key.
  - **General:** language, Start with Windows, check for updates, **Advanced** (USB cable connection with its warning, turning off USB debugging on exit) and About (version, install folder, log, help).
- The right-click menu of the tray icon is now short: **Open Twinput settings**, **Pause** / **Resume**, **Pair a new phone…** and **Exit**. Clicking a Windows notification opens the settings page it is about.
- Pairing, the dongle firmware update and the other flows keep their rules: Twinput does not switch to the phone while pairing is open or the firmware is being written, closing the settings window closes an open pairing (a firmware update keeps going and shows its progress when the window is reopened), and the Twinput update still comes before a firmware update.
- The old separate windows (connection help, pairing, firmware update, helper app QR, custom screen size, phone position) are gone; their contents are pages and cards of the settings window.
- The settings window uses WPF-UI (MIT), listed in the third-party notices.
- The dongle firmware version and update are now one card (version on the left, update button on the right, notes and progress below), and the notes say the update usually takes around 10 seconds, a minute at most.

---

### 변경
- **새 설정 창.** 트레이 아이콘을 왼쪽 클릭하면 Windows 11 설정 앱 모양의 설정 창 하나가 열립니다(Mica 배경, Windows를 따르는 밝게/어둡게, 왼쪽 내비게이션, 오른쪽 설정 카드). 지금까지 트레이 메뉴와 별도 창에 있던 모든 설정과 기능이 여기에 있고, **바꾸면 바로 적용되고 저장됩니다**(저장·취소 버튼이 없습니다).
  - **연결:** 상태 카드(폰이 어떻게 연결되었는지, 또는 원인·번호가 붙은 해결 단계·**다시 시도**·포인터 가속 끄기·**로그 파일 열기**·**자세한 정보**), **새 폰 페어링**(번호 입력란·진행·오류가 카드 안에 나옵니다), **일시 정지**.
  - **폰:** **폰 기종**(목록 또는 **직접 입력**), **폰 위치**(폰을 모니터의 빈 가장자리로 끌기), **연결된 동안 폰 화면 켜짐 유지**(USB 케이블 연결에서만).
  - **동글:** 펌웨어 버전과 업데이트 카드(안내·진행률·다시 시도), 페어링된 폰을 지우는 **모두 지우기…**.
  - **도우미 앱:** 폰 도우미 앱의 QR 코드와 주소, **USB로 설치**(USB 케이블 연결에서만).
  - **입력:** 오진입 방지 슬라이더(제외할 양 끝, 밀어내는 거리, 멈추면 처음부터)와 비상 복귀 키.
  - **일반:** 언어, Windows 시작 시 자동 실행, 업데이트 확인, **고급**(경고가 있는 USB 케이블 연결, 종료 시 USB 디버깅 끄기), 정보(버전, 설치 폴더, 로그, 도움말).
- 트레이 아이콘의 오른쪽 클릭 메뉴는 짧아졌습니다: **Twinput 설정 열기**, **일시 정지** / **다시 시작**, **새 폰 페어링…**, **종료**. Windows 알림을 클릭하면 그 알림과 관련된 설정 페이지가 열립니다.
- 페어링, 동글 펌웨어 업데이트 등의 규칙은 그대로입니다: 페어링이 열려 있거나 펌웨어를 쓰는 동안에는 폰 모드로 넘어가지 않고, 설정 창을 닫으면 열려 있는 페어링도 닫히며(펌웨어 업데이트는 계속되고 창을 다시 열면 진행률이 보입니다), Twinput 업데이트가 펌웨어 업데이트보다 먼저입니다.
- 예전의 별도 창(연결 문제 안내, 페어링, 펌웨어 업데이트, 도우미 앱 QR, 화면 크기 직접 입력, 폰 위치)은 없어지고, 그 내용이 설정 창의 페이지와 카드가 되었습니다.
- 설정 창은 WPF-UI(MIT)를 쓰며 제3자 소프트웨어 고지에 추가했습니다.
- 동글 펌웨어 버전과 업데이트가 카드 한 장으로 합쳐졌습니다(왼쪽에 버전, 오른쪽에 업데이트 버튼, 아래에 안내와 진행률). 안내 문구는 업데이트가 보통 10초 안팎, 길어도 1분 걸린다고 알려 줍니다.

## [0.13.0] - 2026-12-02

This release carries dongle firmware 0.4.1.

### Added
- **Dongle firmware update**: every Twinput release carries the firmware for the Twinput dongle. When the plugged-in dongle has an older version, Twinput shows a notification once per version ("Dongle firmware X → Y update available") and the tray menu shows **Update dongle firmware… (X → Y)**; without an update the item just shows the current version (**Dongle firmware X**) and is hidden when no dongle is plugged in. The update window first explains that it takes about a minute, that the phone cannot be controlled meanwhile, that the dongle must not be unplugged and that pairings are kept; **Start update** shows the progress, then the new version. If it fails or is interrupted, **Try again** repeats it. While it writes, the window cannot be closed and Twinput does not switch to the phone, connection-problem notifications are not shown, and exiting Twinput asks for confirmation.
- Order with Twinput's own update: the Twinput update comes first (the firmware comes with it). The firmware notification and window wait while Twinput is checking for, downloading or showing an update, and a Twinput update waits while the dongle is being written.

---

이 릴리스에는 동글 펌웨어 0.4.1이 들어 있습니다.

### 추가
- **동글 펌웨어 업데이트**: Twinput 릴리스마다 Twinput 동글용 펌웨어가 들어 있습니다. 꽂혀 있는 동글의 버전이 더 낮으면 버전마다 한 번 알림("동글 펌웨어 X → Y 업데이트가 있습니다")을 보여 주고, 트레이 메뉴에 **동글 펌웨어 업데이트… (X → Y)**가 나타납니다. 업데이트가 없으면 같은 항목이 현재 버전(**동글 펌웨어 X**)만 보여 주고, 동글이 꽂혀 있지 않으면 숨겨집니다. 업데이트 창은 먼저 1분 정도 걸리고, 그동안 폰을 조작할 수 없으며, 동글을 뽑지 말아야 하고, 페어링은 유지된다는 것을 알려 줍니다. **업데이트 시작**을 누르면 진행률을 보여 주고 끝나면 새 버전을 표시합니다. 실패하거나 중간에 끊겼다면 **다시 시도**로 반복할 수 있습니다. 쓰는 동안에는 창을 닫을 수 없고 Twinput이 폰 모드로 넘어가지 않으며 연결 문제 알림도 내지 않고, Twinput을 종료하려 하면 확인을 받습니다.
- Twinput 자체 업데이트와의 순서: Twinput 업데이트가 먼저입니다(펌웨어가 그 안에 들어 있습니다). Twinput이 업데이트를 확인·내려받는 중이거나 업데이트 창이 열려 있는 동안에는 펌웨어 알림과 창이 기다리고, 동글에 쓰는 동안에는 Twinput 업데이트가 기다립니다.

## [0.12.0] - 2026-12-02

### Fixed
- The log could silently disappear while another program (for example a log viewer such as tail) had `twinput.log` open: Twinput waited about 10 seconds to open it and, if the fallback file could not be opened either, dropped every line. Now it moves on after a moment to `twinput-<pid>.log` in the same folder (or in TEMP), says why on the first line of that file, never drops lines (they are kept in memory until a file can be opened), and goes back to `twinput.log` once it is free. The log is also opened so that read-only watchers can keep reading while Twinput writes.

### Added
- **Get phone helper app…** (tray menu, always shown): a window with a QR code and the download address (with a **Copy** button) for the phone helper app, so people who only use the dongle can install it without a USB cable or USB debugging. Scan the QR code, allow **Install unknown apps** the first time, install, then open the app and allow **Nearby devices**. The helper app is optional; it makes the cursor cross the screen edge exactly when the phone is rotated or folded. The release workflow now also uploads the signed app as the release asset `Twinput-Companion.apk` (the QR code points to the latest release). **Install phone helper app…** is unchanged and still appears only with the USB cable connection.
- QR codes are drawn with QRCoder (MIT), listed in the third-party notices.
- The phone helper app now finds the paired Twinput dongle by itself and tells it the phone's screen size, rotation, fold state and model, again whenever they change (needs dongle firmware 0.4.1 or later). It needs no developer options or USB debugging: on first start it asks for **Nearby devices** and points to the battery setting. Switching USB debugging with the cable moved to an optional setting in the app, off by default.

---

### 수정
- 다른 프로그램(예: tail 같은 로그 보기 프로그램)이 `twinput.log`를 열어 두고 있으면 로그가 조용히 사라질 수 있었습니다. Twinput이 약 10초 동안 열기를 기다리다가 대체 파일도 열지 못하면 모든 줄을 버렸습니다. 이제는 잠깐 시도한 뒤 같은 폴더(또는 TEMP)의 `twinput-<pid>.log`에 쓰고, 그 파일 첫 줄에 이유를 남기며, 줄을 버리지 않고(파일을 열 수 있을 때까지 메모리에 보관), `twinput.log`가 풀리면 다시 그쪽으로 돌아갑니다. 읽기 전용 감시 프로그램이 읽는 중에도 Twinput이 쓸 수 있게 파일을 엽니다.

### 추가
- **폰 도우미 앱 받기…**(트레이 메뉴, 항상 표시): 폰 도우미 앱의 QR 코드와 다운로드 주소(**복사** 버튼 포함)를 보여 주는 창이 생겼습니다. 동글만 쓰는 사용자도 USB 케이블이나 USB 디버깅 없이 설치할 수 있습니다. QR 코드를 찍고, 처음 한 번 **출처를 알 수 없는 앱 설치**를 허용해 설치한 뒤, 앱을 열어 **근처 기기** 권한을 허용하세요. 도우미 앱은 선택 사항이며, 폰을 돌리거나 접을 때도 커서가 화면 끝을 정확하게 넘나들게 합니다. 릴리스 워크플로가 서명된 앱을 릴리스 자산 `Twinput-Companion.apk`로도 올립니다(QR 코드는 최신 릴리스를 가리킵니다). **폰 도우미 앱 설치…**는 그대로이며 USB 케이블 연결에서만 나타납니다.
- QR 코드는 QRCoder(MIT)로 그리며, 제3자 소프트웨어 고지에 추가했습니다.
- 폰 도우미 앱이 페어링된 Twinput 동글을 스스로 찾아 폰의 화면 크기, 회전, 접힘 상태, 기종을 알리고, 바뀔 때마다 다시 알립니다(동글 펌웨어 0.4.1 이상 필요). 개발자 옵션이나 USB 디버깅이 필요 없으며, 처음 실행할 때 **근처 기기** 권한을 묻고 배터리 설정을 안내합니다. 케이블에 맞춰 USB 디버깅을 켜고 끄는 기능은 앱 안의 선택 설정으로 옮겼고 기본은 꺼져 있습니다.

## [0.11.0] - 2026-12-02

These features need dongle firmware 0.3.0 or later.

### Added
- **Pair a new phone…** (tray menu): the dongle normally refuses new phones; this opens it for 60 seconds and shows a window that guides you. On the phone, choose **Twinput** in the Bluetooth settings; the phone then shows a 6-digit number, which you type into the box in the pairing window (digits only, leading zeros allowed) and confirm with the button or Enter. The window shows progress and an error if the number is not accepted, closes itself when paired, and offers **Try again** if it fails or time runs out. Closing the window closes pairing. While the window is open Twinput does not switch to the phone, so your keyboard types into the window. The dongle's LED shows blue while the window is open, purple while a phone is pairing and green when connected.
- **Forget all phones paired with the dongle…** (tray menu, advanced): asks for confirmation and reminds you to delete the dongle (Twinput) in each phone's Bluetooth settings too.
- **Phone model** (tray menu): choose your phone (Galaxy Z Fold7 unfolded/folded, Z Flip7 main/cover, Z Flip7 FE, S25, S25+/Ultra) or enter a **custom size**. The dongle cannot read the phone's screen size, so the chosen size is used to estimate the phone cursor position. For foldables choose one screen for now. The choice is saved and applied at startup.
- The connection help now points to **Pair a new phone…** and says to choose **Twinput** on the phone and type the number it shows into the pairing window on the laptop.

---

이 기능에는 동글 펌웨어 0.3.0 이상이 필요합니다.

### 추가
- **새 폰 페어링…**(트레이 메뉴): 동글은 평소에 새 폰을 거부하는데, 이 메뉴가 60초 동안 문을 열고 안내 창을 띄웁니다. 폰의 블루투스 설정에서 **Twinput**을 선택하면 폰이 6자리 번호를 보여 주고, 그 번호를 페어링 창의 입력란에 입력(숫자만, 앞자리 0 허용)한 뒤 확인 버튼이나 Enter를 누르세요. 창은 진행 상황과, 번호가 받아들여지지 않았을 때의 오류를 보여 주고, 페어링되면 저절로 닫히며, 실패하거나 시간이 지나면 **다시 시도**를 줍니다. 창을 닫으면 페어링도 닫힙니다. 창이 열려 있는 동안 Twinput이 폰 모드로 넘어가지 않아 키보드 입력이 창에 들어갑니다. 동글의 LED는 창이 열려 있으면 파랑, 폰이 페어링 중이면 보라, 연결되면 초록입니다.
- **동글의 페어링 모두 지우기…**(트레이 메뉴, 고급): 확인을 받고, 각 폰의 블루투스 설정에서도 동글(Twinput)을 삭제하라고 알려 줍니다.
- **폰 기종**(트레이 메뉴): 내 폰(Galaxy Z Fold7 펼침/접힘, Z Flip7 메인/커버, Z Flip7 FE, S25, S25+/Ultra)을 고르거나 **직접 입력**할 수 있습니다. 동글은 폰의 화면 크기를 알 수 없어서 고른 크기로 폰 커서 위치를 추정합니다. 폴드·플립은 지금은 화면 하나를 골라야 합니다. 선택은 저장되고 시작할 때 적용됩니다.
- 연결 문제 안내가 **새 폰 페어링…**을 알려 주고, 폰에서 **Twinput**을 선택한 뒤 폰에 표시된 번호를 노트북의 페어링 창에 입력하라고 안내합니다.

## [0.10.0] - 2026-12-01

### Added
- Help for the wireless dongle: when the Twinput dongle is plugged in but the phone is not connected over Bluetooth (and no USB cable is connected), the connection help window and notification now say to turn on the phone's Bluetooth, pair "Twinput" the first time, or (with the cable connection option on) use a USB cable.
- **The Twinput dongle is now the normal connection.** The USB cable connection needs USB debugging on the phone, which some banking and security apps refuse to run with, so it is now an **advanced option**: tray menu → **Use USB cable connection (needs USB debugging)**, off by default for new installs. Turning it on shows a warning about USB debugging and banking apps. If you already used Twinput with a USB cable, the option is turned on once for you so nothing stops working.
- While the cable connection is off, the USB-only tray items (**Keep phone screen on while connected**, **Turn off phone USB debugging on exit**, **Install phone helper app…**) are hidden.
- New help message when no dongle is plugged in: plug the Twinput dongle into a USB port (it does not mention USB debugging).
- Unplugging the dongle while Twinput runs is noticed within a few seconds, and plugging it back in reconnects without restarting the app.

### Changed
- Twinput no longer starts adb while the USB cable connection is off, and stops the adb server it started when you turn the option off or exit. adb now runs without network discovery, so Windows should no longer ask to allow adb through the firewall.

---

### 추가
- 무선 동글 안내: Twinput 동글은 꽂혀 있는데 폰이 블루투스로 연결되지 않았고 USB 케이블도 없으면, 연결 문제 안내 창과 알림이 폰의 블루투스를 켜고, 처음이면 "Twinput"을 페어링하라고 알려 줍니다(USB 케이블 연결 옵션이 켜져 있으면 USB 케이블을 써도 됩니다).
- **이제 Twinput 동글이 기본 연결입니다.** USB 케이블 연결은 폰의 USB 디버깅이 필요한데 일부 은행·보안 앱이 이를 켜 두면 실행을 거부하므로 **고급 옵션**이 되었습니다. 트레이 메뉴 → **USB 케이블 연결 사용 (USB 디버깅 필요)**이며 새 설치는 꺼져 있습니다. 켤 때 USB 디버깅과 은행 앱에 대한 경고가 나옵니다. 이미 USB 케이블로 쓰고 있었다면 아무것도 끊기지 않도록 처음 한 번 저절로 켜집니다.
- 케이블 연결이 꺼져 있으면 USB 전용 트레이 항목(**연결된 동안 폰 화면 켜짐 유지**, **종료할 때 폰 USB 디버깅 끄기**, **폰 도우미 앱 설치…**)이 숨겨집니다.
- 동글이 꽂혀 있지 않을 때의 새 안내: Twinput 동글을 USB 포트에 꽂으세요(USB 디버깅 이야기는 하지 않습니다).
- Twinput 실행 중에 동글을 빼면 몇 초 안에 알아채고, 다시 꽂으면 앱을 다시 시작하지 않아도 연결됩니다.

### 변경
- USB 케이블 연결이 꺼져 있으면 adb를 실행하지 않고, 옵션을 끄거나 종료할 때 Twinput이 띄운 adb 서버를 끕니다. adb가 네트워크 검색 없이 실행되므로 Windows가 adb의 방화벽 허용을 묻지 않을 것입니다.

## [0.9.0] - 2026-11-30

### Added
- **Keep phone screen on while connected** (tray menu, on by default): the phone screen no longer turns off or locks while the phone is connected. The screen stays lit, so mind the battery and screen burn-in; unplugging the cable restores the original setting. The choice is saved.
- Tip: if the phone still locks too often, add the laptop's Bluetooth as a trusted device in the phone's Smart Lock; next to the laptop the phone then stays unlocked.

---

### 추가
- **연결된 동안 폰 화면 켜짐 유지**(트레이 메뉴, 기본값 켜짐): 폰이 연결된 동안 화면이 꺼지거나 잠기지 않습니다. 화면이 계속 켜져 있으니 배터리와 화면 잔상에 유의하세요. 케이블을 빼면 원래 설정으로 돌아갑니다. 선택은 저장됩니다.
- 팁: 잠금이 자주 걸리면 폰의 Smart Lock(신뢰할 수 있는 기기)에 노트북 블루투스를 등록하면 노트북 옆에서는 잠금 해제가 유지됩니다.

## [0.8.0] - 2026-11-27

### Changed
- **PhoneEdge is now Twinput** (twin + input). The app, the installer, the tray, windows, notifications and the phone helper app's visible name ("Twinput Companion") all use the new name. The helper app keeps its Android application id, so an installed helper app keeps updating and keeps its permission.
- The installer id changed, so **an installed PhoneEdge does not update itself to Twinput**: install Twinput once from the new setup file (`Twinput-win-x64-Setup.exe`). The first time Twinput starts it copies your settings (language, phone positions, helper-app state, options) from PhoneEdge's folder, turns on **Start with Windows** if PhoneEdge had it on and removes PhoneEdge's entry, and shows a one-time notice (asking you to exit PhoneEdge first if it is still running). PhoneEdge itself is not touched: remove it in **Settings → Apps → Installed apps**.
- Updates now use their own channel (`win-x64`) so an old PhoneEdge can never download a Twinput package and apply it over itself.
- The GitHub repository is now `ssicci/twinput`, the log file is `twinput.log`, and the developer update-source variable is `TWINPUT_UPDATE_SOURCE`.

---

### 변경
- **PhoneEdge가 Twinput(트윈풋, twin + input)으로 이름이 바뀌었습니다.** 앱, 설치 프로그램, 트레이, 창, 알림, 폰 도우미 앱의 보이는 이름("Twinput 도우미")이 모두 새 이름을 씁니다. 도우미 앱은 안드로이드 앱 ID를 그대로 두므로, 설치된 도우미 앱은 계속 업데이트되고 권한도 유지됩니다.
- 설치 프로그램 ID가 바뀌어서 **설치된 PhoneEdge는 저절로 Twinput으로 업데이트되지 않습니다.** 새 설치 파일(`Twinput-win-x64-Setup.exe`)로 Twinput을 한 번 설치하세요. Twinput은 처음 실행할 때 PhoneEdge 폴더에서 설정(언어, 폰 위치, 도우미 앱 상태, 옵션)을 복사해 오고, PhoneEdge의 **Windows 시작 시 자동 실행**이 켜져 있었다면 Twinput의 것을 켜고 PhoneEdge의 등록을 지우며, 안내를 한 번 보여 줍니다(PhoneEdge가 아직 실행 중이면 먼저 종료하라고 알려 줍니다). PhoneEdge 자체는 건드리지 않으니 **설정 → 앱 → 설치된 앱**에서 제거하세요.
- 업데이트는 이제 자체 채널(`win-x64`)을 써서, 옛 PhoneEdge가 Twinput 패키지를 받아 자기 위에 적용하는 일이 없도록 했습니다.
- GitHub 저장소는 `ssicci/twinput`, 로그 파일은 `twinput.log`, 개발자용 업데이트 소스 환경 변수는 `TWINPUT_UPDATE_SOURCE`입니다.

## [0.7.1] - 2026-11-26

### Fixed
- In the phone position window, **Save** and **Cancel** did nothing, so the new position was never saved.

---

### 수정
- 폰 위치 설정 창에서 **저장**과 **취소** 버튼을 눌러도 아무 반응이 없어 새 위치가 저장되지 않던 문제를 고쳤습니다.

## [0.7.0] - 2026-11-26

### Added
- **Phone position window** (tray menu → **Phone position…**): the phone can now be on any of the four sides of your monitors, not only to the right or left. The window draws your monitors as numbered boxes; drag the phone onto a free edge and it snaps to the whole free part of that edge. An edge that touches another monitor cannot be used, and with monitors of different size only the untouched part is offered. **Identify** shows a big number on each monitor for 2 seconds.
- The phone position is remembered **per set of monitors** (for example office and home). Monitors are recognized by the identity they report (model and serial number), so a changed resolution or port does not matter. A set PhoneEdge has not seen before starts with the default (right edge of the rightmost monitor) and shows a notification asking you to set the position; if notifications are off, the window opens by itself. The 0.6 left/right choice is carried over to your current monitors.
- **Accidental entry guard:** the ends of the phone position (10% each) no longer enter phone mode, so window close buttons, the Start button and taskbar corners keep working, and you must push about 120 mouse counts past the edge (moving back, or pausing for half a second, starts over). The values can be changed with `EntryGuard` in `settings.json`.

### Changed
- When the monitors change (plugging, unplugging, rearranging), PhoneEdge returns to the laptop first and picks the position for the new set of monitors. The tray menu's **Phone position** submenu (right/left) is replaced by the window above.

---

### 추가
- **폰 위치 설정 창**(트레이 메뉴 → **폰 위치 설정…**): 이제 폰을 오른쪽·왼쪽뿐 아니라 모니터의 네 방향 어디에나 둘 수 있습니다. 창은 모니터를 번호가 붙은 상자로 그려 주고, 폰을 빈 가장자리로 끌면 그 가장자리의 빈 구간 전체에 붙습니다. 다른 모니터와 맞닿은 가장자리는 쓸 수 없고, 모니터 크기가 다르면 닿지 않은 부분만 고를 수 있습니다. **식별**을 누르면 각 모니터에 큰 번호를 2초간 띄웁니다.
- 폰 위치는 **모니터 구성마다**(예: 회사와 집) 기억합니다. 모니터가 알리는 정보(모델과 시리얼 번호)로 모니터를 알아보므로 해상도나 연결 포트가 바뀌어도 상관없습니다. PhoneEdge가 처음 보는 구성은 기본값(가장 오른쪽 모니터의 오른쪽 끝)으로 시작하고, 폰 위치를 정해 달라는 알림을 띄웁니다(알림이 꺼져 있으면 설정 창이 바로 열립니다). 0.6의 왼쪽/오른쪽 선택은 현재 모니터 구성으로 이전됩니다.
- **오진입 방지:** 폰 자리 양 끝(각 10%)에서는 폰 모드로 들어가지 않아 창 닫기 단추, 시작 단추, 작업 표시줄 모서리가 그대로 동작하고, 가장자리를 넘어 마우스 카운트를 약 120만큼 더 밀어야 들어갑니다(반대로 움직이거나 0.5초 멈추면 처음부터). `settings.json`의 `EntryGuard`로 값을 바꿀 수 있습니다.

### 변경
- 모니터가 바뀌면(꽂기·뽑기·배치 변경) PhoneEdge가 먼저 노트북으로 돌아오고, 새 모니터 구성의 폰 위치를 고릅니다. 트레이 메뉴의 **폰 위치** 하위 메뉴(오른쪽/왼쪽)는 위 설정 창으로 바뀌었습니다.

## [0.6.1] - 2026-11-26

### Fixed
- Checking for updates failed with "connection refused" when Windows has a proxy set manually (for example a company proxy) and the laptop is on another network such as a phone hotspot. PhoneEdge still uses the Windows proxy first, and if it cannot reach the proxy it now retries the same request directly.

---

### 수정
- Windows에 프록시가 수동으로 설정된 노트북(예: 회사 프록시)을 휴대폰 핫스팟 같은 다른 네트워크에 연결하면, 업데이트 확인이 "연결을 거부했으므로 연결하지 못했습니다"로 실패하던 문제를 고쳤습니다. 지금처럼 Windows 프록시를 먼저 쓰고, 프록시에 닿지 못하면 같은 요청을 직접 연결로 다시 보냅니다.

## [0.6.0] - 2026-11-26

### Added
- **Phone position** setting in the tray menu: put the phone to the **left** of the laptop as well as to the right (the default). With the phone on the left, push the cursor past the left edge of the leftmost monitor to enter; it appears at the phone's right edge, and pushing past the phone's right edge returns you to the same height at the laptop's left edge. The choice is saved and applies immediately (changing it in phone mode returns to the laptop first). Above/below is not supported yet.

---

### 추가
- 트레이 메뉴의 **폰 위치** 설정: 폰을 노트북 오른쪽(기본)뿐 아니라 **왼쪽**에도 둘 수 있습니다. 폰이 왼쪽에 있으면 가장 왼쪽 모니터의 왼쪽 끝 밖으로 밀어 들어가고, 커서는 폰의 오른쪽 끝에서 나타나며, 폰의 오른쪽 끝 밖으로 밀면 노트북 왼쪽 끝의 같은 높이로 돌아옵니다. 선택은 저장되고 바로 적용됩니다(폰 모드 중에 바꾸면 먼저 노트북으로 돌아옵니다). 위·아래 배치는 아직 지원하지 않습니다.

## [0.5.3] - 2026-11-25

### Fixed
- The mouse could not cross over to the phone when a tool such as PowerToys Mouse Without Borders was running. Those tools make Windows report real mouse movement without a device handle, and PhoneEdge discarded such movement as synthetic input, so it never saw the cursor reach the screen edge.

---

### 수정
- PowerToys Mouse Without Borders 같은 도구가 실행 중이면 마우스가 폰으로 넘어가지 않던 문제를 고쳤습니다. 이런 도구가 있으면 Windows가 실제 마우스 움직임을 장치 정보 없이 전달하는데, PhoneEdge가 이를 프로그램이 만든 입력으로 보고 버려서 커서가 화면 끝에 닿은 것을 알지 못했습니다.

## [0.5.2] - 2026-11-25

### Changed
- An installed phone helper app is now updated automatically when PhoneEdge brings a newer one, the next time the phone is connected, without asking. It waits while you are using the phone, tries once per connection, and leaves **Update phone helper app…** in the menu if it fails. The first install still asks for confirmation.

---

### 변경
- 폰 도우미 앱이 이미 설치되어 있으면, PhoneEdge에 더 새로운 버전이 들어올 때 다음 연결에서 묻지 않고 자동으로 업데이트합니다. 폰을 쓰는 중이면 끝날 때까지 기다리고, 연결 한 번에 한 번만 시도하며, 실패하면 메뉴에 **폰 도우미 앱 업데이트…**를 남겨 둡니다. 처음 설치할 때는 지금처럼 확인을 받습니다.

## [0.5.1] - 2026-11-25

### Changed
- When the phone connects while the help window is open, the window now says the phone is connected and closes by itself after 3 seconds. It stays open if a setting still needs your attention (pointer acceleration).

### Fixed
- With the phone companion app installed, plugging in the cable no longer pops up a "USB debugging is off" help window. The companion turns USB debugging on right away, but the laptop takes 2–3 seconds to see the phone; PhoneEdge now waits up to 10 seconds before calling it a problem.

---

### 변경
- 안내 창이 열려 있을 때 폰이 연결되면 "연결되었습니다"로 바뀌고 3초 뒤 저절로 닫힙니다. 확인할 설정(포인터 가속)이 남아 있으면 닫지 않고 열어 둡니다.

### 수정
- 폰 도우미 앱이 설치되어 있으면 케이블을 꽂을 때마다 "USB 디버깅이 꺼져 있습니다" 안내 창이 뜨던 문제를 고쳤습니다. 도우미 앱이 바로 USB 디버깅을 켜지만 노트북이 폰을 알아보기까지 2~3초가 걸리기 때문으로, 이제 최대 10초까지 기다린 뒤에 문제로 판단합니다.

## [0.5.0] - 2026-11-25

### Added
- Optional phone helper app ("PhoneEdge Companion"): when the phone is ready, the tray menu offers **Install phone helper app…** (and **Update phone helper app…** when a newer one is bundled). The helper app turns the phone's USB debugging on when a USB data connection appears and off when the cable is unplugged, so banking and securities apps work as soon as you unplug. PhoneEdge installs it over USB, gives it its one permission and excludes it from battery optimization. The signed helper app is built in the release workflow and shipped with the installer.

---

### 추가
- 선택 사항인 폰 도우미 앱("PhoneEdge Companion"): 폰이 준비되면 트레이 메뉴에 **폰 도우미 앱 설치…**(더 새로운 앱이 들어 있으면 **폰 도우미 앱 업데이트…**)가 나타납니다. 도우미 앱은 USB 데이터 연결이 생기면 폰의 USB 디버깅을 켜고 케이블을 뽑으면 꺼서, 뽑는 즉시 은행·증권 앱이 동작합니다. PhoneEdge가 USB로 설치하고, 필요한 권한 하나를 주고, 배터리 최적화에서 제외합니다. 서명된 도우미 앱은 릴리스 워크플로에서 빌드해 설치 프로그램에 함께 들어갑니다.

## [0.4.0] - 2026-11-25

### Added
- When you exit PhoneEdge (tray menu "Exit", or signing out / shutting down Windows) while the phone is connected, it now turns off the phone's USB debugging, because banking and securities apps often refuse to run while it is on. It is on by default and can be switched off with "Turn off phone USB debugging on exit" in the tray menu. It does not do this for update restarts or crashes. Unplugging the cable alone does not turn USB debugging off, and to use PhoneEdge again you must turn it back on in the phone's Developer options.

---

### 추가
- 폰이 연결된 상태에서 PhoneEdge를 종료하면(트레이 메뉴 "종료", Windows 로그오프·종료) 폰의 USB 디버깅을 끕니다. 은행·증권 앱이 USB 디버깅이 켜져 있으면 실행을 거부하는 경우가 많기 때문입니다. 기본값은 켜짐이고, 트레이 메뉴의 "종료할 때 폰 USB 디버깅 끄기"로 끌 수 있습니다. 업데이트 재시작이나 오류 종료에서는 끄지 않습니다. 케이블을 뽑는 것만으로는 USB 디버깅이 꺼지지 않으며, PhoneEdge를 다시 쓰려면 폰의 개발자 옵션에서 직접 다시 켜야 합니다.

## [0.3.0] - 2026-11-25

### Added
- "Start with Windows" in the tray menu (off by default, installed app only). It follows the choice you make in Windows Settings → Apps → Startup, and uninstalling removes it.
- "Open install folder" in the tray menu.

---

### 추가
- 트레이 메뉴에 "Windows 시작 시 자동 실행"을 추가했습니다 (기본값 꺼짐, 설치본에서만). Windows 설정 → 앱 → 시작 프로그램에서 바꾼 내용도 따르며, 제거하면 등록도 지워집니다.
- 트레이 메뉴에 "설치 폴더 열기"를 추가했습니다.

## [0.2.1] - 2026-11-24

### Fixed
- Right after an install or an update, the app could not write its log file or the Windows notification icon, so the log was empty and Windows notifications were off for that run. The app now retries for a few seconds, falls back to the TEMP folder for the log if it still cannot write, and records why it failed at the top of the log.

---

### 수정
- 설치나 업데이트 직후 다시 시작된 앱이 로그 파일과 Windows 알림 아이콘을 쓰지 못해, 그 실행 동안 로그가 비고 Windows 알림이 꺼지던 문제를 고쳤습니다. 이제 몇 초 동안 다시 시도하고, 그래도 안 되면 로그를 TEMP 폴더에 쓰며, 실패 이유를 로그 맨 앞에 남깁니다.

## [0.2.0] - 2026-11-23

### Added
- The app can now be shown in English or Korean. It follows the Windows display language by default (Korean for Korean Windows, English otherwise), and the tray menu has a "언어 / Language" submenu (Auto / 한국어 / English) to choose. The choice is saved and applies immediately to the tray menu, tooltip and open windows.
- The update window shows the release notes in the current language only.

---

### 추가
- 앱 화면을 영어 또는 한국어로 표시할 수 있습니다. 기본값은 Windows 표시 언어를 따르고(한국어 Windows는 한국어, 그 외는 영어), 트레이 메뉴의 "언어 / Language" 하위 메뉴(자동 / 한국어 / English)에서 고를 수 있습니다. 선택은 저장되며 트레이 메뉴, 툴팁, 열려 있는 창에 바로 적용됩니다.
- 업데이트 창은 변경 내용을 현재 언어 부분만 보여 줍니다.

## [0.1.0] - 2026-11-23

First release.

### Added
- Push the laptop cursor past the right edge of the screen and the mouse and keyboard move to a USB-connected Android phone (Galaxy Z Fold7 is the reference device). Push the phone cursor past the phone's left edge and they come back.
- Keyboard: Hangul/Hanja keys, right Alt/Ctrl, arrow keys and other extended keys. Mouse: movement, clicks, wheel and back/forward buttons.
- `Ctrl+Alt+Esc` returns to the laptop at any time, and unplugging the phone returns automatically.
- Nothing is installed on the phone. Only USB debugging has to be turned on.
- A tray icon shows the state (not connected, ready, phone mode, paused, problem), with Pause and Exit in its menu.
- When the phone cannot connect, a Windows notification and a help window explain the cause and the fix, with a Retry button and an automatic fix for the phone's pointer acceleration setting.
- Installer (no administrator rights needed) and automatic updates: when a new version is released the app shows what changed and, if you accept, downloads it and restarts.

---

첫 릴리스.

### 추가
- 노트북 커서를 화면 오른쪽 끝 밖으로 밀면 USB로 연결된 안드로이드 폰(갤럭시 Z 폴드7 기준)으로 마우스·키보드 입력이 넘어가고, 폰 커서가 폰 화면 왼쪽 끝을 넘으면 노트북으로 돌아옵니다.
- 키보드는 한/영, 한자, 오른쪽 Alt/Ctrl, 방향키 등을 지원하고, 마우스는 이동·클릭·휠·뒤로/앞으로 버튼을 지원합니다.
- `Ctrl+Alt+Esc`로 언제든 노트북으로 즉시 돌아옵니다. 폰이 끊겨도 자동으로 돌아옵니다.
- 폰에는 앱을 설치하지 않습니다. USB 디버깅만 켜면 됩니다.
- 트레이 아이콘으로 상태(연결 안 됨, 준비됨, 폰 모드, 일시 정지, 문제 있음)를 보여 주고, 일시 정지·종료 메뉴를 제공합니다.
- 폰에 연결하지 못하면 원인과 해결 방법을 Windows 알림과 안내 창으로 알려 주고, 다시 시도와 폰 설정 자동 조치 버튼을 제공합니다.
- 설치 프로그램(관리자 권한 불필요)과 자동 업데이트: 새 버전이 나오면 변경 내용을 보여 주고, 수락하면 내려받아 다시 시작합니다.
