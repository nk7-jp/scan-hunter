using ScanHunter.Core.Scanning;
using SkiaSharp;

namespace ScanHunter.Core.Imaging;

/// <summary>傾き・紙の範囲・白紙・カラーかどうかを、100dpi に縮めた画像で調べる。</summary>
public static class PageAnalyzer
{
    private const double WorkDpi = 100;
    private const double MmPerPx = 25.4 / WorkDpi;

    /// <param name="standardSizes">サイズ自動のとき、定型サイズを基本に決める</param>
    /// <param name="frontLabel">両面の裏なら、表で決まったサイズ。同じ紙なので、迷ったらこれに合わせる</param>
    public static PageAnalysis Analyze(SKBitmap src, double dpi, Paper paper, bool fromFeeder = false,
        bool standardSizes = true, string? frontLabel = null)
    {
        var k = Math.Min(1, WorkDpi / dpi);
        using var small = Pixels.Resize(src, (int)Math.Round(src.Width * k), (int)Math.Round(src.Height * k));
        var skew = EstimateSkew(small);
        using var level = RotateWithEdgeFill(small, -skew);
        var gray = Pixels.ToGray(level);

        var standard = standardSizes && paper.Id == "auto";
        CropBox crop; string? label;
        if (paper.AutoCrop)
            (crop, label) = (fromFeeder ? FindFeederPaper(Pixels.ToGray(small), small.Width, small.Height, skew, standard, frontLabel) : null)
                            ?? FindPaper(gray, level.Width, level.Height, paper, standard);
        else (crop, label) = (FixedCrop(level.Width, paper, fromFeeder), paper.Name);

        var (blank, color) = Content(level, crop);
        var a = new PageAnalysis(skew, crop, label, blank, color, fromFeeder ? 0.8 : 0);
        return blank ? a : a with { TurnsToFix = TextOrientation.QuarterTurnsToFix(src, dpi, a) };
    }

    private static SKBitmap RotateWithEdgeFill(SKBitmap src, double degrees)
    {
        var dst = new SKBitmap(Pixels.Info(src.Width, src.Height));
        using var img = SKImage.FromPixels(src.PeekPixels());
        using var canvas = new SKCanvas(dst);
        var e = EdgeLevel(Pixels.ToGray(src), src.Width, src.Height);
        canvas.Clear(new SKColor(e, e, e));
        if (degrees != 0) canvas.RotateDegrees((float)degrees, src.Width / 2f, src.Height / 2f);
        canvas.DrawImage(img, 0, 0, new SKSamplingOptions(SKFilterMode.Linear));
        return dst;
    }

    // ---- 傾き ----

    /// <summary>
    /// 行（縦書きなら列）の濃淡がいちばんはっきり分かれる角度を探す。±10度。
    /// はっきりしないとき（写真・ほぼ白紙）は 0 を返し、勝手に回さない。
    /// </summary>
    internal static double EstimateSkew(SKBitmap bmp)
    {
        int w = bmp.Width, h = bmp.Height;
        var gray = Pixels.ToGray(bmp);
        var pts = InkPoints(gray, w, h);
        if (pts.Count < 200) return 0;

        var best = (Angle: 0.0, Score: 0.0);
        var scores = new List<double>();
        foreach (var vertical in new[] { false, true })
        {
            var local = (Angle: 0.0, Score: 0.0);
            for (var a = -10.0; a <= 10.001; a += 0.5)
            {
                var s = Sharpness(pts, a, vertical, w, h);
                scores.Add(s);
                if (s > local.Score) local = (a, s);
            }
            for (var step = 0.1; step >= 0.02; step /= 5)
            {
                var center = local.Angle;
                for (var i = -5; i <= 5; i++)
                {
                    var s = Sharpness(pts, center + i * step, vertical, w, h);
                    if (s > local.Score) local = (center + i * step, s);
                }
            }
            if (local.Score > best.Score) best = local;
        }
        scores.Sort();
        var median = scores[scores.Count / 2];
        // 実測では、文字の並びは 17 倍以上、向きのない図形の集まりは 1.6 倍以下
        if (best.Score < median * 3 || Math.Abs(best.Angle) >= 9.9) return 0;
        return Math.Abs(best.Angle) < 0.05 ? 0 : Math.Round(best.Angle, 2);
    }

