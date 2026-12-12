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
    # Trimming makes the menu-bar program a fifth of the size, and its tool has
    # crashed on the release runner (a segfault, like the ReadyToRun compiler there).
    # So a failure is retried once, and after that the program ships untrimmed
    # rather than taking the release down: bigger, otherwise the same.
    extra=("$@")
    tray() {
        rm -rf "$work/tray"
        dotnet publish "$here/Mac" -c Release -r "$rid" -o "$work/tray" --nologo \
            --self-contained -p:PublishSingleFile=true -p:DebugType=none \
            -p:PublishTrimmed="$1" ${extra[@]+"${extra[@]}"}
    }
    if ! tray true && ! tray true; then
        echo "!! trimming failed twice for $rid - publishing the tray without (larger download)"
        tray false
    fi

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

    # The bundle has to be sealed: signed as a whole, under its own identifier. The
    # SDK signs the programs inside one by one, which is enough for them to start -
    # but macOS ties the permission to reach other devices on the network to the
    # bundle, and for one that is not sealed it silently refuses every connection
    # that leaves the machine, whatever System Settings says. The menu then reaches
    # no other machine, and the copy of the app it starts reaches no receiver.
    #
    # A Mac has codesign. Anywhere else it takes rcodesign, from
    # https://github.com/indygreg/apple-platform-rs - the Forgejo workflow installs it.
    if command -v codesign >/dev/null 2>&1; then
        codesign --force --deep --sign - "$out/Denon Remote.app"
    elif command -v rcodesign >/dev/null 2>&1; then
        rcodesign sign "$out/Denon Remote.app"
    else
        echo "Can't seal Denon Remote.app for $rid: neither codesign nor rcodesign is installed." >&2
        echo "Unsealed, it would start and then be refused the network. See Tray/package.sh." >&2
        exit 1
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
