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
  # uiautomator sometimes has no window yet ("null root node") just after a launch; retry, and leave an empty
  # tree rather than failing, so the caller's own wait loop decides.
  for try in 1 2 3; do
    if adb shell uiautomator dump /sdcard/ui.xml > /dev/null 2>&1 && adb pull /sdcard/ui.xml "$OUT/$1.xml" > /dev/null 2>&1; then
      # A slow boot can leave the system launcher dialog above our app. Only
      # close the frozen Pixel Launcher in this disposable emulator. Never dismiss a Triply crash or ANR.
      if grep -qF "Pixel Launcher isn't responding" "$OUT/$1.xml" &&
         coords=$(python3 - "$OUT/$1.xml" <<'PY'
import re, sys, xml.etree.ElementTree as ET
nodes = list(ET.parse(sys.argv[1]).iter("node"))
if not any(n.get("package") == "android" and n.get("text") == "Pixel Launcher isn't responding" for n in nodes):
    sys.exit(1)
for n in nodes:
    if n.get("package") == "android" and n.get("text") == "Close app" and n.get("clickable") == "true":
        box = re.fullmatch(r"\[(\d+),(\d+)\]\[(\d+),(\d+)\]", n.get("bounds", ""))
        if box:
            x, y, right, bottom = map(int, box.groups())
            print((x + right) // 2, (y + bottom) // 2)
            sys.exit(0)
sys.exit(1)
PY
         ); then
        echo "Closing unresponsive Pixel Launcher"
        read -r x y <<< "$coords"
        adb shell input tap "$x" "$y"
        sleep 2
        continue
      fi
      return 0
    fi
    sleep 2
  done
  echo '<hierarchy/>' > "$OUT/$1.xml"
}

shot() { adb exec-out screencap -p > "$OUT/$1.png"; }

running() { [ -n "$(adb shell pidof "$PACKAGE" | tr -d '\r')" ]; }

screen_texts() {  # print what the screen shows, for the log when something goes wrong
  echo "Screen texts:"; grep -o 'text="[^"]\+"' "$OUT/$1.xml" | sort -u | head -40 || true
}

fields() { grep -o 'class="android.widget.EditText"' "$OUT/$1.xml" | wc -l; }

adb logcat -c
adb shell monkey -p "$PACKAGE" -c android.intent.category.LAUNCHER 1 > /dev/null
# The first start of a Debug .NET app on an emulator is slow; wait until the app's own screen is showing.
for attempt in $(seq 1 40); do
  sleep 3
  running || { echo "The app stopped during startup."; exit 1; }
  dump 1-start
  if grep -q "package=\"$PACKAGE\"" "$OUT/1-start.xml" && grep -q 'text="[^"]' "$OUT/1-start.xml"; then break; fi
  [ "$attempt" = 40 ] && { shot 1-start; screen_texts 1-start; echo "The app's first page never appeared."; exit 1; }
done
sleep 3
shot 1-sign-in-phone
dump 1-sign-in
# On a phone the form is below the big heading: scroll until both fields are on screen.
for attempt in $(seq 1 6); do
  [ "$(fields 1-sign-in)" -ge 2 ] && break
  adb shell input swipe 540 1800 540 900 400
  sleep 1
  dump 1-sign-in
done
[ "$(fields 1-sign-in)" -ge 2 ] || { screen_texts 1-sign-in; echo "The sign-in fields never appeared."; exit 1; }
shot 2-sign-in-form-phone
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
# The password field's Go key signs in (ReturnCommand), like a user pressing Enter.
adb shell input keyevent KEYCODE_ENTER

for attempt in $(seq 1 30); do
  sleep 3
  running || { echo "The app stopped after Sign in."; exit 1; }
  dump 3-after-sign-in
  if grep -q 'Invalid email or password' "$OUT/3-after-sign-in.xml"; then
    echo "The deployed API answered the sign-in: Invalid email or password."
    break
  fi
  if grep -qi 'Cannot reach Triply' "$OUT/3-after-sign-in.xml"; then
    shot 3-after-sign-in; screen_texts 3-after-sign-in; echo "The app could not reach the deployed API."; exit 1
  fi
  [ "$attempt" = 30 ] && { shot 3-after-sign-in; screen_texts 3-after-sign-in; echo "No answer from the deployed API."; exit 1; }
done
# Not Back to hide the keyboard: on the first page Back closes the app.
shot 3-after-sign-in-phone

# Tablet size: 1280 x 800 dp, wide enough for the two-column layout.
adb shell wm size 2560x1600
adb shell wm density 320
sleep 6
running || { echo "The app stopped after the screen size changed."; exit 1; }
shot 4-sign-in-tablet
dump 4-sign-in-tablet
grep -q "package=\"$PACKAGE\"" "$OUT/4-sign-in-tablet.xml" || { screen_texts 4-sign-in-tablet; echo "The app is not on screen at tablet size."; exit 1; }
echo "The app still shows at tablet size."
adb shell wm size reset
adb shell wm density reset
echo "Android smoke test passed."