    /// <summary>まわりより暗い点。塗りつぶしの内側は拾わず、文字と線のふちだけを使う。</summary>
    private static List<(short X, short Y)> InkPoints(byte[] gray, int w, int h)
    {
        var pts = new List<(short, short)>();
        int mx = w / 40, my = h / 40;
        for (var y = Math.Max(3, my); y < h - Math.Max(3, my); y++)
        for (var x = Math.Max(3, mx); x < w - Math.Max(3, mx); x++)
        {
            var i = y * w + x;
            var around = Math.Max(Math.Max(gray[i - 3], gray[i + 3]), Math.Max(gray[i - 3 * w], gray[i + 3 * w]));
            if (around - gray[i] > 45) pts.Add(((short)x, (short)y));
        }
        if (pts.Count <= 60000) return pts;
        var step = pts.Count / 60000 + 1;
        return pts.Where((_, i) => i % step == 0).ToList();
    }

    private static double Sharpness(List<(short X, short Y)> pts, double degrees, bool vertical, int w, int h)
    {
        var rad = degrees * Math.PI / 180;
        double s = Math.Sin(rad), c = Math.Cos(rad);
        var size = w + h;
        var bins = new int[size * 2];
        foreach (var (x, y) in pts)
        {
            var v = vertical ? x * c + y * s : y * c - x * s;
            bins[(int)Math.Round(v) + size / 2]++;
        }
        double score = 0;
        for (var i = 1; i < bins.Length; i++) { double d = bins[i] - bins[i - 1]; score += d * d; }
        return score;
    }

    // ---- 紙の範囲 ----

    /// <summary>サイズを選んだとき。ADF は全幅で届くので、原稿ガイドの中央から紙の幅だけ残す。</summary>
    private static CropBox FixedCrop(int w, Paper paper, bool fromFeeder)
    {
        var ratio = paper.WidthMm / (w * MmPerPx);
        return fromFeeder && ratio < 0.99 ? new CropBox((1 - ratio) / 2, 0, (1 + ratio) / 2, 1) : CropBox.Full;
    }

    /// <summary>
    /// ADF 用。GX7130 は、紙が終わったあとの残りを真っ白（255）で埋めて届ける（実測。紙は 226〜240）。
    /// そこから紙の長さが分かるので、長さの合う定型から幅を決める。背景の板は紙とほぼ同じ明るさで、
    /// 幅を明るさだけで決めるのは難しい。紙は原稿ガイドで中央にそろっている。
    /// </summary>
    /// <returns>埋められた余白がないときは null</returns>
    private static (CropBox, string?)? FindFeederPaper(byte[] gray, int w, int h, double skew, bool standard, string? frontLabel)
    {
        var end = h;
        while (end > 0 && gray.AsSpan((end - 1) * w, w).IndexOfAnyInRange((byte)0, (byte)253) < 0) end--;
        // 余白がなければ、紙の長さは分からない（または範囲いっぱいの紙）
        if ((h - end) * MmPerPx <= 3 || end * MmPerPx < 40) return null;
        if (!standard) return (Box(w, end), null);

        var candidates = Paper.All.Where(p => p.WidthMm > 0 && !p.AutoCrop)
            .SelectMany(p => new[] { (p.Name, W: p.WidthMm, H: p.HeightMm), (p.Name, W: p.HeightMm, H: p.WidthMm) })
            .Where(c => Math.Abs(c.H - end * MmPerPx) <= 8 && c.W <= w * MmPerPx + 1)
            .Select(c => (c.Name, c.W, c.H, Step: SideStep(c.W), Clean: NothingOutside(c.W)))
            .Where(c => c.Clean).ToList();
        if (candidates.Count == 0) return (Box(w, end), null);

        if (candidates.Find(c => c.Name == frontLabel) is { Name: not null } same) return (Box(same.W / MmPerPx, end), same.Name);

        // 長さがいちばん近いもの。はがき・A6・A5（横）は長さが同じなので、幅で見分ける
        var nearest = candidates.Min(c => Math.Abs(c.H - end * MmPerPx));
        candidates = candidates.Where(c => Math.Abs(c.H - end * MmPerPx) <= nearest + 1).ToList();
        // 紙のふちの影が幅の位置にあるものを選ぶ。どれにもなければ、切りすぎないよう一番広いもの
        var byEdge = candidates.MaxBy(c => c.Step);
        var best = byEdge.Step >= 6 ? byEdge : candidates.MaxBy(c => c.W);
        return (Box(best.W / MmPerPx, end), best.Name);

        // 傾きを直すと紙の中心も動くので、動いた先に合わせる
        CropBox Box(double pw, double ph)
        {
            var rad = -skew * Math.PI / 180;
            double dy = end / 2.0 - h / 2.0;
            double cx = w / 2.0 - dy * Math.Sin(rad), cy = h / 2.0 + dy * Math.Cos(rad);
            return new CropBox(Math.Max(0, (cx - pw / 2) / w), Math.Max(0, (cy - ph / 2) / h),
                Math.Min(1, (cx + pw / 2) / w), Math.Min(1, (cy + ph / 2) / h));
        }

        byte ColumnMedian(int x)
        {
            var v = new List<byte>();
            for (var y = end / 20; y < end * 19 / 20; y++) v.Add(gray[y * w + x]);
            v.Sort();
            return v[v.Count / 2];
        }

        double SideStep(double mm)
        {
            var half = mm / MmPerPx / 2;
            double Step(double at)
            {
                byte lo = 255, hi = 0;
                for (var x = Math.Max(0, (int)at - 4); x <= Math.Min(w - 1, (int)at + 4); x++)
                {
                    var m = ColumnMedian(x);
                    lo = Math.Min(lo, m); hi = Math.Max(hi, m);
                }
                return hi - lo;
            }
            return Math.Min(Step(w / 2.0 - half), Step(w / 2.0 + half));
        }

        bool NothingOutside(double mm)
        {
            var half = mm / MmPerPx / 2;
            // 傾いた紙の角のぶんだけ余裕を見る
            var slack = 4 + end / 2.0 * Math.Abs(Math.Sin(skew * Math.PI / 180));
            int l = (int)(w / 2.0 - half - slack), r = (int)Math.Ceiling(w / 2.0 + half + slack), stray = 0;
            for (var y = end / 50; y < end * 49 / 50; y++)
            {
                for (var x = 0; x < l; x++) if (gray[y * w + x] < 170) stray++;
                for (var x = r; x < w; x++) if (gray[y * w + x] < 170) stray++;
            }
            return stray <= 15;
        }
    }

