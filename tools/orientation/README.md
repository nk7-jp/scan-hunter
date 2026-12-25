# 向きの判定データの作り方

`src/ScanHunter.Core/Imaging/orientation.bin` を作り直すときだけ使う（アプリのビルドには要らない）。Linux、Python 3.12、4コアで約7分。

```sh
sudo apt install fonts-noto-cjk fonts-noto-cjk-extra fonts-dejavu fonts-freefont-ttf fonts-liberation fonts-crosextra-carlito fonts-inter fonts-jetbrains-mono
pip install numpy pillow scipy jax fonttools brotli
mkdir -p fonts && cd fonts
for p in biz-udgothic biz-udmincho shippori-mincho zen-kaku-gothic-new m-plus-1p kosugi sawarabi-mincho zen-old-mincho klee-one zen-maru-gothic; do npm pack @fontsource/$p; done
for t in *.tgz; do mkdir -p x/$t && tar xzf $t -C x/$t; done; cd ..

python3 generate.py                          # 文字の画像を作る（train.npy）
python3 train.py train.npy model.npz 8000    # 学習して orientation.bin も書き出す
python3 evaluate.py model.npz                # 学習に使っていない書体（BIZ UD など）のページで確かめる
```

2026-12-25 の結果: 文字のあるページ276枚で誤りなし。文字のない写真や図形では、いちばん高い確信度でも 0.62 で、回す条件（0.8）に届かない。
どれも合成したページでの結果で、実際のスキャンでの正解率は測っていない。
