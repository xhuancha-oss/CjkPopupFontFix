#!/bin/sh
# Execute the actual production DLL inside game-supplied Godot/.NET, using
# a tiny isolated scene and mounted read-only game PCK, never the game scene.
# macOS ARM64; requires the existing .NET 9 SDK, Python, zip and local RitsuLib.
set -eu
project="$(CDPATH= cd -- "$(dirname -- "$0")/.." && pwd)"
game_root="$(CDPATH= cd -- "$project/.." && pwd)"
game="$game_root/SlayTheSpire2.app/Contents"
engine_data="$game/Resources/data_sts2_macos_arm64"
mod="${1:-$project/bin/Release/net9.0/CjkPopupFontFix.dll}"
ritsu="${2:-$HOME/Library/Application Support/Steam/steamapps/workshop/content/2868840/3747602295}"
test -f "$mod"
test -f "$ritsu/shared/STS2-RitsuLib.Ui.dll"
tmp="$(mktemp -d)"
trap 'rm -rf "$tmp"' EXIT
app="$tmp/Probe.app/Contents"
data="$app/Resources/data_CjkLiveProbe_macos_arm64"
mkdir -p "$app/MacOS" "$data" "$tmp/project"
cp -c "$game/MacOS/Slay the Spire 2" "$app/MacOS/Slay the Spire 2" ||
    cp "$game/MacOS/Slay the Spire 2" "$app/MacOS/Slay the Spire 2"
cp "$game/Info.plist" "$app/Info.plist"
ln -s "$game/Frameworks" "$app/Frameworks"
# Read-only references to the shipped .NET runtime; no game files modified.
for f in "$engine_data/"*; do ln -s "$f" "$data/${f##*/}"; done
cp "$engine_data/sts2.runtimeconfig.json" "$data/CjkLiveProbe.runtimeconfig.json"
python3 - "$engine_data/sts2.deps.json" "$data/CjkLiveProbe.deps.json" <<'PY'
import json,sys
with open(sys.argv[1]) as f: d=json.load(f)
for target in d["targets"].values():
    game_key=next((key for key in target if key.startswith("sts2/")),None)
    if game_key is not None:
        target["CjkLiveProbe/1.0.0"]={"dependencies":{"sts2":game_key.split("/",1)[1]},"runtime":{"CjkLiveProbe.dll":{}}}
d["libraries"]["CjkLiveProbe/1.0.0"]={"type":"project","serviceable":False,"sha512":""}
with open(sys.argv[2],"w") as f: json.dump(d,f)
PY
cp "$project/tests/managed-runtime/"* "$tmp/project/"
sdk_line=$(dotnet --list-sdks | awk '$1 ~ /^9\./ {last=$0} END {print last}')
sdk_ver=$(printf '%s\n' "$sdk_line" | awk '{print $1}')
sdk_dir=$(printf '%s\n' "$sdk_line" | sed -E 's/^[^ ]+ \[(.*)\]$/\1/')
ref_dir=$(find "$(dirname "$sdk_dir")/packs/Microsoft.NETCore.App.Ref" -type d -path '*/9.0.*/ref/net9.0' | sort | tail -1)
(
    cd "$tmp/project"
    {
        printf '%s\n' '-nologo' '-target:library' '-nowarn:1701' '-out:CjkLiveProbe.dll'
        printf '%s\n' "-r:\"$data/GodotSharp.dll\""
        for dll in "$ref_dir/"*.dll; do printf '%s\n' "-r:\"$dll\""; done
        printf '%s\n' Probe.cs
    } > build.rsp
    dotnet "$sdk_dir/$sdk_ver/Roslyn/bincore/csc.dll" @build.rsp
    cp CjkLiveProbe.dll "$data/"
    zip -q "$tmp/probe.zip" project.godot test.tscn Probe.cs NativeProbe.gd
)
# Exit code alone is insufficient: the explicit completion line is mandatory.
for scenario in with-ritsu-clean with-ritsu-poison without-ritsu; do
    rpath="$ritsu"; mode=clean; expected=18
    if [ "$scenario" = with-ritsu-poison ]; then mode=poison; fi
    if [ "$scenario" = without-ritsu ]; then rpath=-; expected=16; fi
    echo "SCENARIO=$scenario"
    "$app/MacOS/Slay the Spire 2" --headless --main-pack "$tmp/probe.zip" \
        --log-file "$tmp/$scenario.log" --quit-after 300 -- \
        "$game/Resources/Slay the Spire 2.pck" "$mod" "$rpath" "$mode" > "$tmp/$scenario.stdout" 2>&1 || { cat "$tmp/$scenario.stdout"; exit 1; }
    cat "$tmp/$scenario.stdout"
    grep -q "ACTUAL PRODUCTION CHECKS=$expected/$expected" "$tmp/$scenario.stdout"
    grep -q "ready:.*selector=ok.*combat_fullscreen=ok.*combat_floating=ok" "$tmp/$scenario.stdout"
done