    private static byte EdgeLevel(byte[] g, int w, int h)
    {
        var v = new List<byte>();
        for (var y = 0; y < h; y++) { v.Add(g[y * w + Math.Max(0, w - 2)]); }
        for (var x = 0; x < w; x++) { v.Add(g[Math.Max(0, h - 2) * w + x]); }
        v.Sort();
        return v[v.Count / 2];
    }

    /// <summary>
    /// 紙のふちは、背景との明るさの差か細い影の線として、長くまっすぐ続く。それを四方から探す。
    /// 見つからないとき、または外側に何か写っているときは切り抜かない。
    /// </summary>
    internal static (CropBox, string?) FindPaper(byte[] gray, int w, int h, Paper paper, bool standard = true)
    {
        var edge = EdgeLevel(gray, w, h);
        var minRun = (int)(35 / MmPerPx);
        bool Differs(int x, int y) => Math.Abs(gray[y * w + x] - edge) > 9;
        bool ColHit(int x) => LongestRun(h, y => Differs(x, y)) >= minRun;
        bool RowHit(int y) => LongestRun(w, x => Differs(x, y)) >= minRun;

        int l = 0, r = w - 1, t = 0, b = h - 1;
        while (l < w && !ColHit(l)) l++;
        if (l >= w) return Fallback();
        while (r > l && !ColHit(r)) r--;
        while (t < h && !RowHit(t)) t++;
        while (b > t && !RowHit(b)) b--;

        double wmm = (r - l + 1) * MmPerPx, hmm = (b - t + 1) * MmPerPx;
        if (wmm < 40 || hmm < 40) return Fallback();

        var name = StandardName(wmm, hmm, standard ? 6 : 3.5);
        // 定型でなければ、表の枠などを紙のふちと見誤ったかもしれないので少し広めに残す
        var pad = name == null ? (int)(3 / MmPerPx) : 0;
        l = Math.Max(0, l - pad); t = Math.Max(0, t - pad); r = Math.Min(w - 1, r + pad); b = Math.Min(h - 1, b + pad);

        var outside = 0;
        for (var y = 0; y < h; y++)
        for (var x = 0; x < w; x++)
        {
            if (x >= l && x <= r && y >= t && y <= b) { x = r; continue; }
            if (Math.Abs(gray[y * w + x] - edge) > 40) outside++;
        }
        if (outside > 40) return Fallback();

        var box = new CropBox((double)l / w, (double)t / h, (r + 1.0) / w, (b + 1.0) / h);
        return (box, name ?? $"{Math.Round((r - l + 1) * MmPerPx)}×{Math.Round((b - t + 1) * MmPerPx)}mm");

        (CropBox, string?) Fallback()
        {
            double fw = w * MmPerPx, fh = h * MmPerPx;
            var std = StandardName(fw, fh);
            if (std != null && std != "A4") return (CropBox.Full, std);
            // 原稿台は A4 より数 mm 広く読む。余りが白いだけなら A4 とみなす
            if (paper.Id == "auto" && Math.Abs(fh - 297) < 5 && fw is >= 208 and < 222)
            {
                var aw = Math.Min(1, 210 / fw);
                var x1 = (int)(aw * w);
                var stray = 0;
                for (var y = 0; y < h; y++)
                for (var x = 0; x < w; x++)
                    if (x >= x1 && Math.Abs(gray[y * w + x] - edge) > 40) stray++;
                return (stray > 10 ? CropBox.Full : new CropBox(0, 0, aw, 1), "A4");
            }
            return (CropBox.Full, null);
        }
    }

