#!/bin/bash
# webscan をサーバーに入れる・更新する。build.sh で作ったフォルダーの中で実行する。
#   sudo ./setup.sh            入れる・更新する
#   sudo ./setup.sh --remove   外す（スキャンしたファイルは残す）
set -euo pipefail
cd "$(dirname "$0")"
[ "$(id -u)" = 0 ] || { echo "sudo を付けて実行してください: sudo $0"; exit 1; }
lan=${WEBSCAN_LAN:-10.0.0.0/24}   # 開いてよい範囲（家の中）
unit=/etc/systemd/system/nk7-webscan.service

if [ "${1:-}" = --remove ]; then
  systemctl disable --now nk7-webscan 2>/dev/null || true
  rm -f "$unit"
  rm -rf /opt/nk7-webscan
  systemctl daemon-reload
  if command -v ufw >/dev/null; then ufw delete allow from "$lan" to any port 8090 proto tcp >/dev/null 2>&1 || true; fi
  echo "外しました。スキャンしたファイルは /var/lib/nk7-webscan に残っています。"
  exit
fi

[ -x app/webscan ] || { echo "app/webscan がありません。build.sh で作ったフォルダーで実行してください。"; exit 1; }
# 画像の部品（SkiaSharp）が使う
grep -q libfontconfig.so.1 <<<"$(ldconfig -p)" || apt-get install -y libfontconfig1
id nk7-webscan >/dev/null 2>&1 || useradd --system --no-create-home --shell /usr/sbin/nologin nk7-webscan
rm -rf /opt/nk7-webscan.new
cp -r app /opt/nk7-webscan.new
chown -R root:root /opt/nk7-webscan.new
chmod -R u=rwX,go=rX /opt/nk7-webscan.new
systemctl stop nk7-webscan 2>/dev/null || true
rm -rf /opt/nk7-webscan
mv /opt/nk7-webscan.new /opt/nk7-webscan
install -m 644 nk7-webscan.service "$unit"
systemctl daemon-reload
systemctl enable nk7-webscan
systemctl restart nk7-webscan
# ファイアウォールが動いていれば、家の中からだけ通す
if command -v ufw >/dev/null && grep -q '^Status: active' <<<"$(LANG=C ufw status)"; then
  ufw allow from "$lan" to any port 8090 proto tcp comment webscan
fi

for _ in $(seq 20); do
  if curl -fsS --max-time 2 http://127.0.0.1:8090/api/options >/dev/null 2>&1; then
    echo "できました。http://$(hostname -I | awk '{print $1}'):8090/ を開いてください。"
    exit
  fi
  sleep 1
done
echo "立ち上がりませんでした。記録:"
journalctl -u nk7-webscan -n 20 --no-pager
exit 1
