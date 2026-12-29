#!/bin/sh
# Headless isolated project, no game/mod initialization or saves.
set -eu
project="$(CDPATH= cd -- "$(dirname -- "$0")/.." && pwd)"
game_root="$(CDPATH= cd -- "$project/.." && pwd)"
engine="$game_root/SlayTheSpire2.app/Contents/MacOS/Slay the Spire 2"
pack="$game_root/SlayTheSpire2.app/Contents/Resources/Slay the Spire 2.pck"
tmp="$(mktemp -d)"
trap 'rm -rf "$tmp"' EXIT
cat > "$tmp/project.godot" <<'PROJECT'
config_version=5
[application]
config/name="CjkPopupFontFix Isolated Font Test"
[rendering]
renderer/rendering_method="gl_compatibility"
PROJECT
cp "$project/tests/font_regression.gd" "$tmp/test.gd"
if [ "$#" -gt 0 ]; then
    cp "$1" "$tmp/han_probe.txt"
fi
(cd "$tmp" && zip -q test.zip project.godot test.gd && if [ -f han_probe.txt ]; then zip -q test.zip han_probe.txt; fi)
"$engine" --headless --main-pack "$tmp/test.zip" --script res://test.gd --log-file "$tmp/test.log" --quit-after 120 -- "$pack"
