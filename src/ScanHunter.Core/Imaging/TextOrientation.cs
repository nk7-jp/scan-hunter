using System.Runtime.InteropServices;
using SkiaSharp;

namespace ScanHunter.Core.Imaging;

/// <summary>
/// 文字の向きを調べる。行の並びではなく1文字ずつの形を見るので、縦書きでも横書きでも同じように効く。
/// 判定には、いろいろな書体の和文・欧文で学習した小さな畳み込みネットワークを使う（作り方は tools/orientation）。
/// </summary>
public static class TextOrientation
{
    private const double WorkDpi = 150;
    internal const int Side = 20;
    private const int MaxGlyphs = 400, MinGlyphs = 25;

    private static readonly Lazy<Net> Model = new(Net.Load);

    /// <returns>正しい向きにするために時計回りに回す回数（90度単位、0〜3）。はっきりしなければ 0</returns>
    public static int QuarterTurnsToFix(SKBitmap src, double dpi, PageAnalysis a)
    {
        var k = WorkDpi / dpi;
        using var small = Pixels.Resize(src, (int)Math.Round(src.Width * k), (int)Math.Round(src.Height * k));
        using var page = PageRenderer.Render(small, WorkDpi, a, new Corrections(), OutputColor.Gray, 0);
        var (turned, sure) = Judge(Score(Pixels.ToGray(page), page.Width, page.Height));
        return sure ? (4 - turned) % 4 : 0;
    }

    /// <summary>1文字あたりの、4つの向きの対数尤度の平均と、使った文字の数</summary>
    internal static (double[] MeanLog, int Glyphs) Score(byte[] gray, int w, int h)
    {
        var boxes = FindGlyphs(gray, w, h);
        if (boxes.Count > MaxGlyphs) boxes = Enumerable.Range(0, MaxGlyphs).Select(i => boxes[(int)((long)i * boxes.Count / MaxGlyphs)]).ToList();
        var each = new double[boxes.Count][];
        var net = Model.Value;
        Parallel.For(0, boxes.Count, i => each[i] = net.LogSoftmax(Crop(gray, w, h, boxes[i])));
        return (Enumerable.Range(0, 4).Select(c => each.Length == 0 ? 0 : each.Average(e => Math.Max(e[c], -5))).ToArray(), boxes.Count);
    }

    internal static (int Turned, bool Sure) Judge((double[] MeanLog, int Glyphs) s)
    {
        var order = Enumerable.Range(0, 4).OrderByDescending(i => s.MeanLog[i]).ToArray();
        return (order[0], s.Glyphs >= MinGlyphs && s.MeanLog[order[0]] - s.MeanLog[order[1]] > Margin);
    }

    internal const double Margin = 0.8;

    internal readonly record struct Box(int L, int T, int R, int B)
    {
        public int Size => Math.Max(R - L, B - T);
        public Box Union(Box o) => new(Math.Min(L, o.L), Math.Min(T, o.T), Math.Max(R, o.R), Math.Max(B, o.B));
        public int Gap(Box o) => Math.Max(0, Math.Max(o.L - R, L - o.R)) + Math.Max(0, Math.Max(o.T - B, T - o.B));
    }

    /// <summary>つながった黒い塊を見つけ、へんとつくりのように分かれた字を1つにまとめる。</summary>
    internal static List<Box> FindGlyphs(byte[] gray, int w, int h)
    {
        var parts = Components(gray, w, h).Where(b => b.Size is >= 3 and <= 100).ToList();
        var sizes = parts.Select(b => b.Size).Where(s => s >= 8).Order().ToList();
        if (sizes.Count < 10) return [];
        double typical = sizes[(int)(sizes.Count * 0.7)], limit = typical * 1.15;

        parts = parts.OrderByDescending(b => (b.R - b.L) * (b.B - b.T)).ToList();
        var cell = (int)limit + 1;
        var grid = new Dictionary<(int, int), List<int>>();
        for (var i = 0; i < parts.Count; i++)
        {
            ref var list = ref CollectionsMarshal.GetValueRefOrAddDefault(grid, (parts[i].L / cell, parts[i].T / cell), out _);
            (list ??= []).Add(i);
        }
        var used = new bool[parts.Count];
        var result = new List<Box>();
        for (var i = 0; i < parts.Count; i++)
        {
            if (used[i]) continue;
            used[i] = true;
            var box = parts[i];
            var near = new List<int>();
            for (var x = box.L / cell - 2; x <= box.L / cell + 2; x++)
            for (var y = box.T / cell - 2; y <= box.T / cell + 2; y++)
                if (grid.TryGetValue((x, y), out var l)) near.AddRange(l.Where(j => !used[j]));
            foreach (var j in near.OrderBy(j => parts[i].Gap(parts[j])).ThenBy(j => j))
            {
                var u = box.Union(parts[j]);
                if (u.Size <= limit) { box = u; used[j] = true; }
            }
            if (box.Size >= 0.5 * typical && box.Size <= 1.5 * typical && Math.Min(box.R - box.L, box.B - box.T) >= 0.2 * typical) result.Add(box);
        }
        return result.OrderBy(b => b.T).ThenBy(b => b.L).ToList();
    }

