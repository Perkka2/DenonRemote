#!/usr/bin/env bash
# Adds the tray companion to a published copy of the app.
#
#   Tray/package.sh <rid> <folder> <version> [more arguments for dotnet publish]
#
# <folder> is where the app was published for <rid>: its program, wwwroot and
# appsettings.json. What happens to it depends on the platform.
#
#   osx-*    The folder's contents move inside "Denon Remote.app", which is the
#            menu-bar app with the app itself in Contents/Resources/Server. A small
#            DenonRemote script is left in the folder, so starting the app from a
#            terminal works as it always did.
#   win-*    DenonRemoteTray.exe is put beside DenonRemote.exe.
#   linux-*  Nothing: those builds run on machines without a desktop.
#
# Used by publish.sh and by both release workflows, so the three cannot drift apart.
set -euo pipefail

rid=$1 out=$2 version=$3
shift 3

here="$(cd "$(dirname "$0")" && pwd)"
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT

case "$rid" in
osx-*)
    dotnet publish "$here/Mac" -c Release -r "$rid" -o "$work/tray" --nologo \
        --self-contained -p:PublishSingleFile=true -p:DebugType=none "$@"

    app="$work/Denon Remote.app"
    mkdir -p "$app/Contents/MacOS" "$app/Contents/Resources/Server"
    cp "$work/tray/DenonRemoteTray" "$app/Contents/MacOS/"
    cp "$here/Assets/AppIcon.icns" "$app/Contents/Resources/"

    # Everything the app was published as goes inside the bundle...
    ( shopt -s dotglob; mv "$out"/* "$app/Contents/Resources/Server/" )

    # LSUIElement: a menu-bar app, with no Dock icon and no menu bar of its own.
    # The local-network text is what macOS shows when it asks, on first use, whether
    # the app may talk to other devices at home - which is all this app does. The
    # app inside the bundle is covered by the same answer.
    cat > "$app/Contents/Info.plist" <<PLIST
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
    <key>CFBundleName</key>
    <string>Denon Remote</string>
    <key>CFBundleDisplayName</key>
    <string>Denon Remote</string>
    <key>CFBundleIdentifier</key>
    <string>com.github.perkka2.denonremote</string>
    <key>CFBundleExecutable</key>
    <string>DenonRemoteTray</string>
    <key>CFBundleIconFile</key>
    <string>AppIcon</string>
    <key>CFBundlePackageType</key>
    <string>APPL</string>
    <key>CFBundleShortVersionString</key>
    <string>$version</string>
    <key>CFBundleVersion</key>
    <string>$version</string>
    <key>LSMinimumSystemVersion</key>
    <string>12.0</string>
    <key>LSUIElement</key>
    <true/>
    <key>NSLocalNetworkUsageDescription</key>
    <string>Denon Remote talks to your receivers, and to a Denon Remote on another machine if you point it at one. Without this it can reach neither.</string>
    <key>NSHighResolutionCapable</key>
    <true/>
</dict>
</plist>
PLIST

    mv "$app" "$out/"

    # ...and this stands where its program used to be.
    cat > "$out/DenonRemote" <<'SCRIPT'
#!/bin/sh
# Starts Denon Remote without the menu-bar icon, as before there was one.
# The program itself lives inside "Denon Remote.app".
cd "$(dirname "$0")/Denon Remote.app/Contents/Resources/Server" && exec ./DenonRemote "$@"
SCRIPT
    chmod +x "$out/DenonRemote"

    # A Mac can seal the bundle, which is what lets macOS say "unidentified
    # developer" rather than "damaged". Elsewhere the programs inside are signed
    # one by one by the SDK, which is enough to run.
    if command -v codesign >/dev/null 2>&1; then
        codesign --force --deep --sign - "$out/Denon Remote.app"
    fi
    ;;

win-*)
    # WPF's native parts are unpacked from the one file when it starts; left out,
    # they would be five more DLLs beside the program.
    dotnet publish "$here/Windows" -c Release -r "$rid" -o "$work/tray" --nologo \
        --self-contained -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true \
        -p:EnableCompressionInSingleFile=true -p:DebugType=none "$@"
    cp "$work/tray/DenonRemoteTray.exe" "$out/"
    ;;

*)
    echo "    no tray for $rid"
    ;;
esac
