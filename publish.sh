#!/usr/bin/env bash
# Builds a self-contained copy for each platform into dist/.
#
#   ./publish.sh              all targets
#   ./publish.sh osx-arm64    just one
#
# Each zip holds a folder: a single executable with the .NET runtime inside it,
# wwwroot and appsettings.json. Nothing needs installing on the target machine.
# The macOS and Windows ones also get the tray companion - see Tray/package.sh.
#
# Native libraries are linked into the executable, never extracted at startup:
# extracting them crashed on macOS inside a socket call.
set -euo pipefail

cd "$(dirname "$0")"

VERSION=$(grep -o '<Version>[^<]*' Directory.Build.props | cut -d'>' -f2)
DEFAULT_TARGETS="osx-arm64 osx-x64 win-x64 win-arm64 linux-x64 linux-arm64"
read -ra TARGETS <<< "${*:-$DEFAULT_TARGETS}"

# Only a Mac, or the .NET 10 SDK anywhere, signs a macOS executable - and Apple
# Silicon kills an unsigned one at launch. Refuse rather than build a dud.
if [[ "$(uname)" != Darwin ]] && (( $(dotnet --version | cut -d. -f1) < 10 )); then
    for rid in "${TARGETS[@]}"; do
        if [[ "$rid" == osx-* ]]; then
            echo "Can't build $rid here: off a Mac it needs the .NET 10 SDK to be signed." >&2
            exit 1
        fi
    done
fi

# The Windows tray uses the Windows 11 look, which arrived with .NET 9.
if (( $(dotnet --version | cut -d. -f1) < 10 )); then
    for rid in "${TARGETS[@]}"; do
        if [[ "$rid" == win-* ]]; then
            echo "Can't build $rid here: its tray app needs the .NET 10 SDK." >&2
            exit 1
        fi
    done
fi

echo "==> self-test"
dotnet run -c Release --self-test
dotnet run -c Release --project Tray/Mac -- --self-test

rm -rf dist
mkdir -p dist

for rid in "${TARGETS[@]}"; do
    echo "==> $rid"
    out="dist/DenonRemote-$rid"

    dotnet publish -c Release -r "$rid" -o "$out" --nologo --self-contained -p:PublishSingleFile=true

    rm -f "$out"/*.pdb

    Tray/package.sh "$rid" "$out" "$VERSION"

    ( cd dist && zip -qr "DenonRemote-$VERSION-$rid.zip" "$(basename "$out")" )
    rm -rf "$out"
    echo "    dist/DenonRemote-$VERSION-$rid.zip"
done

echo
echo "Done. These are unsigned:"
echo "  macOS   - open \"Denon Remote.app\" once, then allow it under System Settings >"
echo "            Privacy & Security; or xattr -dr com.apple.quarantine DenonRemote-osx-arm64"
echo "  Windows - SmartScreen warns; More info -> Run anyway."
