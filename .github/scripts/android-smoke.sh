#!/usr/bin/env bash
# Android emulator smoke test for the MAUI app (run by .github/workflows/pr-checks.yml from TravelPlanner/).
# 1. Installs and starts the APK and checks it keeps running (no crash at startup).
# 2. Signs in with an address that has no account: the deployed API must answer "Invalid email or password.",
#    which shows the Android build reaches the API over HTTPS. Nothing is created on the server.
# 3. Saves phone (one column) and tablet (two columns) screenshots of the sign-in page.
set -euo pipefail
PACKAGE=com.companyname.travelplanner.maui
OUT="$PWD/android-smoke"
mkdir -p "$OUT"
APK=$(find TravelPlanner.Maui/bin -name "${PACKAGE}-Signed.apk" | head -n 1)
[ -n "$APK" ] || { echo "No signed APK was built."; exit 1; }
echo "Installing $APK"
adb install -r "$APK"

finish() {
  adb logcat -d > "$OUT/logcat.txt" 2>/dev/null || true
}
trap finish EXIT

dump() {  # dump NAME: the screen's UI tree, for finding fields and checking text
  adb shell uiautomator dump /sdcard/ui.xml > /dev/null
  adb pull /sdcard/ui.xml "$OUT/$1.xml" > /dev/null
}

shot() { adb exec-out screencap -p > "$OUT/$1.png"; }

running() { [ -n "$(adb shell pidof "$PACKAGE" | tr -d '\r')" ]; }

adb logcat -c
adb shell monkey -p "$PACKAGE" -c android.intent.category.LAUNCHER 1 > /dev/null
# The first start of a Debug .NET app on an emulator is slow; wait for the sign-in button.
for attempt in $(seq 1 40); do
  sleep 3
  running || { echo "The app stopped during startup."; exit 1; }
  dump 1-sign-in
  if grep -q 'text="Sign in"' "$OUT/1-sign-in.xml"; then break; fi
  [ "$attempt" = 40 ] && { shot 1-sign-in; echo "The sign-in page never appeared."; exit 1; }
done
shot 1-sign-in-phone
echo "Sign-in page is showing."

# Centre of the n-th element matching a Python regex on its XML attributes.
centre() {
  python3 - "$OUT/$1.xml" "$2" "${3:-0}" <<'PY'
import re, sys
nodes = re.findall(r'<node [^>]*>', open(sys.argv[1], encoding='utf-8').read())
hits = [n for n in nodes if re.search(sys.argv[2], n)]
x1, y1, x2, y2 = map(int, re.search(r'bounds="\[(\d+),(\d+)\]\[(\d+),(\d+)\]"', hits[int(sys.argv[3])]).groups())
print((x1 + x2) // 2, (y1 + y2) // 2)
PY
}

read -r X Y <<< "$(centre 1-sign-in 'class="android.widget.EditText"' 0)"
adb shell input tap "$X" "$Y"
adb shell input text "ci-smoke-no-account@example.com"
read -r X Y <<< "$(centre 1-sign-in 'class="android.widget.EditText"' 1)"
adb shell input tap "$X" "$Y"
adb shell input text "NotARealPassw0rd"
adb shell input keyevent KEYCODE_BACK  # hide the keyboard
sleep 1
dump 2-filled
read -r X Y <<< "$(centre 2-filled 'text="Sign in"' 0)"
adb shell input tap "$X" "$Y"

for attempt in $(seq 1 30); do
  sleep 3
  running || { echo "The app stopped after Sign in."; exit 1; }
  dump 3-after-sign-in
  if grep -q 'Invalid email or password' "$OUT/3-after-sign-in.xml"; then
    echo "The deployed API answered the sign-in: Invalid email or password."
    break
  fi
  if grep -qi 'Cannot reach TravelPlanner' "$OUT/3-after-sign-in.xml"; then
    shot 3-after-sign-in; echo "The app could not reach the deployed API."; exit 1
  fi
  [ "$attempt" = 30 ] && { shot 3-after-sign-in; echo "No answer from the deployed API."; exit 1; }
done
shot 3-after-sign-in-phone

# Tablet size: 1280 x 800 dp, wide enough for the two-column layout.
adb shell wm size 2560x1600
adb shell wm density 320
sleep 6
running || { echo "The app stopped after the screen size changed."; exit 1; }
shot 4-sign-in-tablet
adb shell wm size reset
adb shell wm density reset
echo "Android smoke test passed."
