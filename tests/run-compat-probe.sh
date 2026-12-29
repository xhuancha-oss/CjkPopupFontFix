#!/bin/sh
# Check actual production Harmony setup, installed RitsuLib signatures,
# graph algorithm and BBCode parser. Does not execute native callbacks.
set -eu
project="$(CDPATH= cd -- "$(dirname -- "$0")/.." && pwd)"
game_root="$(CDPATH= cd -- "$project/.." && pwd)"
game="$game_root/SlayTheSpire2.app/Contents/Resources/data_sts2_macos_arm64"
mod="$project/bin/Release/net9.0/CjkPopupFontFix.dll"
ritsu="${1:-$HOME/Library/Application Support/Steam/steamapps/workshop/content/2868840/3747602295}"
test -f "$mod"
test -f "$ritsu/shared/STS2-RitsuLib.Ui.dll"
sdk_line=$(dotnet --list-sdks | awk '$1 ~ /^9\./ {last=$0} END {print last}')
sdk_ver=$(printf '%s\n' "$sdk_line" | awk '{print $1}')
sdk_dir=$(printf '%s\n' "$sdk_line" | sed -E 's/^[^ ]+ \[(.*)\]$/\1/')
dotnet_root="$(dirname "$sdk_dir")"
ref_dir="$(find "$dotnet_root/packs/Microsoft.NETCore.App.Ref" -type d -path '*/9.0.*/ref/net9.0' | sort | tail -1)"
test -n "$ref_dir"
tmp="$(mktemp -d)"
trap 'rm -rf "$tmp"' EXIT
cp "$project/tests/CompatProbe.cs" "$tmp/CompatProbe.cs"
ln -s "$game/0Harmony.dll" "$tmp/0Harmony.dll"
cat > "$tmp/CompatProbe.runtimeconfig.json" <<'JSON'
{"runtimeOptions":{"tfm":"net9.0","framework":{"name":"Microsoft.NETCore.App","version":"9.0.0"}}}
JSON
(
    cd "$tmp"
    {
        printf '%s\n' '-nologo' '-target:exe' '-out:CompatProbe.dll' '-nullable:enable' '-nowarn:1701' '-r:0Harmony.dll'
        for dll in "$ref_dir"/*.dll; do printf '%s\n' "-r:\"$dll\""; done
        printf '%s\n' 'CompatProbe.cs'
    } > compile.rsp
    dotnet "$sdk_dir/$sdk_ver/Roslyn/bincore/csc.dll" @compile.rsp
    dotnet CompatProbe.dll "$game" "$mod" "$ritsu" "${2:-0.107.1}"
)
