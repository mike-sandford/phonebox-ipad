# PhoneBox for iPad

A native iPadOS shell for the PhoneBox panel, the iPad counterpart of the Android app in `android/`. It shows the
panel full screen and talks to the PhoneBox agent on the Mac over Wi-Fi, pinning the agent's certificate and sending the
paired key exactly as the Android app does. The agent needs no changes. How the pieces fit: [PROTOCOL.md](PROTOCOL.md).

Target: iPad (7th generation) on iPadOS 18. Deployment target iPadOS 17, iPad only. Personal install from Xcode.

## Build and run (on the Mac)

1. `brew install xcodegen` (once).
2. `ios/setup.sh`. The first run creates `ios/Signing.xcconfig` and stops: put your Team ID
   (Xcode › Settings › Accounts › your team) and a bundle identifier such as `com.yourname.phonebox` in it.
3. `ios/setup.sh` again: generates `ios/PhoneBox.xcodeproj`.
4. Open `ios/PhoneBox.xcodeproj`, connect the iPad by cable (Trust, and Settings › Privacy & Security › Developer Mode
   on), pick it as the run destination and press Run. The first launch asks for **Local Network** access: allow it.
5. On the Mac, in the PhoneBox settings: General › Wi-Fi & Tailscale › "Let the phone connect without the USB cable",
   then Wi-Fi › "Pair a phone or iPad over Wi-Fi". On the iPad tap "Scan the pairing QR code" (or scan it with the Camera app
   and choose "Open in PhoneBox"), compare the check code, and tap Pair.

Run `ios/setup.sh` again after pulling changes that add or remove files under `ios/PhoneBox`. The panel itself (`www`) is copied
from `android/app/src/main/assets/www` on every build, so panel changes need no extra step.

Debugging the panel: Safari on the Mac › Develop › (the iPad) › PhoneBox (Debug builds only).

## Using it

* Hold **three fingers** on the screen for a second for the app menu: scan a pairing QR code, switch or forget a
  paired computer, reload the panel.
* **Standby** follows the computer's Settings › Display › Standby. "When the agent stops answering" (or "when the
  USB charge is cut", which on the iPad means "not charging") turns the screen black with the backlight at its lowest
  after the grace period, and lights the panel again by itself when the computer is back. A tap shows the panel for 30
  seconds. The iPad stays awake meanwhile: an app cannot switch a locked iPad's screen back on.
* **Dictation** uses Apple's speech recognition. The first tap asks for Speech Recognition and the microphone; if you
  refused, turn them on in Settings › Apps › PhoneBox. "On this device only" works where the iPad's language supports
  it (otherwise the widget says so).
* **Whiteboard** (widget, Personal): tap it to open a full-screen board. Draw with the Apple Pencil (Apple's tool
  picker: pens, highlighter, eraser, lasso, ruler, colours). A finger draws too until a Pencil has been used in the
  last two weeks (or while Settings › Apple Pencil › Only Draw with Apple Pencil is on); after that only the Pencil
  draws, so a resting hand leaves no marks. The **keyboard** button opens and closes a notes card for typed notes.
  **Save to Notes** opens the share sheet: pick Notes, choose a new note or an existing one, and Save; the note gets
  the title and time, the typed notes and the drawing, and iCloud brings it to Notes on the Mac (an app cannot write
  into Notes by itself, so the share sheet is the way in). The board stays as it is after saving. **Boards** lists
  every kept whiteboard (newest first, with a picture; swipe to delete) to open an earlier one; **New** starts a
  clean board and keeps the old one in the list. Everything stays on the iPad; the widget shows a picture of the board
  it has open. Standby closes an open board (nothing is lost).
* The screen stays on while the panel is in front. For a kiosk, supervise the iPad with Apple Configurator and turn on
  Single App Mode (supervising erases the iPad), or use Guided Access (Settings › Accessibility) without supervising.

## What is done and what is not

Done (built and running on an iPad 7th generation):

* Panel served from the app bundle under `pbpanel://app/`, `/agent/*` forwarded to the agent with certificate pinning,
  the key, and Android's rules (only the panel may use it; a POST is never sent twice).
* Pairing by QR code (in-app scanner or `phonebox://pair` link), stored in the Keychain; several computers.
* Live stream (`/api/stream`) to `window.onAgentStream`, `onAppPause` when the app is hidden.
* Bridge: battery, is24Hour, pcs / selectPc / forgetPc, setBrightness, setOrientation, transport, version, sensors
  (none), trackpad (WebSocket to the agent, HTTP while it opens), setLanguage.
* Full screen, no status bar, home indicator hidden, screen kept on.
* Standby, Dictation, app icon (the Android icon).
* Whiteboard (Apple Pencil, Save to Notes): written, not yet built on the iPad.
* iPad page templates (12 × 10) in the agent's New page dialog.

Left out:

* Not possible on iPad without special entitlements: Wake-on-LAN (UDP broadcast), volume keys, vibration, room-light
  and proximity sensors, home-screen replacement. The panel hides those features when the bridge lacks them.

## Android-only bits in the agent to revisit

Things the agent shows or does that assume an Android phone (to address later, all agent changes):

* Settings › Wi-Fi › Pair a phone or iPad over Wi-Fi: once the agent has seen only iPads, the "install the app" QR code
  (an APK link) waits behind a "Pairing an Android phone?" button, and the dialog says "iPad".
* The agent offers APK updates for the phone app; the iPad avoids them by sending `X-PhoneBox-App: ipad-<version>`.
* Settings › General "install the phone app" and the USB / adb steps in `setup.sh` (use `--no-phone`).
* The settings on the Mac follow the device: once the agent has seen only the iPad app (Settings › Phones), its English
  texts say "iPad" for "phone" and "Mac" for "PC" / "computer", except where a text is about an Android-only feature
  (USB, adb, volume keys, kiosk, phone mic) or the phone and tablet screen sizes. Other languages keep their wording.
  On the iPad itself, in English, the panel says "Mac" for "PC" and "computer" when the agent runs on a Mac, and its
  Android-only hints (dictation, offline help) are worded for the iPad.
* "More rows on a tablet" (12 × 10 on the iPad) is not in release 0.9.29 yet; it needs the agent from source or the
  next release.
