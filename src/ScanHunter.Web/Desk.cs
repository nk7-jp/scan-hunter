using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Channels;
using ScanHunter.Core;
using ScanHunter.Core.Export;
using ScanHunter.Core.Imaging;
using ScanHunter.Core.Scanning;
using SkiaSharp;

namespace ScanHunter.Web;

/// <summary>画面に理由を出す失敗。</summary>
public sealed class DeskException(string message) : Exception(message);

public sealed record DeskOptions(string ScannerHost, string DataDir)
{
    public string WorkDir => Path.Combine(DataDir, "work");
    public string ScansDir => Path.Combine(DataDir, "scans");
}

/// <summary>
/// 今の書類とスキャナーを受け持つ。家に1台のスキャナーなので書類も1つだけにして、
/// どの端末から開いても同じものが見えるようにする（スマホでスキャンし、PCで仕上げられる）。
/// </summary>
public sealed class Desk : IDisposable
{
    private const int PreviewSide = 2400, ThumbSide = 520;

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, Converters = { new JsonStringEnumConverter() },
    };

    private readonly DeskOptions _o;
    private readonly ILogger _log;
    private readonly Lock _lock = new();
    private readonly List<Channel<string>> _listeners = [];
    // 600dpi の A4 は開くと1枚で約140MB になるので、大きな画像は1枚ずつ扱う
    private readonly SemaphoreSlim _heavy = new(1), _light = new(2);

    private DeskState _s;
    private ScannerInfo? _info;
    private ScannerStatus? _status;
    private string? _scannerError;
    private CancellationTokenSource? _scan;
    private List<ScanStep> _steps = [];
    private SavingProgress? _saving;
    private string _message = "";
    private IReadOnlyList<string> _lastFiles = [];

    public Desk(DeskOptions options, ILogger<Desk> log)
    {
        (_o, _log) = (options, log);
        Directory.CreateDirectory(_o.WorkDir);
        Directory.CreateDirectory(_o.ScansDir);
        _s = Load();
        // 途中で止まったときに残った画像を片づける
        var keep = _s.Pages.Select(p => p.Id).ToHashSet();
        foreach (var f in Directory.GetFiles(_o.WorkDir))
            if (!keep.Contains(Path.GetFileName(f).Split('.')[0])) File.Delete(f);
    }

    public string ScansDir => _o.ScansDir;
    private string DeskFile => Path.Combine(_o.DataDir, "desk.json");
    private string FullFile(string id) => Path.Combine(_o.WorkDir, id + ".full");
    private string SmallFile(string id) => Path.Combine(_o.WorkDir, id + ".small");

    private DeskState Load()
    {
        try
        {
            var s = JsonSerializer.Deserialize<DeskState>(File.ReadAllText(DeskFile), Json) ?? new DeskState();
            return s with { Pages = s.Pages.Where(p => File.Exists(FullFile(p.Id)) && File.Exists(SmallFile(p.Id))).ToList() };
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { return new DeskState(); }
        catch (JsonException e)
        {
            // 壊れた設定は消さずに脇へよけ、初期設定で始める
            _log.LogWarning(e, "desk.json を読めないので、初期設定で始めます");
            File.Copy(DeskFile, DeskFile + ".broken", true);
            return new DeskState();
        }
    }

    // ---- 状態と知らせ ----

    /// <summary>状態を変え、書き残し、開いている画面すべてに知らせる。</summary>
    private void Change(Func<DeskState, DeskState>? change = null, Action? also = null)
    {
        lock (_lock)
        {
            var old = _s;
            if (change != null) _s = change(_s);
            also?.Invoke();
            if (!ReferenceEquals(old, _s))
            {
                var tmp = DeskFile + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(_s, Json));
                File.Move(tmp, DeskFile, true);
            }
            var json = ViewJson();
            foreach (var l in _listeners) l.Writer.TryWrite(json);
        }
    }

    public async IAsyncEnumerable<string> Listen([System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        // 間に合わない画面には、最新の状態だけを渡す
        var ch = Channel.CreateBounded<string>(new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropOldest });
        lock (_lock) { _listeners.Add(ch); ch.Writer.TryWrite(ViewJson()); }
        _ = CheckScannerAsync();
        try { await foreach (var s in ch.Reader.ReadAllAsync(ct)) yield return s; }
        finally { lock (_lock) _listeners.Remove(ch); }
    }

    public string ViewJson()
    {
        lock (_lock)
        {
            return JsonSerializer.Serialize(new
            {
                Scanner = new
                {
                    Host = _o.ScannerHost, _info?.Name, Connected = _info != null && _scannerError == null, Error = _scannerError,
                    Busy = _status?.Busy ?? false, FeederLoaded = _status?.FeederLoaded ?? false,
                    Resolutions = _info == null ? null : new
                    {
                        Platen = _info.CapsFor(PaperSource.Platen, false)?.Resolutions,
                        Feeder = _info.CapsFor(PaperSource.Feeder, _s.Scan.Duplex)?.Resolutions,
                    },
                },
                _s.Scan, Summary = _s.Scan.Describe(), _s.Corrections, _s.CorrectionsOn, _s.SkipBlankPages, _s.NameTemplate, _s.KeepDays, _s.DownloadOnSave,
                Presets = _s.Presets.Select(p => new { p.Name, Detail = p.Scan.Describe(), Active = p.Scan == _s.Scan && p.Corrections == _s.Corrections }),
                Pages = _s.Pages.Select(p => new { p.Id, p.Label, p.Included, p.Turns, p.Corrections, V = ViewKey(p, _s.CorrectionsOn) }),
                Scanning = _scan != null, Steps = _steps.Select(x => new { x.Text, x.Mark }), Saving = _saving, _s.Saved, Message = _message, LastFiles = _lastFiles,
            }, Json);
        }
    }

    /// <summary>見た目が変わると変わる印。画像の URL に付け、変わっていない画像はブラウザに覚えさせる。</summary>
    private static string ViewKey(DeskPage p, bool on) => System.Convert.ToHexStringLower(
        SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize((object[])[p.Effective(on), p.AllTurns, p.Color], Json))).AsSpan(0, 6));

    // ---- スキャナー ----

    private readonly SemaphoreSlim _checking = new(1);

    public bool HasListeners { get { lock (_lock) return _listeners.Count > 0; } }

    /// <summary>つながるか、ADF に原稿があるかを確かめる。スキャン中は本体のじゃまをしない。</summary>
    public async Task CheckScannerAsync()
    {
        if (!await _checking.WaitAsync(0)) return;
        try
        {
            lock (_lock) if (_scan != null) return;
            var client = ScannerClient.ForHost(_o.ScannerHost);
            var info = _info ?? await client.GetInfoAsync();
            var status = await client.GetStatusAsync();
            if (info == _info && status == _status && _scannerError == null) return;
            Change(also: () => (_info, _status, _scannerError) = (info, status, null));
        }
        catch (ScanException e) { if (_scannerError != e.Message) Change(also: () => _scannerError = e.Message); }
        catch (Exception e)
        {
            _log.LogWarning(e, "スキャナーの状態を読めませんでした");
            Change(also: () => _scannerError = "スキャナーの状態を読めませんでした。");
        }
        finally { _checking.Release(); }
    }

    /// <param name="more">今のページの続きに足す。false なら新しい書類にする</param>
    public void StartScan(bool more)
    {
        CancellationTokenSource cts;
        lock (_lock)
        {
            if (_scan != null) throw new DeskException("スキャンしているところです。");
            if (_saving != null) throw new DeskException("保存が終わるまで待ってください。");
            cts = _scan = new CancellationTokenSource();
        }
        try
        {
            if (!more) Clear(force: true);
            Change(also: () => { _steps = []; _message = "スキャンしています…"; });
        }
        catch
        {
            lock (_lock) _scan = null;
            throw;
        }
        _ = Task.Run(() => ScanAsync(cts));
    }

    public void StopScan() { lock (_lock) _scan?.Cancel(); }

    private async Task ScanAsync(CancellationTokenSource cts)
    {
        DeskState s;
        lock (_lock) s = _s;
        int count = 0, blank = 0;
        string? front = null;
        string message;
        var ok = false;
        try
        {
            var client = ScannerClient.ForHost(_o.ScannerHost);
            if (_info == null)
            {
                Step("プリンターを確かめています…", null);
                var info = await client.GetInfoAsync(cts.Token);
                Change(also: () => (_info, _scannerError) = (info, null));
            }
            await foreach (var raw in client.ScanAsync(s.Scan, _info!, x => Step(x.Doing, x.Done), cts.Token))
            {
                Step($"{count + 1}ページ目のサイズと向きを調べています…", null);
                var page = await TakeInAsync(raw, s, front);
                if (!raw.IsBack) front = page.Analysis.PaperLabel;
                count++;
                if (!page.Included) blank++;
                Change(d => d with { Pages = [.. d.Pages, page], Saved = false });
            }
            FinishStep("✓", keep: false);
            ok = count > 0;
            message = !ok ? "ページが届きませんでした。原稿を確認してください。"
                : $"{count}ページをスキャンしました。" + (blank > 0 ? $"白紙の{blank}ページは保存から外しています。" : "");
        }
        catch (OperationCanceledException) { FinishStep("✕"); message = $"中止しました（{count}ページは残っています）。"; }
        catch (Exception e)
        {
            FinishStep("✕");
            if (e is not ScanException) _log.LogError(e, "スキャンに失敗しました");
            message = (e is ScanException or InvalidDataException ? e.Message : "スキャンの途中で失敗しました。")
                      + (count > 0 ? $"（届いた{count}ページは残っています）" : "");
        }
        Change(also: () =>
        {
            _steps.Add(new ScanStep(message, ok ? "✓" : "✕"));
            _message = message;
            _scan = null;
        });
        cts.Dispose();
        _ = CheckScannerAsync();
    }

    /// <summary>届いた画像を作業フォルダーに置き、傾きやサイズを調べる。</summary>
    private async Task<DeskPage> TakeInAsync(ScannedPage raw, DeskState s, string? front)
    {
        await _heavy.WaitAsync();
        try
        {
            var id = Guid.NewGuid().ToString("N");
            using var bmp = PageRenderer.Decode(raw.Data);
            var a = PageAnalyzer.Analyze(bmp, raw.Dpi, s.Scan.Paper, raw.FromFeeder, s.Scan.StandardSizes, raw.IsBack ? front : null);
            using var small = PageRenderer.Shrink(bmp, PreviewSide);
            await File.WriteAllBytesAsync(SmallFile(id), Jpeg(small, 95));
            await File.WriteAllBytesAsync(FullFile(id), raw.Data);
            return new DeskPage(id, raw.Dpi, raw.Dpi * (double)small.Width / bmp.Width, a, s.Scan.Color)
            {
                Corrections = s.Corrections, Included = !(s.SkipBlankPages && a.IsBlank),
            };
        }
        finally { _heavy.Release(); }
    }

    private void Step(string doing, string? done)
    {
        FinishStep("✓");
        Change(also: () =>
        {
            while (_steps.Count >= 7) _steps.RemoveAt(2); // 接続と開始は残し、古いページから消す
            _steps.Add(new ScanStep(doing, "…", done));
            _message = doing;
        });
    }

    /// <param name="keep">false なら、終わっていない最後の行を消す（もう原稿がなかったとき）</param>
    private void FinishStep(string mark, bool keep = true)
    {
        lock (_lock)
        {
            if (_steps.LastOrDefault() is not { Mark: "…" } last) return;
            _steps.RemoveAt(_steps.Count - 1);
            if (mark == "✓" && (!keep || last.Done == null)) return;
            _steps.Add(last with { Mark = mark, Text = mark == "✓" ? last.Done! : last.Text });
        }
    }

    // ---- 設定と補正 ----

    public void SetScan(ScanSettings scan) => Change(s => s with { Scan = Clean(scan) });

    public int KeepDays { get { lock (_lock) return _s.KeepDays; } }

    public void SetOutput(string? nameTemplate, bool? skipBlank, int? keepDays, bool? downloadOnSave) => Change(s => s with
    {
        NameTemplate = nameTemplate is null ? s.NameTemplate : nameTemplate.Length > 100 ? nameTemplate[..100] : nameTemplate,
        SkipBlankPages = skipBlank ?? s.SkipBlankPages,
        KeepDays = Math.Clamp(keepDays ?? s.KeepDays, 0, 3650), DownloadOnSave = downloadOnSave ?? s.DownloadOnSave,
    });

    /// <summary>全部のページと、次のスキャンに使う。</summary>
    public void SetCorrections(Corrections c)
    {
        c = Clean(c);
        Change(s => s with { Corrections = c, Pages = s.Pages.Select(p => p with { Corrections = c }).ToList(), Saved = s.Pages.Count == 0 && s.Saved });
    }

    public void SwitchCorrections(bool on) => Change(s => s with { CorrectionsOn = on, Saved = s.Pages.Count == 0 && s.Saved });

    private static ScanSettings Clean(ScanSettings s) => s with
    {
        PaperId = s.Paper.Id, Dpi = Math.Clamp(s.Dpi, 75, 1200),
        Source = Known(s.Source), Color = Known(s.Color), Format = Known(s.Format),
    };

    private static T Known<T>(T v) where T : struct, Enum => Enum.IsDefined(v) ? v : default;

    private static Corrections Clean(Corrections c) => c with
    {
        Whiten = Math.Clamp(c.Whiten, 0, 100), BleedThrough = Math.Clamp(c.BleedThrough, 0, 100), TextDarken = Math.Clamp(c.TextDarken, 0, 100),
        Brightness = Math.Clamp(c.Brightness, -100, 100), Contrast = Math.Clamp(c.Contrast, -100, 100),
    };

    // ---- 設定ボタン ----

    public void UsePreset(int i) => Change(s =>
    {
        var p = At(s.Presets, i);
        // すでにあるページの見た目は変えない。次のスキャンから使う
        return s with { Scan = p.Scan, Corrections = p.Corrections };
    });

    public void AddPreset(string? name) => Change(s =>
    {
        if (s.Presets.Count >= 20) throw new DeskException("設定ボタンは20個までです。");
        name = name?.Trim() ?? "";
        if (name.Length > 30) name = name[..30];
        return s with { Presets = [.. s.Presets, new Preset(name.Length == 0 ? $"設定{s.Presets.Count + 1}" : name, s.Scan, s.Corrections)] };
    });

    public void OverwritePreset(int i) => Change(s =>
    {
        var p = At(s.Presets, i);
        return s with { Presets = s.Presets.Select((x, n) => n == i ? new Preset(p.Name, s.Scan, s.Corrections) : x).ToList() };
    });

    public void RemovePreset(int i) => Change(s => { At(s.Presets, i); return s with { Presets = s.Presets.Where((_, n) => n != i).ToList() }; });

    private static Preset At(IReadOnlyList<Preset> list, int i) =>
        i >= 0 && i < list.Count ? list[i] : throw new DeskException("その設定ボタンは、もうありません。");

    // ---- ページ ----

    private static DeskPage Find(DeskState s, string id) =>
        s.Pages.FirstOrDefault(p => p.Id == id) ?? throw new DeskException("そのページは、もうありません。");

    public void EditPage(string id, int turnBy = 0, bool? included = null, Corrections? corrections = null) => Change(s =>
    {
        var old = Find(s, id);
        var page = old with
        {
            Turns = (old.Turns + turnBy % 4 + 4) % 4, Included = included ?? old.Included,
            Corrections = corrections == null ? old.Corrections : Clean(corrections),
        };
        return s with { Pages = s.Pages.Select(p => p.Id == id ? page : p).ToList(), Saved = false };
    });

    /// <param name="to">移したあとの位置（0から）</param>
    public void MovePage(string id, int to) => Change(s =>
    {
        var page = Find(s, id);
        var pages = s.Pages.Where(p => p != page).ToList();
        pages.Insert(Math.Clamp(to, 0, pages.Count), page);
        return s with { Pages = pages, Saved = false };
    });

    public void DeletePage(string id)
    {
        lock (_lock) if (_saving != null) throw new DeskException("保存が終わるまで待ってください。");
        Change(s => { Find(s, id); var rest = s.Pages.Where(p => p.Id != id).ToList(); return s with { Pages = rest, Saved = rest.Count == 0 }; });
        DeleteWork(id);
    }

    public void Clear() => Clear(force: false);

    private void Clear(bool force)
    {
        List<string> ids;
        lock (_lock)
        {
            if (!force && (_scan != null || _saving != null)) throw new DeskException("スキャンや保存が終わるまで待ってください。");
            ids = _s.Pages.Select(p => p.Id).ToList();
            Change(s => s with { Pages = [], Saved = true }, () => { _message = ""; _steps = []; _lastFiles = []; });
        }
        ids.ForEach(DeleteWork);
    }

    private void DeleteWork(string id)
    {
        foreach (var f in new[] { FullFile(id), SmallFile(id) })
            try { File.Delete(f); } catch (IOException e) { _log.LogWarning(e, "作業中の画像を消せませんでした"); }
    }

    // ---- 画像 ----

    /// <returns>画像と、今の見た目の印</returns>
    public async Task<(byte[] Data, string Key)> ImageAsync(string id, string kind, CancellationToken ct)
    {
        DeskPage p; bool on;
        lock (_lock) (p, on) = (Find(_s, id), _s.CorrectionsOn);
        var key = ViewKey(p, on);
        await _light.WaitAsync(ct);
        try
        {
            return (await Task.Run(() =>
            {
                using var src = LoadSmall(id);
                var c = p.Effective(on);
                if (kind == "before") { using var b = PageRenderer.RenderOriginal(src, p.Analysis, c, p.AllTurns); return Jpeg(b, 85); }
                if (kind == "after") { using var a = PageRenderer.Render(src, p.SmallDpi, p.Analysis, c, p.Color, p.AllTurns); return Jpeg(a, 90); }
                using var small = PageRenderer.Shrink(src, ThumbSide);
                using var t = PageRenderer.Render(small, p.SmallDpi * small.Width / src.Width, p.Analysis, c, p.Color, p.AllTurns);
                return Jpeg(t, 85);
            }, ct), key);
        }
        finally { _light.Release(); }
    }

    /// <summary>4つの仕上がりを横に並べた1枚の見本。ページがなければ例の紙で作る。</summary>
    public async Task<byte[]> LooksAsync(string? id, CancellationToken ct)
    {
        DeskPage? p;
        lock (_lock) p = id == null ? null : Find(_s, id);
        await _light.WaitAsync(ct);
        try
        {
            return await Task.Run(() =>
            {
                IReadOnlyList<SKBitmap> looks;
                if (p == null) looks = LookSamples.RenderExample();
                else { using var src = LoadSmall(p.Id); looks = LookSamples.Render(src, p.SmallDpi, p.Analysis, p.Corrections, p.Color, p.AllTurns); }
                using var all = new SKBitmap(new SKImageInfo(LookSamples.Width * looks.Count, LookSamples.Height, SKColorType.Bgra8888, SKAlphaType.Opaque));
                using (var canvas = new SKCanvas(all))
                    for (var i = 0; i < looks.Count; i++)
                        using (looks[i]) canvas.DrawBitmap(looks[i], i * LookSamples.Width, 0);
                return Jpeg(all, 85);
            }, ct);
        }
        finally { _light.Release(); }
    }

    private SKBitmap LoadSmall(string id)
    {
        try { return PageRenderer.Decode(File.ReadAllBytes(SmallFile(id))); }
        catch (FileNotFoundException) { throw new DeskException("そのページは、もうありません。"); }
    }

    private static byte[] Jpeg(SKBitmap b, int quality)
    {
        using var data = b.Encode(SKEncodedImageFormat.Jpeg, quality);
        return data.ToArray();
    }

    // ---- 保存 ----

    public async Task<IReadOnlyList<string>> SaveAsync()
    {
        DeskState s;
        List<DeskPage> pages;
        lock (_lock)
        {
            if (_scan != null) throw new DeskException("スキャンが終わるまで待ってください。");
            if (_saving != null) throw new DeskException("保存しているところです。");
            s = _s;
            pages = s.Pages.Where(p => p.Included).ToList();
            if (pages.Count == 0) throw new DeskException("保存するページがありません。");
            _saving = new SavingProgress(0, pages.Count);
        }
        await _heavy.WaitAsync();
        try
        {
            Change(also: () => _message = "保存しています…");
            var export = pages.Select(p => new ExportPage(() =>
            {
                using var o = PageRenderer.Decode(File.ReadAllBytes(FullFile(p.Id)));
                return PageRenderer.Render(o, p.Dpi, p.Analysis, p.Effective(s.CorrectionsOn), p.Color, p.AllTurns);
            }, p.Dpi, p.Color)).ToList();
            var progress = new Now(n => Change(also: () => _saving = new SavingProgress(n, pages.Count)));
            // 「.」で始まる名前は一覧に出ないので、頭の点を外す
            var name = PageExporter.ExpandName(s.NameTemplate, DateTime.Now).TrimStart('.');
            var files = await Task.Run(() => PageExporter.Save(export, _o.ScansDir, name.Length == 0 ? "スキャン" : name, s.Scan.Format, progress));
            var names = files.Select(f => Path.GetFileName(f)).ToList();
            Change(
                // 保存している間に直したページがあれば、保存済みにはしない
                now => now with { Saved = now.Pages.SequenceEqual(s.Pages) && now.CorrectionsOn == s.CorrectionsOn },
                () => { _saving = null; _lastFiles = names; _message = names.Count == 1 ? $"保存しました: {names[0]}" : $"{names.Count}個のファイルを保存しました。"; });
            return names;
        }
        catch (Exception e)
        {
            _log.LogError(e, "保存に失敗しました");
            Change(also: () => { _saving = null; _message = "保存できませんでした。サーバーの空き容量を確認してください。"; });
            throw new DeskException("保存できませんでした。サーバーの空き容量を確認してください。");
        }
        finally { _heavy.Release(); }
    }

    private sealed class Now(Action<int> report) : IProgress<int> { public void Report(int value) => report(value); }

    public void Dispose() { lock (_lock) _scan?.Cancel(); }
}

/// <summary>画面を開いている間だけ、スキャナーの状態を見に行く。</summary>
public sealed class ScannerWatch(Desk desk) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(20));
        while (await timer.WaitForNextTickAsync(ct))
            if (desk.HasListeners) await desk.CheckScannerAsync();
    }
}
