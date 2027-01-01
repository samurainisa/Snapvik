#!/bin/bash
set -euo pipefail
cd "$(dirname "$0")/.."
app="$PWD/.build/Snapvik.app"
icons="$PWD/.build/Snapvik.iconset"
mkdir -p "$app/Contents/MacOS" "$app/Contents/Resources" "$icons"
cp Resources/Info.plist "$app/Contents/"
cp Resources/Welcome.png Resources/UpdatePublicKey.txt "$app/Contents/Resources/"
if [[ ! -f "$app/Contents/Resources/Snapvik.icns" || Resources/Snapvik.png -nt "$app/Contents/Resources/Snapvik.icns" ]]; then
    for size in 16 32 128 256 512; do
        for scale in 1 2; do
            suffix=""
            if [[ "$scale" = 2 ]]; then suffix="@2x"; fi
            px=$((size*scale))
            sips -z "$px" "$px" Resources/Snapvik.png --out "$icons/icon_${size}x${size}${suffix}.png" >/dev/null
        done
    done
    iconutil -c icns "$icons" -o "$app/Contents/Resources/Snapvik.icns"
fi
xcrun swiftc -swift-version 5 -parse-as-library -target "$(uname -m)-apple-macosx14.0" \
    -O -whole-module-optimization Sources/*.swift -o "$app/Contents/MacOS/Snapvik"
codesign --force --sign "${SIGN_IDENTITY:--}" --options runtime "$app"
codesign --verify --strict "$app"
echo "$app"
