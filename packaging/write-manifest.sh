#!/bin/bash
# アプリが更新の確認に使う「ファイル名.json」を、署名つきでファイルのとなりに作る。使い方: write-manifest.sh <版> <ファイル>
# 鍵は環境変数 UPDATE_SIGNING_KEY（GitHub の Secrets）。アプリ（csproj の UpdateKey）の公開鍵と対になっていなければ失敗する。
set -euo pipefail
here="$(dirname "$0")"
EXPECT_PUBLIC_KEY="$(sed -n 's/.*<UpdateKey [^>]*>\(.*\)<\/UpdateKey>.*/\1/p' "$here/../src/ScanHunter.App/ScanHunter.App.csproj")" \
  python3 "$here/sign.py" manifest "$1" "$2"
