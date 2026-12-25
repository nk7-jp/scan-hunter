# Scan Hunter

Canon GX7130 用のスキャンアプリ。Windows と Mac の両方で、同じ画面・同じ補正で使う。自分用。

- 今の設定（サイズ・面・色・解像度・保存形式）がいつも画面に見える。設定ボタンにも中身を表示する
- 紙のサイズを選ぶだけ、または「自動」でスキャンできる
- 補正はスキャンした後にかける。境目を左右に動かして前後を見比べられ、変えてもスキャンし直さなくてよい

スキャンには LAN 経由の標準方式 eSCL（AirScan）を使うので、キヤノンのドライバーは要らない。ほかの eSCL 対応機でも動く見込みだが、確かめていない。

## 入手

[最新の Release](https://github.com/nk7-jp/scan-hunter/releases/latest) から、`ScanHunter.exe`（Windows）か `ScanHunter-Mac.zip`（Mac）をダウンロードする。

2回目からはダウンロードしなくてよい。新しい版が出ると画面の右下に「更新」ボタンが出て、押すと自分で入れ替わって開き直す。

- **Windows（11、x64）**: `ScanHunter.exe` をそのまま開く。署名していないので、初回は「WindowsによってPCが保護されました」と出る。「詳細情報」→「実行」で開ける。「スマート アプリ コントロール」がオンの PC では、署名のないアプリは開けない（アプリごとの許可もできない）
- **Mac（Apple シリコン、macOS 14 以降）**: zip を開いて「Scan Hunter」をアプリケーションに入れる。公証していないので初回は止められる。システム設定 › プライバシーとセキュリティ で「このまま開く」を押す。ローカルネットワークの許可を求められたら許可する

## 使い方

起動すると、サイズ・面・色・保存形式・ファイル名を1回だけ聞く（前回の設定が選ばれている）。Enter でそのまま始められる。要らなければ「次からも起動時に聞く」を外す。

1. 初回だけ、右下の「スキャナー」で IP アドレスを入れて「接続」（または「LANから探す」）
2. 上の設定ボタンか、右の「サイズ」などで選んで「スキャン」
3. 中央の境目を動かして、補正の前後を見比べる。ホイールで拡大、ドラッグで移動、ダブルクリックで全体表示
4. 「保存」。同じ名前のファイルがあれば番号を付け、上書きはしない

設定ボタンは右クリックで「今の設定で上書き」「消す」ができる。

| 自動の項目 | 動き |
| --- | --- |
| サイズ | 紙の端を見つけて切り抜く。見つからないときは切り抜かず「サイズ不明」と出す |
| 読み取り | ADF に紙があれば ADF、なければ原稿台 |
| 色 | ページごとに、色が使われていればカラー、なければグレー |
| 白紙 | 保存から外す。ページ一覧のチェックを付ければ戻せる |

## 開発

[.NET 10 SDK](https://dotnet.microsoft.com/download) が要る。

```sh
dotnet run --project src/ScanHunter.App   # 起動
dotnet test                               # テスト（実機は不要。疑似スキャナーを使う）
packaging/build-mac.sh                    # Mac 版の .app を artifacts/ に作る
```

新しい版を出すには、`ScanHunter.App.csproj` の `Version` を上げて main にマージする。GitHub Actions がビルドして Releases に置く（同じ版がすでにあれば何もしない）。アプリは起動時と6時間ごとに最新の Release を確かめ、SHA-256 が合ったときだけ入れ替える。画面を出さずに更新するには `ScanHunter --update`。

| 場所 | 内容 |
| --- | --- |
| `src/ScanHunter.Core` | スキャナーとの通信、補正、保存。画面には依存しない |
| `src/ScanHunter.App` | 画面（Avalonia） |
| `tests/ScanHunter.Tests` | GX7130 の応答をまねた疑似スキャナーでのテスト |

GX7130 の能力（本体の応答より）: 原稿台 75〜1200dpi、ADF は片面・両面とも 75〜600dpi で最大リーガルまで。ADF では横の読み取り位置を指定できないため、全幅で読んでからアプリ側で切り抜く。紙が終わったあとの残りは真っ白（255）で埋めて届くので、そこから紙の長さを求めて定型サイズを決めている。

使っている部品: [NAPS2.Escl](https://www.nuget.org/packages/NAPS2.Escl)（LGPL）、[Avalonia](https://avaloniaui.net/)、[SkiaSharp](https://github.com/mono/SkiaSharp)、[CommunityToolkit.Mvvm](https://github.com/CommunityToolkit/dotnet)
