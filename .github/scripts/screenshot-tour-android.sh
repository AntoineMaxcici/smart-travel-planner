#!/usr/bin/env bash
# Screenshot tour of the Android app on an emulator (run by .github/workflows/screenshots.yml from TravelPlanner/).
# Installs the Debug APK, turns on demo mode (a sample traveller signed in, sample trips, no API), visits every page
# by tapping what a user taps, and saves a phone screenshot of each: light theme, then dark when the build has the
# Appearance setting.
set -uo pipefail
PACKAGE=com.companyname.travelplanner.maui
OUT="$PWD/screenshots/android"
mkdir -p "$OUT"
APK=$(find TravelPlanner.Maui/bin -name "${PACKAGE}-Signed.apk" | head -n 1)
[ -n "$APK" ] || { echo "No signed APK was built."; exit 1; }
adb install -r "$APK"
# Demo mode in a Debug build: the flag file in the app's data folder.
adb shell run-as "$PACKAGE" mkdir -p files
adb shell run-as "$PACKAGE" touch files/triply-demo

dump() {
  for try in 1 2 3; do
    if adb shell uiautomator dump /sdcard/ui.xml > /dev/null 2>&1 && adb pull /sdcard/ui.xml "$OUT/ui.xml" > /dev/null 2>&1; then return 0; fi
    sleep 2
  done
  echo '<hierarchy/>' > "$OUT/ui.xml"
}

# Centre of the first element whose text or description matches the regex, or nothing.
where() {
  python3 - "$OUT/ui.xml" "$1" <<'PY'
import re, sys
nodes = re.findall(r'<node [^>]*>', open(sys.argv[1], encoding='utf-8').read())
for n in nodes:
    text = (re.search(r' text="([^"]*)"', n) or [None, ""])[1]
    desc = (re.search(r' content-desc="([^"]*)"', n) or [None, ""])[1]
    if re.fullmatch(sys.argv[2], text) or re.fullmatch(sys.argv[2], desc):
        x1, y1, x2, y2 = map(int, re.search(r'bounds="\[(\d+),(\d+)\]\[(\d+),(\d+)\]"', n).groups())
        if y2 > y1: print((x1 + x2) // 2, (y1 + y2) // 2); break
PY
}

# tap REGEX [DOWN]: finds it (scrolling down a little at a time, DOWN times at most, then back up) and taps it.
tap() {
  local down=${2:-5}
  for attempt in $(seq 1 $((down + 3))); do
    dump
    read -r X Y <<< "$(where "$1")"
    if [ -n "${X:-}" ]; then adb shell input tap "$X" "$Y"; sleep 3; return 0; fi
    if [ "$attempt" -le "$down" ]; then adb shell input swipe 540 1700 540 1000 300; else adb shell input swipe 540 900 540 1900 300; fi
    sleep 1
  done
  echo "  (not found: $1)"; return 1
}

waitfor() {
  for attempt in $(seq 1 "${2:-20}"); do dump; [ -n "$(where "$1")" ] && return 0; sleep 2; done
  echo "  (never showed: $1)"; return 1
}

top() { for i in 1 2 3; do adb shell input swipe 540 700 540 2000 200; done; sleep 1; }

shot() {
  sleep 2
  adb exec-out screencap -p > "$OUT/$1.png"
  # Smaller files when ImageMagick is there; the PNG otherwise.
  if command -v convert > /dev/null; then convert "$OUT/$1.png" -resize 50% -quality 80 "$OUT/$1.jpg" && rm "$OUT/$1.png"; fi
  echo "  saved $1"
}

back() { adb shell input keyevent KEYCODE_BACK; sleep 3; }

tour() {
  local theme=$1
  echo "Tour: $theme"
  waitfor 'Sign out' 40 || { shot "00-start-$theme"; return 1; }
  top; shot "01-my-trips-$theme"
  if tap 'Lisbon'; then
    waitfor 'your day-by-day plan' 10
    shot "02-trip-plan-$theme"
    top; tap 'Travel' && shot "03-trip-travel-$theme"
    top; tap 'Budget' && shot "04-trip-budget-$theme"
    top; tap 'Friends' && shot "05-trip-friends-$theme"
    top; tap 'Plan'
    top; if tap 'Edit trip'; then shot "06-edit-trip-$theme"; back; fi
    # Below the day's stops on a phone: a long way down.
    if tap 'Plan history.*|History' 16; then shot "07-plan-history-$theme"; back; fi
    back
  fi
  top; if tap 'New trip'; then shot "08-new-trip-$theme"; back; fi
  top; if tap 'Settings'; then shot "09-settings-$theme"; back; fi
  top
  if tap 'Sign out' && waitfor 'Forgot password\?' 15; then
    shot "10-sign-in-$theme"
    if tap 'Create account'; then shot "11-create-account-$theme"; tap 'Sign in'; fi
    if tap 'Forgot password\?'; then shot "12-forgot-password-$theme"; tap 'Back to sign in'; fi
    # Any email and password sign the demo traveller in again.
    dump
    python3 - "$OUT/ui.xml" > "$OUT/fields.txt" <<'PY'
import re, sys
for n in re.findall(r'<node [^>]*class="android.widget.EditText"[^>]*>', open(sys.argv[1], encoding='utf-8').read()):
    x1, y1, x2, y2 = map(int, re.search(r'bounds="\[(\d+),(\d+)\]\[(\d+),(\d+)\]"', n).groups())
    print((x1 + x2) // 2, (y1 + y2) // 2)
PY
    if [ "$(wc -l < "$OUT/fields.txt")" -ge 2 ]; then
      read -r X Y <<< "$(sed -n 1p "$OUT/fields.txt")"; adb shell input tap "$X" "$Y"; adb shell input text "demo@triply.example"
      read -r X Y <<< "$(sed -n 2p "$OUT/fields.txt")"; adb shell input tap "$X" "$Y"; adb shell input text "Demo-passw0rd"
      adb shell input keyevent KEYCODE_ENTER
      sleep 5
    fi
  fi
}

adb shell monkey -p "$PACKAGE" -c android.intent.category.LAUNCHER 1 > /dev/null
sleep 20
tour light
top
if tap 'Settings' && tap 'Dark'; then
  shot 09-settings-dark-chosen
  back
  tour dark
else
  echo "This build has no Appearance setting: light only."
fi
adb logcat -d > "$OUT/logcat.txt" 2>/dev/null || true
rm -f "$OUT/ui.xml" "$OUT/fields.txt"
echo "Screenshots: $(ls "$OUT"/*.jpg "$OUT"/*.png 2>/dev/null | wc -l)"
