#!/bin/bash
# Build a release: a universal PhotoMerge.app for macOS 14+, then a .dmg to download.
#
#   ./make_dmg.sh 1.0.0        -> dist/PhotoMerge-1.0.0.dmg
#
# The app is signed ad hoc (no Developer ID: an open-source project's choice), so the
# first launch needs Open Anyway; docs/READ_ME_FIRST.txt, inside the DMG, and the README
# explain it. A SHA-256 checksum is printed for the release notes.
set -euo pipefail
cd "$(dirname "$0")"
VERSION="${1:-1.0.0}"
export VERSION ARCHS=universal
./build.sh

STAGE="$(mktemp -d)"
cp -R build/PhotoMerge.app "$STAGE/"
ln -s /Applications "$STAGE/Applications"
# plain text: a .md file opens in TextEdit with its markup showing
cp ../docs/READ_ME_FIRST.txt "$STAGE/Read me first.txt"
mkdir -p dist
DMG="dist/PhotoMerge-$VERSION.dmg"
rm -f "$DMG"
hdiutil create -volname "PhotoMerge $VERSION" -srcfolder "$STAGE" -ov -format UDZO -quiet "$DMG"
rm -rf "$STAGE"
lipo -archs build/PhotoMerge.app/Contents/MacOS/PhotoMerge
echo "release: $DMG ($(du -h "$DMG" | cut -f1))"
(cd dist && shasum -a 256 "$(basename "$DMG")" | tee "$(basename "$DMG").sha256")
