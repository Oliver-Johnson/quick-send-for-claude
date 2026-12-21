#!/usr/bin/env bash
# Installs Quick Send for you alone (no sudo). Run it from the folder that
# build.sh made, or from an extracted release download.
#
#   the program    ~/.local/share/claude-quick-send/
#   the command    ~/.local/bin/claude-quick-send
#   the launcher   ~/.local/share/applications/claude-quick-send.desktop
#   the icon       ~/.local/share/icons/hicolor/scalable/apps/claude-quick-send.svg
#
# On GNOME (and Ubuntu, Budgie, Pantheon) it also adds the keyboard shortcut
# Ctrl+Alt+Q to GNOME's custom shortcuts. Elsewhere, see the README.
#
#   ./install.sh                 install, or update an earlier install
#   ./install.sh --no-shortcut   install without adding the shortcut
#   ./install.sh --uninstall     remove all of the above (your settings and
#                                logs in ~/.config/ClaudeQuickSend stay)
set -euo pipefail

id=claude-quick-send
here="$(cd "$(dirname "$0")" && pwd)"
data="${XDG_DATA_HOME:-$HOME/.local/share}"
config="${XDG_CONFIG_HOME:-$HOME/.config}"
app="$data/$id"
bin="$HOME/.local/bin"
launcher="$data/applications/$id.desktop"
icon="$data/icons/hicolor/scalable/apps/$id.svg"
autostart="$config/autostart/$id.desktop"
schema=org.gnome.settings-daemon.plugins.media-keys
keypath="/org/gnome/settings-daemon/plugins/media-keys/custom-keybindings/$id/"

shortcut=yes
uninstall=no
for arg in "$@"; do
    case "$arg" in
        --no-shortcut) shortcut=no ;;
        --uninstall) uninstall=yes ;;
        -h | --help) sed -n '2,19p' "$0"; exit 0 ;;
        *) echo "Unknown option: $arg (try --help)" >&2; exit 2 ;;
    esac
done

# Asks a running copy to exit, so its files can be replaced or removed.
quit_running() {
    if [ -x "$app/$id" ]; then "$app/$id" --quit > /dev/null 2>&1 || true; fi
}

has_gnome_shortcuts() {
    command -v gsettings > /dev/null && gsettings get "$schema" custom-keybindings > /dev/null 2>&1
}

refresh_menus() {
    command -v update-desktop-database > /dev/null && update-desktop-database -q "$data/applications" 2> /dev/null || true
    command -v gtk-update-icon-cache > /dev/null && gtk-update-icon-cache -q -t "$data/icons/hicolor" 2> /dev/null || true
}

if [ "$uninstall" = yes ]; then
    quit_running
    if has_gnome_shortcuts; then
        list="$(gsettings get "$schema" custom-keybindings)"
        if printf '%s' "$list" | grep -qF "'$keypath'"; then
            new="$(printf '%s' "$list" | sed "s#, '$keypath'##; s#'$keypath', ##; s#'$keypath'##")"
            [ "$new" = "[]" ] && new="@as []"
            gsettings set "$schema" custom-keybindings "$new"
            gsettings reset-recursively "$schema.custom-keybinding:$keypath" 2> /dev/null || true
            echo "Removed the $id keyboard shortcut from GNOME."
        fi
    fi
    rm -rf "$app"
    rm -f "$bin/$id" "$launcher" "$icon" "$autostart"
    refresh_menus
    echo "Quick Send is uninstalled. Your settings and logs are still in $config/ClaudeQuickSend."
    exit 0
fi

if [ ! -f "$here/$id" ]; then
    echo "There's no built program next to this script." >&2
    echo "Run ./build.sh first, then dist/linux-<arch>/install.sh." >&2
    exit 1
fi

if [ "$here" = "$app" ]; then
    echo "Quick Send is already installed here. To update it, run install.sh from a new build or download." >&2
    exit 1
fi

quit_running
mkdir -p "$app" "$bin" "$(dirname "$launcher")" "$(dirname "$icon")"
# Remove before copying: a copy that's still running (busy with an
# instruction, say) keeps its files, and the new ones take their place.
rm -f "$app/$id" "$app"/*.so
cp "$here/$id" "$app/"
cp "$here"/*.so "$app/"
cp "$here/install.sh" "$app/"
chmod +x "$app/$id" "$app/install.sh"
ln -sf "$app/$id" "$bin/$id"
if [ -f "$here/$id.svg" ]; then cp "$here/$id.svg" "$icon"; fi

# A path in a desktop entry's Exec line, quoted if it has spaces.
exec_path="$app/$id"
case "$exec_path" in
    *[[:space:]]*) exec_path="\"$exec_path\"" ;;
esac

cat > "$launcher" << EOF
[Desktop Entry]
Type=Application
Name=Quick Send for Claude
GenericName=Instruction box for Claude Code
Comment=Send instructions to Claude Code from a small floating box
Exec=$exec_path
Icon=$id
Terminal=false
Categories=Utility;Development;
Keywords=Claude;Claude Code;LaTeX;
StartupNotify=false
Actions=newbox;reply;history;logs;allowed;quit;

[Desktop Action newbox]
Name=Open another box
Exec=$exec_path --new-box

[Desktop Action reply]
Name=Show last reply
Exec=$exec_path --reply

[Desktop Action history]
Name=History
Exec=$exec_path --history

[Desktop Action logs]
Name=Open logs folder
Exec=$exec_path --logs

[Desktop Action allowed]
Name=Allowed tools
Exec=$exec_path --allowed-tools

[Desktop Action quit]
Name=Exit
Exec=$exec_path --quit
EOF

# An earlier "Start at login" points at the program in the same place, so it
# keeps working; nothing to update there.
refresh_menus

echo "Installed Quick Send in $app"
echo

if [ "$shortcut" = yes ] && has_gnome_shortcuts; then
    "$app/$id" --setup-shortcut || true
    echo
elif [ "${XDG_SESSION_TYPE:-}" = wayland ] || [ -n "${WAYLAND_DISPLAY:-}" ]; then
    echo "This desktop uses Wayland, which doesn't let apps listen for a shortcut themselves."
    echo "Add one in your desktop's keyboard settings that runs:"
    echo "    $app/$id --toggle"
    echo
else
    echo "Press Ctrl+Alt+Q to open the box once Quick Send is running."
    echo
fi

case ":$PATH:" in
    *":$bin:"*) ;;
    *) echo "Note: $bin isn't on your PATH, so type the full path to run $id from a terminal."; echo ;;
esac

echo "Start it from your applications menu (Quick Send for Claude), or run: $id"
echo "To start it at login, tick Start at login in its tray menu."