    private static int LongestRun(int n, Func<int, bool> hit)
    {
        int best = 0, run = 0, gap = 0;
        for (var i = 0; i < n; i++)
        {
            if (hit(i)) { run += gap + 1; gap = 0; best = Math.Max(best, run); }
            else if (run > 0 && ++gap > 2) { run = 0; gap = 0; }
        }
        return best;
    }

    private static string? StandardName(double w, double h, double tolerance = 3.5) => Paper.All
        .Where(p => p.WidthMm > 0 && !p.AutoCrop)
        .Select(p => (p.Name, D: Math.Min(
            Math.Max(Math.Abs(p.WidthMm - w), Math.Abs(p.HeightMm - h)),
            Math.Max(Math.Abs(p.WidthMm - h), Math.Abs(p.HeightMm - w)))))
        .Where(x => x.D <= tolerance).OrderBy(x => x.D).Select(x => x.Name).FirstOrDefault();

    // ---- 白紙・カラー ----

    private static unsafe (bool Blank, bool Color) Content(SKBitmap bmp, CropBox crop)
    {
        int w = bmp.Width, h = bmp.Height;
        var bg = BackgroundMap.Estimate(bmp, WorkDpi);
        // ふちの影やパンチ穴の欠けを拾わないよう、内側だけを見る
        double mx = crop.Width * 0.04, my = crop.Height * 0.03;
        int x0 = (int)((crop.Left + mx) * w), x1 = (int)((crop.Right - mx) * w);
        int y0 = (int)((crop.Top + my) * h), y1 = (int)((crop.Bottom - my) * h);
        float[] b = new float[w], g = new float[w], r = new float[w];
        var ink = new bool[w * h];
        long inkCount = 0, colored = 0, total = 0;
        var p = (byte*)bmp.GetPixels();
        for (var y = Math.Max(0, y0); y < Math.Min(h, y1); y++)
        {
            bg.Row(y, w, b, g, r);
            var row = p + (long)y * bmp.RowBytes;
            for (var x = Math.Max(1, x0); x < Math.Min(w, x1); x++)
            {
                float nb = row[x * 4] * 255f / b[x], ng = row[x * 4 + 1] * 255f / g[x], nr = row[x * 4 + 2] * 255f / r[x];
                var lum = nr * 0.299f + ng * 0.587f + nb * 0.114f;
                total++;
                ink[y * w + x] = lum < 175;
                // 1点だけのゴミは数えない
                if (y > 0 && ink[y * w + x] && ink[y * w + x - 1] && ink[(y - 1) * w + x]) inkCount++;
                if (Math.Max(nb, Math.Max(ng, nr)) - Math.Min(nb, Math.Min(ng, nr)) > 50) colored++;
            }
        }
        if (total == 0) return (false, true);
        var isColor = colored > Math.Max(60, total * 0.0004);
        return (inkCount < 12 && !isColor, isColor);
    }
}
