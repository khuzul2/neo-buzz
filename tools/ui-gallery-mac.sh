#!/bin/bash
# Fork (docs/specs/ui-gallery.md): the real NeoBuzz Live.app on a Mac's screen, to check the headless gallery against: the
# screen with the app open on the demo song (its window and the macOS menu bar), then each menu of the menu bar opened
# through System Events, where the Mac allows it (Accessibility; a runner may not), Preferences as it opens and a second
# later, and the menu bar while Preferences is the key window. Fork Mac's gallery job runs it.
#
#   tools/ui-gallery-mac.sh <NeoBuzz Live.app> <song> <output folder>
set -uo pipefail
app="$1"
song="$2"
out="$3"
mkdir -p "$out"
settings="$(mktemp -d)"
exe="$app/Contents/MacOS/$(/usr/libexec/PlistBuddy -c 'Print :CFBundleExecutable' "$app/Contents/Info.plist")"

system_profiler SPDisplaysDataType 2>/dev/null | grep -iE "resolution|retina" > "$out/screen.txt" || true
echo "screen: $(tr -s ' ' < "$out/screen.txt" | tr '\n' ' ')"

"$exe" "$song" --settings "$settings" > "$out/app.log" 2>&1 &
pid=$!
# Started once the engine has opened the song (the log says so), or after 60 s.
for i in $(seq 1 60); do
  grep -q "Night Drive" "$out/app.log" 2>/dev/null && break
  kill -0 "$pid" 2>/dev/null || break
  sleep 1
done
sleep 8
dismiss_alerts

front="tell application \"System Events\" to set frontmost of (first process whose unix id is $pid) to true"
osascript -e "$front" > /dev/null 2> "$out/osascript.txt" || echo "frontmost: $(cat "$out/osascript.txt")"
sleep 2

# macOS asks "Allow ... to find devices on local networks?" when the app starts (the Link helper looks for peers) and the dialog covers the
# window in every shot: it is answered Don't Allow through System Events, where the runner lets it (best effort, a few tries).
dismiss_alerts() {
  for proc in UserNotificationCenter "Notification Center"; do
    for i in 1 2 3; do
      osascript -e "tell application \"System Events\" to tell process \"$proc\" to click button \"Don't Allow\" of window 1" > /dev/null 2>&1 && echo "dismissed the network question ($proc)" && return 0
      sleep 1
    done
  done
  return 0
}

shot() {
  if screencapture -x "$out/$1.png"; then echo "captured $1"; else echo "screencapture failed: $1"; fi
}

shot mac-real-010-screen

n=100
for menu in App File Edit Transport View Window Help; do
  if [ "$menu" = App ]; then item="menu bar item 2 of menu bar 1"; else item="menu bar item \"$menu\" of menu bar 1"; fi
  if osascript -e "tell application \"System Events\" to tell (first process whose unix id is $pid) to click $item" > /dev/null 2> "$out/osascript.txt"; then
    sleep 1
    shot "mac-real-$n-menu-$(echo "$menu" | tr '[:upper:]' '[:lower:]')"
    osascript -e 'tell application "System Events" to key code 53' > /dev/null 2>&1 || true
    sleep 1
  else
    echo "menus not opened ($menu): $(tr '\n' ' ' < "$out/osascript.txt")"
    break
  fi
  n=$((n + 1))
done

# A few more by the keyboard, as a user would: Preferences (Command+,), the Session View (Ctrl+Tab), the Clip View (F2).
keys() { osascript -e "tell application \"System Events\" to tell (first process whose unix id is $pid) to $1" > /dev/null 2> "$out/osascript.txt" || echo "keys ($1): $(tr '\n' ' ' < "$out/osascript.txt")"; }
menu() {
  if osascript -e "tell application \"System Events\" to tell (first process whose unix id is $pid) to click $1" > /dev/null 2> "$out/osascript.txt"; then
    sleep 1
    shot "$2"
    osascript -e 'tell application "System Events" to key code 53' > /dev/null 2>&1 || true
    sleep 1
  else
    echo "menu not opened ($2): $(tr '\n' ' ' < "$out/osascript.txt")"
  fi
}
osascript -e "$front" > /dev/null 2>&1 || true
# Preferences as it opens and a second after (ui-gallery.md: it was still blank 2 s after Command+,), then the menu bar
# while it is the key window: the app's menus stay (they showed the app menu alone).
keys 'keystroke "," using command down'
sleep 0.3
shot mac-real-200-preferences-0s
sleep 0.7
shot mac-real-201-preferences-1s
menu 'menu bar item "File" of menu bar 1' mac-real-202-preferences-key-menu-file
menu 'menu bar item 2 of menu bar 1' mac-real-203-preferences-key-menu-app
menu 'menu bar item "View" of menu bar 1' mac-real-204-preferences-key-menu-view
keys 'key code 53'
sleep 1
osascript -e "$front" > /dev/null 2>&1 || true
# The Session View through the View menu (Ctrl+Tab goes to the system's key handling when a System Events keystroke sends it, and the shot
# named "session" showed the Machines View); Command+2 is the menu item's own key if System Events can't click the menu.
view() {
  if ! osascript -e "tell application \"System Events\" to tell (first process whose unix id is $pid) to click menu item \"$1\" of menu \"View\" of menu bar item \"View\" of menu bar 1" > /dev/null 2> "$out/osascript.txt"; then
    echo "View menu ($1): $(tr '\n' ' ' < "$out/osascript.txt"); the key instead"
    keys "keystroke \"$2\" using command down"
  fi
}
view Session 2
sleep 2
shot mac-real-210-session
keys 'key code 120'
sleep 2
shot mac-real-220-pattern