    private static List<Box> Components(byte[] gray, int w, int h)
    {
        var seen = new bool[w * h];
        var stack = new Stack<int>();
        var result = new List<Box>();
        for (var i = 0; i < gray.Length; i++)
        {
            if (seen[i] || gray[i] >= 160) continue;
            seen[i] = true;
            stack.Push(i);
            int l = w, t = h, r = 0, b = 0;
            while (stack.TryPop(out var p))
            {
                int x = p % w, y = p / w;
                l = Math.Min(l, x); r = Math.Max(r, x); t = Math.Min(t, y); b = Math.Max(b, y);
                for (var ny = Math.Max(0, y - 1); ny <= Math.Min(h - 1, y + 1); ny++)
                for (var nx = Math.Max(0, x - 1); nx <= Math.Min(w - 1, x + 1); nx++)
                {
                    var q = ny * w + nx;
                    if (seen[q] || gray[q] >= 160) continue;
                    seen[q] = true;
                    stack.Push(q);
                }
            }
            result.Add(new Box(l, t, r + 1, b + 1));
        }
        return result;
    }

    /// <summary>字を中央に置いた 20×20 の濃さ（白 0〜黒 1）。1マスを 3×3 点の平均で取る。</summary>
    private static float[] Crop(byte[] gray, int w, int h, Box b)
    {
        double n = b.Size * 1.12, x0 = (b.L + b.R - n) / 2, y0 = (b.T + b.B - n) / 2, step = n / Side / 3;
        var a = new float[Side * Side];
        float At(int x, int y) => x < 0 || y < 0 || x >= w || y >= h ? 255 : gray[y * w + x];
        for (var y = 0; y < Side * 3; y++)
        for (var x = 0; x < Side * 3; x++)
        {
            double fx = x0 + (x + 0.5) * step - 0.5, fy = y0 + (y + 0.5) * step - 0.5;
            int ix = (int)Math.Floor(fx), iy = (int)Math.Floor(fy);
            float dx = (float)(fx - ix), dy = (float)(fy - iy);
            var v = (At(ix, iy) * (1 - dx) + At(ix + 1, iy) * dx) * (1 - dy) + (At(ix, iy + 1) * (1 - dx) + At(ix + 1, iy + 1) * dx) * dy;
            a[y / 3 * Side + x / 3] += (1 - v / 255) / 9;
        }
        var k = 1 / Math.Max(0.3f, a.Max());
        for (var i = 0; i < a.Length; i++) a[i] *= k;
        return a;
    }

    /// <summary>畳み込み 3×3×16 → 最大値で半分に → 3×3×32 → 3×3×32 → 4つの向き</summary>
    private sealed class Net
    {
        private readonly float[] _w1, _b1, _w2, _b2, _w3, _b3, _w4, _b4;

        private Net(ReadOnlySpan<float> v)
        {
            var at = 0;
            float[] Take(ReadOnlySpan<float> s, int n) { at += n; return s.Slice(at - n, n).ToArray(); }
            _w1 = Take(v, 3 * 3 * 16); _b1 = Take(v, 16);
            _w2 = Take(v, 3 * 3 * 16 * 32); _b2 = Take(v, 32);
            _w3 = Take(v, 3 * 3 * 32 * 32); _b3 = Take(v, 32);
            _w4 = Take(v, 5 * 5 * 32 * 4); _b4 = Take(v, 4);
            if (at != v.Length) throw new InvalidDataException("向きの判定データの大きさが違います。");
        }

        public static Net Load()
        {
            using var s = typeof(TextOrientation).Assembly.GetManifestResourceStream("orientation.bin")!;
            var bytes = new byte[s.Length];
            s.ReadExactly(bytes);
            return new Net(MemoryMarshal.Cast<byte, float>(bytes));
        }

        public double[] LogSoftmax(float[] x)
        {
            var a = Pool(Conv(x, 20, 1, 16, _w1, _b1), 18, 16);
            a = Conv(Conv(a, 9, 16, 32, _w2, _b2), 7, 32, 32, _w3, _b3);
            var o = new double[4];
            for (var c = 0; c < 4; c++)
            {
                double sum = _b4[c];
                for (var i = 0; i < a.Length; i++) sum += a[i] * _w4[i * 4 + c];
                o[c] = sum;
            }
            var top = o.Max();
            var log = top + Math.Log(o.Sum(v => Math.Exp(v - top)));
            return o.Select(v => v - log).ToArray();
        }

        // 並びは 縦・横・チャンネル、重みは 縦・横・入・出
        private static float[] Conv(float[] x, int n, int cin, int cout, float[] w, float[] bias)
        {
            var m = n - 2;
            var y = new float[m * m * cout];
            for (var r = 0; r < m; r++)
            for (var c = 0; c < m; c++)
            {
                var o = y.AsSpan((r * m + c) * cout, cout);
                bias.CopyTo(o);
                for (var kr = 0; kr < 3; kr++)
                for (var kc = 0; kc < 3; kc++)
                for (var i = 0; i < cin; i++)
                {
                    var v = x[((r + kr) * n + c + kc) * cin + i];
                    if (v == 0) continue;
                    var k = w.AsSpan(((kr * 3 + kc) * cin + i) * cout, cout);
                    for (var j = 0; j < o.Length; j++) o[j] += v * k[j];
                }
                for (var j = 0; j < o.Length; j++) o[j] = Math.Max(0, o[j]);
            }
            return y;
        }

        private static float[] Pool(float[] x, int n, int ch)
        {
            var m = n / 2;
            var y = new float[m * m * ch];
            for (var r = 0; r < m; r++)
            for (var c = 0; c < m; c++)
            for (var j = 0; j < ch; j++)
            {
                float At(int dr, int dc) => x[((r * 2 + dr) * n + c * 2 + dc) * ch + j];
                y[(r * m + c) * ch + j] = Math.Max(Math.Max(At(0, 0), At(0, 1)), Math.Max(At(1, 0), At(1, 1)));
            }
            return y;
        }
    }
}
