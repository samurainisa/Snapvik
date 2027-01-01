#!/bin/bash
set -euo pipefail
cd "$(dirname "$0")/.."
mkdir -p .build
xcrun swiftc -swift-version 5 -target "$(uname -m)-apple-macosx14.0" \
    Sources/Markup.swift Tests/Markup/main.swift -o .build/MarkupTests
.build/MarkupTests
xcrun swiftc -swift-version 5 -target "$(uname -m)-apple-macosx14.0" \
    Sources/{Capture,Markup,Palette,Canvas,Pin,Shortcuts,Bindings,KeySettings}.swift Tests/Canvas/main.swift -o .build/CanvasTests
.build/CanvasTests
xcrun swiftc -swift-version 5 -target "$(uname -m)-apple-macosx14.0" \
    Sources/{Updates,UpdateCenter}.swift Tests/Updates/main.swift -o .build/UpdateTests
.build/UpdateTests
