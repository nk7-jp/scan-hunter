using ScanHunter.Core.Imaging;
using ScanHunter.Core.Scanning;
using SkiaSharp;

namespace ScanHunter.Core.Export;

/// <summary>保存する1ページ。Render は順番が来たときに呼ぶので、全ページを同時に展開しない。</summary>
public sealed record ExportPage(Func<SKBitmap> Render, double Dpi, OutputColor Color);

public static class PageExporter
{
    public const string DefaultNameTemplate = "スキャン_{日付}_{時刻}";
    private const int JpegQuality = 88;

    /// <summary>保存し、できたファイルを返す。同じ名前があれば番号を付け、上書きはしない。</summary>
    public static IReadOnlyList<string> Save(
        IReadOnlyList<ExportPage> pages, string folder, string name, FileFormat format,
        IProgress<int>? progress = null, CancellationToken ct = default)
    {
        if (pages.Count == 0) throw new InvalidOperationException("保存するページがありません。");
        Directory.CreateDirectory(folder);
        return format == FileFormat.Pdf
            ? [SavePdf(pages, folder, name, progress, ct)]
            : SaveImages(pages, folder, name, format, progress, ct);
    }

    private static string SavePdf(IReadOnlyList<ExportPage> pages, string folder, string name, IProgress<int>? progress, CancellationToken ct)
    {
        var tmp = TempFile();
        try
        {
            // SKFileWStream は、書けなくなっても例外を出さず、続きを書くときにアプリごと落ちる
            using (var stream = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write))
            using (var doc = SKDocument.CreatePdf(stream, new SKDocumentPdfMetadata { Creator = "Scan Hunter", Creation = DateTime.Now, RasterDpi = 300, EncodingQuality = 101 }))
            {
                for (var i = 0; i < pages.Count; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    using var bmp = pages[i].Render();
                    using var data = Encode(bmp, pages[i].Color, forPdf: true);
                    using var img = SKImage.FromEncodedData(data);
                    var k = (float)(72 / pages[i].Dpi);
                    var canvas = doc.BeginPage(bmp.Width * k, bmp.Height * k);
                    canvas.DrawImage(img, new SKRect(0, 0, bmp.Width * k, bmp.Height * k));
                    doc.EndPage();
                    progress?.Report(i + 1);
                }
                doc.Close();
            }
            return MoveToFree(tmp, folder, name, ".pdf");
        }
        finally
        {
            if (File.Exists(tmp)) File.Delete(tmp);
        }
    }

    private static List<string> SaveImages(IReadOnlyList<ExportPage> pages, string folder, string name, FileFormat format, IProgress<int>? progress, CancellationToken ct)
    {
        var ext = format == FileFormat.Jpeg ? ".jpg" : ".png";
        var files = new List<string>();
        for (var i = 0; i < pages.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            using var bmp = pages[i].Render();
            using var data = format == FileFormat.Png ? EncodePng(bmp, pages[i].Color) : EncodeJpeg(bmp, pages[i].Color);
            var bytes = format == FileFormat.Png ? ImageDpi.SetPng(data.ToArray(), pages[i].Dpi) : ImageDpi.SetJpeg(data.ToArray(), pages[i].Dpi);
            var tmp = TempFile();
            try
            {
                File.WriteAllBytes(tmp, bytes);
                files.Add(MoveToFree(tmp, folder, pages.Count == 1 ? name : $"{name}_{i + 1:000}", ext));
            }
            finally { if (File.Exists(tmp)) File.Delete(tmp); }
            progress?.Report(i + 1);
        }
        return files;
    }

    private static SKData Encode(SKBitmap bmp, OutputColor color, bool forPdf) =>
        color == OutputColor.BlackWhite ? EncodePng(bmp, color) : EncodeJpeg(bmp, color);

    private static SKBitmap? ToGrayBitmap(SKBitmap bmp, OutputColor color)
    {
        if (color == OutputColor.Color) return null;
        var gray = new SKBitmap(new SKImageInfo(bmp.Width, bmp.Height, SKColorType.Gray8, SKAlphaType.Opaque));
        var px = Pixels.ToGray(bmp);
        for (var y = 0; y < gray.Height; y++)
            System.Runtime.InteropServices.Marshal.Copy(px, y * gray.Width, gray.GetPixels() + y * gray.RowBytes, gray.Width);
        return gray;
    }

    private static SKData EncodeJpeg(SKBitmap bmp, OutputColor color)
    {
        using var gray = ToGrayBitmap(bmp, color);
        using var pix = (gray ?? bmp).PeekPixels();
        return pix.Encode(new SKJpegEncoderOptions(JpegQuality, SKJpegEncoderDownsample.Downsample444, SKJpegEncoderAlphaOption.Ignore))
               ?? throw new InvalidOperationException("画像を保存できませんでした。");
    }

    private static SKData EncodePng(SKBitmap bmp, OutputColor color)
    {
        using var gray = ToGrayBitmap(bmp, color);
        using var pix = (gray ?? bmp).PeekPixels();
        return pix.Encode(new SKPngEncoderOptions(SKPngEncoderFilterFlags.AllFilters, 6))
               ?? throw new InvalidOperationException("画像を保存できませんでした。");
    }

    /// <summary>
    /// 書きかけのファイルは、保存先ではなく一時フォルダーに置く。保存先が OneDrive などの同期フォルダーだと、
    /// 書いている途中で同期が始まって、続きを書けなくなることがある。
    /// </summary>
    private static string TempFile() => Path.Combine(Path.GetTempPath(), $"ScanHunter-{Guid.NewGuid():N}.tmp");

    private static string MoveToFree(string tmp, string folder, string name, string ext)
    {
        for (var n = 1; ; n++)
        {
            var path = Path.Combine(folder, n == 1 ? name + ext : $"{name} ({n}){ext}");
            try { File.Move(tmp, path, overwrite: false); return path; }
            catch (IOException) when (File.Exists(path) && n < 10000) { }
        }
    }

    /// <summary>{日付} {時刻} を置きかえ、ファイル名に使えない文字を除く。</summary>
    public static string ExpandName(string template, DateTime now)
    {
        var s = (string.IsNullOrWhiteSpace(template) ? DefaultNameTemplate : template)
            .Replace("{日付}", now.ToString("yyyy-MM-dd")).Replace("{時刻}", now.ToString("HHmmss"));
        // Mac で付けた名前も Windows で開けるよう、両方で使えない文字を除く
        s = string.Concat(s.Select(ch => ch < 32 || "\\/:*?\"<>|".Contains(ch) ? '_' : ch)).Trim().TrimEnd('.');
        return s.Length == 0 ? "スキャン" : s;
    }
}
