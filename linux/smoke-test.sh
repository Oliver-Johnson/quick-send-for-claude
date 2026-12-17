#!/usr/bin/env bash
# Runs a built copy of Quick Send on a virtual X11 display and checks that the
# Linux-only parts work: it starts, a second copy's --toggle and the
# Ctrl+Alt+Q shortcut open and hide the box, an instruction typed into the box
# runs (with a stand-in for claude) and its reply bubble appears, the settings
# folder is private, and --quit exits. GitHub runs it on every push.
#
# Needs Xvfb, xdotool, xdpyinfo, openbox and dbus. On Ubuntu or Debian:
#   sudo apt install xvfb xdotool x11-utils openbox dbus libsm6 libice6
#
# Usage: ./smoke-test.sh dist/linux-x64/claude-quick-send
set -uo pipefail

app="$(realpath "${1:?Usage: $0 path/to/claude-quick-send}")"
work="$(mktemp -d)"
failures=0
pids=()

cleanup() {
    for pid in "${pids[@]}"; do kill "$pid" 2> /dev/null || true; done
    rm -rf "$work"
}
trap cleanup EXIT

pass() { echo "PASS  $1"; }
fail() { echo "FAIL  $1"; failures=$((failures + 1)); }

# Runs the command every 0.2 s until it succeeds; false after $1 seconds.
wait_until() {
    local seconds=$1
    shift
    for ((i = 0; i < seconds * 5; i++)); do
        if "$@" > /dev/null 2>&1; then return 0; fi
        sleep 0.2
    done
    return 1
}

box_visible() { xdotool search --onlyvisible --name '^Quick Send$'; }
box_hidden() { ! box_visible; }
bubble_visible() { xdotool search --onlyvisible --name "^Claude.s reply$"; }

# A private home for the test copy: its settings, its socket, a document
# folder, and a stand-in for claude that records how it was run.
export QUICK_SEND_DATA_DIR="$work/data"
export XDG_RUNTIME_DIR="$work/run"
export QS_TEST="$work"
mkdir -p "$work/doc" "$work/run"
chmod 700 "$work/run"
mkdir -p "$QUICK_SEND_DATA_DIR"
printf 'place=1,1\nfolder=%s\n' "$work/doc" > "$QUICK_SEND_DATA_DIR/state.txt"
cat > "$work/claude" << 'EOF'
#!/usr/bin/env bash
printf '%s\n' "$*" > "$QS_TEST/args"
cat > "$QS_TEST/stdin"
echo '{"type":"result","subtype":"success","is_error":false,"result":"<response format=\"brief\" status=\"done\"><headline>Smoke test done.</headline></response>","num_turns":1,"session_id":"smoke"}'
EOF
chmod +x "$work/claude"
export QUICK_SEND_CLAUDE="$work/claude"

# A virtual X server with a window manager, as on a real X11 desktop.
export DISPLAY=:99
Xvfb :99 -screen 0 1600x1000x24 -nolisten tcp > "$work/xvfb.log" 2>&1 &
pids+=($!)
if ! wait_until 10 xdpyinfo; then
    echo "Xvfb didn't start:"
    cat "$work/xvfb.log"
    exit 1
fi
openbox > "$work/openbox.log" 2>&1 &
pids+=($!)
sleep 1

# Start quietly, as at login, inside its own D-Bus session (for the tray).
dbus-run-session -- "$app" --startup > "$work/app.log" 2>&1 &
app_pid=$!
pids+=($app_pid)

if wait_until 30 test -S "$XDG_RUNTIME_DIR/claude-quick-send.sock"; then pass "starts and listens for commands"; else fail "starts and listens for commands"; fi
if box_hidden; then pass "a quiet start leaves the box closed"; else fail "a quiet start leaves the box closed"; fi

mode="$(stat -c %a "$QUICK_SEND_DATA_DIR")"
if [ "$mode" = 700 ]; then pass "the settings folder is private (700)"; else fail "the settings folder is private (it's $mode)"; fi

"$app" --toggle
if wait_until 10 box_visible; then pass "--toggle opens the box"; else fail "--toggle opens the box"; fi
sleep 1
"$app" --toggle
if wait_until 10 box_hidden; then pass "--toggle again hides it (so it had the keyboard)"; else fail "--toggle again hides it (so it had the keyboard)"; fi

sleep 1
xdotool key ctrl+alt+q
if wait_until 10 box_visible; then pass "Ctrl+Alt+Q opens the box"; else fail "Ctrl+Alt+Q opens the box"; fi

sleep 1
xdotool type --delay 30 'tighten the abstract'
xdotool key Return
if wait_until 10 box_hidden; then pass "Enter sends and hides the box"; else fail "Enter sends and hides the box"; fi
if wait_until 20 test -s "$work/stdin" && [ "$(cat "$work/stdin")" = 'tighten the abstract' ]; then
    pass "claude got the instruction on stdin"
else
    fail "claude got the instruction on stdin (got: $(cat "$work/stdin" 2> /dev/null))"
fi
if grep -q -- '-p --continue --permission-mode acceptEdits' "$work/args" 2> /dev/null; then
    pass "claude ran with -p --continue and acceptEdits"
else
    fail "claude ran with -p --continue and acceptEdits (args: $(cat "$work/args" 2> /dev/null))"
fi
if wait_until 20 bubble_visible; then pass "the reply bubble appears"; else fail "the reply bubble appears"; fi
if ls "$QUICK_SEND_DATA_DIR"/logs/*.log > /dev/null 2>&1 && grep -q 'Smoke test done' "$QUICK_SEND_DATA_DIR"/logs/*.log; then
    pass "the run's log was written"
else
    fail "the run's log was written"
fi

"$app" --quit
if wait_until 10 bash -c "! kill -0 $app_pid"; then pass "--quit exits"; else fail "--quit exits"; fi

if [ -s "$QUICK_SEND_DATA_DIR/errors.log" ]; then
    fail "nothing in errors.log:"
    cat "$QUICK_SEND_DATA_DIR/errors.log"
else
    pass "nothing in errors.log"
fi

if [ "$failures" -gt 0 ]; then
    echo
    echo "--- the app's output"
    cat "$work/app.log"
    echo "$failures FAILED"
    exit 1
fi
echo "ALL PASSED"
