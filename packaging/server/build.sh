#!/bin/bash
# サーバー（Ubuntu、x64）に入れる webscan 一式を artifacts/nk7-webscan.tar.gz に作る。サーバー側に .NET は要らない。
set -euo pipefail
cd "$(dirname "$0")/../.."
out=artifacts/nk7-webscan
rm -rf "$out"
dotnet publish src/ScanHunter.Web -c Release -r linux-x64 --self-contained -p:DebugType=none -o "$out/app"
cp packaging/server/setup.sh packaging/server/nk7-webscan.service "$out/"
tar -C artifacts -czf artifacts/nk7-webscan.tar.gz nk7-webscan
ls -lh artifacts/nk7-webscan.tar.gz
