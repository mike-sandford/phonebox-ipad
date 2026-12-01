#!/usr/bin/env bash
# Builds PhoneBoxCalendar.app (the agent's reader for this Mac's calendars) into the folder given, e.g. the agent's
# install folder. Skips the build when the sources have not changed, so macOS keeps the calendar permission it gave
# (a new ad-hoc signature counts as a new app). Needs the Xcode command line tools (swiftc).
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
dest="${1:?usage: build.sh <folder>}"
app="$dest/PhoneBoxCalendar.app"
hash="$(cat "$here/main.swift" "$here/Info.plist" | shasum -a 256 | cut -d' ' -f1)"
if [ -f "$app/Contents/Resources/source.sha256" ] && [ "$(cat "$app/Contents/Resources/source.sha256")" = "$hash" ]; then
  echo "PhoneBoxCalendar.app is up to date."
  exit 0
fi
command -v swiftc >/dev/null || { echo "swiftc not found: install the Xcode command line tools (xcode-select --install)"; exit 1; }
tmp="$(mktemp -d)"; trap 'rm -rf "$tmp"' EXIT
mkdir -p "$tmp/PhoneBoxCalendar.app/Contents/MacOS" "$tmp/PhoneBoxCalendar.app/Contents/Resources"
swiftc -swift-version 5 -O -target "$(uname -m)-apple-macos13.0" -o "$tmp/PhoneBoxCalendar.app/Contents/MacOS/PhoneBoxCalendar" "$here/main.swift"
cp "$here/Info.plist" "$tmp/PhoneBoxCalendar.app/Contents/Info.plist"
echo "$hash" > "$tmp/PhoneBoxCalendar.app/Contents/Resources/source.sha256"
codesign --force --sign - "$tmp/PhoneBoxCalendar.app" >/dev/null
rm -rf "$app"
mkdir -p "$dest"
mv "$tmp/PhoneBoxCalendar.app" "$app"
/System/Library/Frameworks/CoreServices.framework/Frameworks/LaunchServices.framework/Support/lsregister -f "$app" >/dev/null 2>&1 || true
echo "Built $app"
echo "New build: macOS asks again for calendar access (Settings › General › Calendars › Allow access)."