# UX50 (coverage): the main views as a person sees them on a 1440 pt wide window, in the dark theme and then in the light one:
# the Session, a context menu (a Control-click, which macOS makes a right click, on a Session slot), the Arrangement, the Machines View
# and a dialog (Help ▸ Keyboard Shortcuts). Where the Mac won't let System Events resize the window or click, the shot is taken of the
# window as it is and the log says so; nothing here stops the run.
coverage() {
  local label="$1" base="$2"
  osascript -e "$front" > /dev/null 2>&1 || true
  dismiss_alerts
  # The window to 1440 × 900 pt below the menu bar (a screen smaller than that holds it to what fits).
  if ! osascript -e "tell application \"System Events\" to tell (first process whose unix id is $pid) to tell window 1 to set position to {0, 25}" -e "tell application \"System Events\" to tell (first process whose unix id is $pid) to tell window 1 to set size to {1440, 900}" > /dev/null 2> "$out/osascript.txt"; then
    echo "window size ($label): $(tr '\n' ' ' < "$out/osascript.txt")"
  fi
  sleep 2
  osascript -e "tell application \"System Events\" to tell (first process whose unix id is $pid) to get (position of window 1) & (size of window 1)" > "$out/window-$label.txt" 2>&1 || true
  echo "window ($label): $(cat "$out/window-$label.txt")"
  view Session 2
  sleep 2
  shot "mac-real-$base-session-1440-$label"
  # A context menu: Control-click on a slot of the grid (about a third across, a third down).
  local box x y w h
  box=$(tr -d ' ' < "$out/window-$label.txt")
  x=$(echo "$box" | cut -d, -f1); y=$(echo "$box" | cut -d, -f2)
  w=$(echo "$box" | cut -d, -f3); h=$(echo "$box" | cut -d, -f4)
  if [[ "$x" =~ ^-?[0-9]+$ && "$w" =~ ^[0-9]+$ && "$h" =~ ^[0-9]+$ ]]; then
    local cx=$((x + w * 35 / 100)) cy=$((y + h * 38 / 100))
    if osascript -e 'tell application "System Events" to key down control' -e "tell application \"System Events\" to click at {$cx, $cy}" -e 'tell application "System Events" to key up control' > /dev/null 2> "$out/osascript.txt"; then
      sleep 1
      shot "mac-real-$((base + 1))-session-context-menu-$label"
    else
      echo "context menu ($label): $(tr '\n' ' ' < "$out/osascript.txt")"
    fi
    osascript -e 'tell application "System Events" to key up control' > /dev/null 2>&1 || true
    osascript -e 'tell application "System Events" to key code 53' > /dev/null 2>&1 || true
    sleep 1
  else
    echo "context menu ($label): no window box ($box)"
  fi
  view Arrangement 3
  sleep 2
  shot "mac-real-$((base + 2))-arrangement-1440-$label"
  view Machines 1
  sleep 2
  shot "mac-real-$((base + 3))-machines-1440-$label"
  # A dialog: Help ▸ Keyboard Shortcuts (a window of its own, over the main window).
  if osascript -e "tell application \"System Events\" to tell (first process whose unix id is $pid) to click (first menu item of menu \"Help\" of menu bar item \"Help\" of menu bar 1 whose name contains \"Shortcuts\")" > /dev/null 2> "$out/osascript.txt"; then
    sleep 2
    shot "mac-real-$((base + 4))-dialog-shortcuts-$label"
    osascript -e 'tell application "System Events" to key code 53' > /dev/null 2>&1 || true
    sleep 1
  else
    echo "dialog ($label): $(tr '\n' ' ' < "$out/osascript.txt")"
  fi
}
coverage dark 230

# The same in the Light theme: a second run of the app whose settings say Light (the registry file the app reads, written before it starts).
kill "$pid" 2>/dev/null || true
sleep 2
kill -9 "$pid" 2>/dev/null || true
settings_light="$(mktemp -d)"
cat > "$settings_light/registry.json" <<'JSON'
{
  "BuzzGUI\\AppearanceSettings": {
    "Theme": "Light"
  }
}
JSON
"$exe" "$song" --settings "$settings_light" > "$out/app-light.log" 2>&1 &
pid=$!
for i in $(seq 1 60); do
  grep -q "Night Drive" "$out/app-light.log" 2>/dev/null && break
  kill -0 "$pid" 2>/dev/null || break
  sleep 1
done
sleep 8
dismiss_alerts
front="tell application \"System Events\" to set frontmost of (first process whose unix id is $pid) to true"
osascript -e "$front" > /dev/null 2>&1 || true
sleep 2
shot mac-real-300-light-start
coverage light 310

kill "$pid" 2>/dev/null || true
sleep 2
kill -9 "$pid" 2>/dev/null || true
ls -la "$out"
