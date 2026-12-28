using System.IO.Compression;

namespace ScanHunter.Web;

public sealed record ScanFile(string Name, long Size, DateTimeOffset Time);

/// <summary>保存したスキャンの置き場所。決まった1つのフォルダーの、決まった種類のファイルだけを扱う。</summary>
public sealed class ScanFiles(string folder)
{
    private const int MaxShown = 300;

    private static readonly Dictionary<string, string> Types = new(StringComparer.OrdinalIgnoreCase)
    {
        [".pdf"] = "application/pdf", [".jpg"] = "image/jpeg", [".png"] = "image/png",
    };

    private IEnumerable<FileInfo> Scans() => new DirectoryInfo(folder).EnumerateFiles()
        .Where(f => !f.Name.StartsWith('.') && Types.ContainsKey(f.Extension) && f.LinkTarget == null);

    public IReadOnlyList<ScanFile> List() => Scans()
        .OrderByDescending(f => f.LastWriteTimeUtc).ThenBy(f => f.Name, StringComparer.Ordinal).Take(MaxShown)
        .Select(f => new ScanFile(f.Name, f.Length, f.LastWriteTimeUtc)).ToList();

    /// <summary>名前からファイルを引く。フォルダーの外は指せない。</summary>
    public (string Path, string Type) Find(string name)
    {
        var file = new FileInfo(Path.Combine(folder, Path.GetFileName(name)));
        if (file.Name != name || name.StartsWith('.') || !Types.TryGetValue(file.Extension, out var type) || !file.Exists || file.LinkTarget != null)
            throw new FileNotFoundException();
        return (file.FullName, type);
    }

    public void Delete(string name) => File.Delete(Find(name).Path);

    /// <summary>保存してから days 日を過ぎたものを消す。</summary>
    /// <returns>消した数</returns>
    public int DeleteOlderThan(int days, DateTimeOffset now)
    {
        if (days <= 0) return 0;
        var old = Scans().Where(f => f.LastWriteTimeUtc < now.UtcDateTime.AddDays(-days)).ToList();
        foreach (var f in old) f.Delete();
        return old.Count;
    }

    /// <summary>まとめてダウンロードする zip を、溜めずにそのまま流す。</summary>
    public async Task ZipAsync(IReadOnlyList<string> names, Stream to, CancellationToken ct)
    {
        var files = names.Select(n => (Name: n, Find(n).Path)).ToList();
        await using var zip = await ZipArchive.CreateAsync(to, ZipArchiveMode.Create, leaveOpen: true, entryNameEncoding: null, ct);
        foreach (var (name, path) in files)
        {
            var entry = zip.CreateEntry(name, CompressionLevel.NoCompression);
            await using var w = await entry.OpenAsync(ct);
            await using var r = File.OpenRead(path);
            await r.CopyToAsync(w, ct);
        }
    }
}

/// <summary>残す日数を過ぎたスキャンを、1時間ごとに消す。</summary>
public sealed class ScanSweeper(Desk desk, ScanFiles files, ILogger<ScanSweeper> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        // 始めの1時間は待つ。日数を変えた直後や更新した直後に、すぐ消えないようにする
        using var timer = new PeriodicTimer(TimeSpan.FromHours(1));
        while (await timer.WaitForNextTickAsync(ct))
        {
            try
            {
                var n = files.DeleteOlderThan(desk.KeepDays, DateTimeOffset.UtcNow);
                if (n > 0) log.LogInformation("古いスキャンを{Count}個消しました", n);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { log.LogWarning(e, "古いスキャンを消せませんでした"); }
        }
    }
}
