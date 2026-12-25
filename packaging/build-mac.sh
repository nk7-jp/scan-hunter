#!/bin/bash
# Mac 版の .app を作る。使い方: packaging/build-mac.sh [出力フォルダー] [dotnet publish への追加の指定…]
set -euo pipefail
cd "$(dirname "$0")/.."
out="${1:-artifacts}"
version=$(sed -n 's/.*<Version>\(.*\)<\/Version>.*/\1/p' src/ScanHunter.App/ScanHunter.App.csproj)
app="$out/Scan Hunter.app"
rm -rf "$app"
mkdir -p "$app/Contents/MacOS" "$app/Contents/Resources"
dotnet publish src/ScanHunter.App -c Release -r osx-arm64 --self-contained -p:DebugType=none "${@:2}" -o "$app/Contents/MacOS"
sed "s/@VERSION@/$version/" packaging/Info.plist > "$app/Contents/Info.plist"
cp src/ScanHunter.App/Assets/icon.icns "$app/Contents/Resources/icon.icns"
# 自分用なので ad hoc 署名（Apple Silicon では署名なしだと起動できない）
codesign --force --deep --sign - "$app"
