#!/usr/bin/env bash
# Build POE2Radar-<version>-x86_64.AppImage (Linux). Needs the .NET 10 SDK and appimagetool on PATH or in $APPIMAGETOOL.
set -euo pipefail
cd "$(dirname "$0")/.."
VERSION="${1:-$(grep -oP '(?<=<Version>)[^<]+' src/POE2Radar.Overlay/POE2Radar.Overlay.csproj)}"
OUT="$PWD/dist"; APPDIR="$OUT/POE2Radar.AppDir"
rm -rf "$APPDIR"; mkdir -p "$APPDIR/usr/bin"
dotnet publish src/POE2Radar.Overlay -c Release -r linux-x64 --self-contained true -o "$APPDIR/usr/bin"
cp packaging/AppRun "$APPDIR/AppRun"; chmod +x "$APPDIR/AppRun"
chmod -R a+rX "$APPDIR"
cp packaging/poe2radar.desktop packaging/poe2radar.png "$APPDIR/"
ARCH=x86_64 "${APPIMAGETOOL:-appimagetool}" "$APPDIR" "$OUT/POE2Radar-$VERSION-x86_64.AppImage"
