using SkiaSharp;

namespace ScanHunter.Core.Imaging;

/// <summary>
/// 紙の地の色を、約 6mm 四方のマスごとに見積もったもの。黄ばみや照明のむらはここに出る。
/// 写真や塗りつぶしのマスは紙とみなさず、ページ全体の地色で埋める（写真まで白くしないため）。
/// </summary>
internal sealed class BackgroundMap
{
    private readonly int _cols, _rows;
    private readonly float _cellW, _cellH;
    private readonly float[] _b, _g, _r;

    /// <summary>ページ全体の地色の明るさ</summary>
    public float PageLum { get; }

    private BackgroundMap(int cols, int rows, float cellW, float cellH, float[] b, float[] g, float[] r, float lum)
        => (_cols, _rows, _cellW, _cellH, _b, _g, _r, PageLum) = (cols, rows, cellW, cellH, b, g, r, lum);

    public static unsafe BackgroundMap Estimate(SKBitmap bmp, double dpi)
    {
        int w = bmp.Width, h = bmp.Height, stride = bmp.RowBytes;
        var cell = Math.Max(4.0, dpi / 4);
        int cols = Math.Max(1, (int)Math.Round(w / cell)), rows = Math.Max(1, (int)Math.Round(h / cell));
        float cw = (float)w / cols, ch = (float)h / rows;
        var n = cols * rows;
        float[] b = new float[n], g = new float[n], r = new float[n], lum = new float[n];
        var step = Math.Max(1, (int)(dpi / 75));
        var basePtr = (nint)bmp.GetPixels();

        Parallel.For(0, rows, cy =>
        {
            var p = (byte*)basePtr;
            var hist = new int[256];
            for (var cx = 0; cx < cols; cx++)
            {
                Array.Clear(hist);
                int x0 = (int)(cx * cw), x1 = Math.Min(w, (int)((cx + 1) * cw));
                int y0 = (int)(cy * ch), y1 = Math.Min(h, (int)((cy + 1) * ch));
                var total = 0;
                for (var y = y0; y < y1; y += step)
                {
                    var row = p + (long)y * stride;
                    for (var x = x0; x < x1; x += step)
                    {
                        hist[Pixels.Lum(row[x * 4], row[x * 4 + 1], row[x * 4 + 2])]++;
                        total++;
                    }
                }
                // 明るいほうから 10%〜 の位置を紙の明るさとする（文字に引きずられない）
                int acc = 0, level = 255;
                for (; level > 0; level--) { acc += hist[level]; if (acc * 10 >= total) break; }
                long sb = 0, sg = 0, sr = 0, cnt = 0;
                for (var y = y0; y < y1; y += step)
                {
                    var row = p + (long)y * stride;
                    for (var x = x0; x < x1; x += step)
                    {
                        int pb = row[x * 4], pg = row[x * 4 + 1], pr = row[x * 4 + 2];
                        if (Math.Abs(Pixels.Lum(pb, pg, pr) - level) > 6) continue;
                        sb += pb; sg += pg; sr += pr; cnt++;
                    }
                }
                var i = cy * cols + cx;
                if (cnt == 0) { b[i] = g[i] = r[i] = lum[i] = level; continue; }
                b[i] = (float)sb / cnt; g[i] = (float)sg / cnt; r[i] = (float)sr / cnt;
                lum[i] = level;
            }
        });

        // ページの地色: 明るいほうから3割の位置にあるマス
        var order = Enumerable.Range(0, n).OrderByDescending(i => lum[i]).ToArray();
        var page = order[(int)(n * 0.3)];
        float pb0 = b[page], pg0 = g[page], pr0 = r[page], pl = Math.Max(40, lum[page]);
        for (var i = 0; i < n; i++)
        {
            var chroma = Math.Max(b[i], Math.Max(g[i], r[i])) - Math.Min(b[i], Math.Min(g[i], r[i]));
            var pageChroma = Math.Max(pb0, Math.Max(pg0, pr0)) - Math.Min(pb0, Math.Min(pg0, pr0));
            if (lum[i] < pl * 0.8f || chroma > pageChroma + 30) { b[i] = pb0; g[i] = pg0; r[i] = pr0; }
        }
        return new BackgroundMap(cols, rows, cw, ch, Smooth(b, cols, rows), Smooth(g, cols, rows), Smooth(r, cols, rows), pl);
    }

    private static float[] Smooth(float[] src, int cols, int rows)
    {
        var dst = new float[src.Length];
        for (var y = 0; y < rows; y++)
        for (var x = 0; x < cols; x++)
        {
            float s = 0; var c = 0;
            for (var dy = -1; dy <= 1; dy++)
            for (var dx = -1; dx <= 1; dx++)
            {
                int xx = x + dx, yy = y + dy;
                if (xx < 0 || yy < 0 || xx >= cols || yy >= rows) continue;
                s += src[yy * cols + xx]; c++;
            }
            dst[y * cols + x] = Math.Max(30, s / c);
        }
        return dst;
    }

    /// <summary>1行分の地色を、マスの間をなめらかにつないで書き出す。</summary>
    public void Row(int y, int width, float[] b, float[] g, float[] r)
    {
        var fy = Math.Clamp((y + 0.5f) / _cellH - 0.5f, 0, _rows - 1);
        var y0 = (int)fy; var y1 = Math.Min(_rows - 1, y0 + 1); var ty = fy - y0;
        for (var x = 0; x < width; x++)
        {
            var fx = Math.Clamp((x + 0.5f) / _cellW - 0.5f, 0, _cols - 1);
            var x0 = (int)fx; var x1 = Math.Min(_cols - 1, x0 + 1); var tx = fx - x0;
            int a = y0 * _cols + x0, c = y0 * _cols + x1, d = y1 * _cols + x0, e = y1 * _cols + x1;
            float wa = (1 - tx) * (1 - ty), wc = tx * (1 - ty), wd = (1 - tx) * ty, we = tx * ty;
            b[x] = _b[a] * wa + _b[c] * wc + _b[d] * wd + _b[e] * we;
            g[x] = _g[a] * wa + _g[c] * wc + _g[d] * wd + _g[e] * we;
            r[x] = _r[a] * wa + _r[c] * wc + _r[d] * wd + _r[e] * we;
        }
    }
}
