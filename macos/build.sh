#!/bin/bash
set -euo pipefail
cd "$(dirname "$0")"
version=$(/usr/libexec/PlistBuddy -c 'Print CFBundleShortVersionString' Info.plist)
out="$PWD/build"
tmp=$(mktemp -d "$out-tmp.XXXXXXXX")
trap 'rm -rf -- "$tmp"' EXIT
app="$tmp/HereInk.app"
mkdir -p "$app/Contents/MacOS" "$app/Contents/Resources" "$out"
plutil -lint Info.plist
cp Info.plist "$app/Contents/"
cp ../LICENSE 使用说明.txt "$app/Contents/Resources/"
for cpu in arm64 x86_64; do
  xcrun --sdk macosx swiftc -parse-as-library -swift-version 5 -target "$cpu-apple-macos13.0" -module-name HereInk \
     -O -whole-module-optimization *.swift -o "$tmp/HereInk-$cpu"
done
binary="$app/Contents/MacOS/HereInk"
lipo -create "$tmp/HereInk-arm64" "$tmp/HereInk-x86_64" -output "$binary"
lipo "$binary" -verify_arch arm64 x86_64
lipo -archs "$binary"
codesign --force --sign - --timestamp=none "$app"
codesign --verify --strict --verbose=2 "$app"
if [[ "${1:-}" == "--test" ]]; then
  "$binary" --self-test
fi
archive="HereInk-$version-macOS-universal.zip"
ditto -c -k --norsrc --keepParent "$app" "$tmp/$archive"
ditto -x -k "$tmp/$archive" "$tmp/verify"
codesign --verify --strict "$tmp/verify/HereInk.app"
cp "$tmp/$archive" "$out/$archive"
shasum -a 256 "$out/$archive"
