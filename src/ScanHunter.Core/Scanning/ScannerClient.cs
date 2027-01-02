using NAPS2.Escl;
using NAPS2.Escl.Client;

namespace ScanHunter.Core.Scanning;

public sealed class ScanException(string message, Exception? inner = null) : Exception(message, inner);

public sealed record FoundScanner(string Name, string Host, int Port, string RootUrl)
{
    public string Address => Port == 80 ? Host : $"{Host}:{Port}";
}

/// <summary>読み取り元（原稿台・ADF片面・ADF両面）ごとに選べる範囲。長さは 1/300 インチ。</summary>
public sealed record SourceCaps(int MaxWidth, int MaxHeight, IReadOnlyList<int> Resolutions);

public sealed record ScannerInfo(string Name, SourceCaps? Platen, SourceCaps? Feeder, SourceCaps? Duplex)
{
    public SourceCaps? CapsFor(PaperSource source, bool duplex) => source switch
    {
        PaperSource.Platen => Platen,
        PaperSource.Feeder => duplex ? Duplex ?? Feeder : Feeder,
        _ => Platen ?? Feeder,
    };

    public IReadOnlyList<int> AllResolutions =>
        new[] { Platen, Feeder, Duplex }.OfType<SourceCaps>()
            .SelectMany(c => c.Resolutions).Distinct().Order().ToList();
}

/// <summary>スキャナーから届いた1ページ。Data は本体が作った画像そのまま（補正なし）。</summary>
/// <summary>スキャンの進み具合。</summary>
/// <param name="Doing">している間の文</param>
/// <param name="Done">終わったときの文</param>
public sealed record ScanStage(string Doing, string Done);

public sealed record ScannedPage(byte[] Data, string ContentType, int Dpi, bool IsBack, bool FromFeeder);

/// <param name="Busy">ほかのスキャンや印刷で使っている</param>
/// <param name="FeederLoaded">ADF に原稿がある</param>
public sealed record ScannerStatus(bool Busy, bool FeederLoaded);

/// <summary>LAN 経由の標準方式 eSCL でスキャンする。メーカーのドライバーは要らない。</summary>
public sealed class ScannerClient(Uri baseUri)
{
    private const int UnitsPerInch = 300;

    /// <summary>1回のスキャンで受け取る上限。ふつうの使い方では届かない大きさにしてある</summary>
    internal int MaxPages { get; init; } = 500;
    internal long MaxPageBytes { get; init; } = 200L << 20;
    internal long MaxTotalBytes { get; init; } = 4L << 30;

    public Uri BaseUri { get; } = baseUri;

    public static ScannerClient ForHost(string host)
    {
        host = host.Trim();
        if (host.Length == 0) throw new ScanException("スキャナーのIPアドレスを入れてください。");
        if (!host.Contains("://")) host = "http://" + host;
        if (!Uri.TryCreate(host, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
            throw new ScanException("スキャナーのIPアドレスの形が正しくありません。");
        if (uri.AbsolutePath is "/" or "") uri = new Uri(uri, "/eSCL");
        return new ScannerClient(uri);
    }

    public static ScannerClient For(FoundScanner s) =>
        new(new UriBuilder("http", s.Host, s.Port, s.RootUrl.Trim('/')).Uri);

    /// <summary>同じ LAN にある eSCL 対応スキャナーを探す。</summary>
    public static async Task<IReadOnlyList<FoundScanner>> DiscoverAsync(TimeSpan duration, CancellationToken ct = default)
    {
        var found = new Dictionary<string, FoundScanner>();
        try
        {
            using (var locator = new EsclServiceLocator(s =>
                   {
                       var ip = s.IpV4 ?? s.RemoteEndpoint;
                       if (ip == null || s.Port <= 0) return;
                       var name = string.IsNullOrWhiteSpace(s.ScannerName) ? s.Host ?? ip.ToString() : s.ScannerName;
                       lock (found)
                           found[$"{ip}:{s.Port}"] = new FoundScanner(name, ip.ToString(), s.Port, s.RootUrl ?? "eSCL");
                   }))
            {
                locator.Start();
                await Task.Delay(duration, ct);
            }
        }
        catch (System.Net.Sockets.SocketException e)
        {
            throw new ScanException("LANの中を探せませんでした。IPアドレスを入れてください。", e);
        }
        lock (found) return found.Values.OrderBy(f => f.Name).ToList();
    }

    private EsclClient NewClient(CancellationToken ct) => new(BaseUri)
    {
        CancelToken = ct,
        SecurityPolicy = BaseUri.Scheme == "https" ? EsclSecurityPolicy.ClientRequireTrustedCertificate : EsclSecurityPolicy.None,
    };

    public async Task<ScannerInfo> GetInfoAsync(CancellationToken ct = default)
    {
        EsclCapabilities caps;
        try { caps = await Guard(() => NewClient(ct).GetCapabilities(), ct); }
        catch (ScanException e) when (e.InnerException is HttpRequestException { StatusCode: null } or OperationCanceledException && !IsCertificateError(e.InnerException))
        {
            // スリープ中の本体は最初の呼びかけに間に合わないことがあるので、1回だけやり直す
            await Task.Delay(1000, ct);
            caps = await Guard(() => NewClient(ct).GetCapabilities(), ct);
        }
        return new ScannerInfo(
            caps.MakeAndModel ?? BaseUri.Host,
            Convert(caps.PlatenCaps), Convert(caps.AdfSimplexCaps), Convert(caps.AdfDuplexCaps));
    }

    public async Task<ScannerStatus> GetStatusAsync(CancellationToken ct = default)
    {
        var s = await Guard(() => NewClient(ct).GetStatus(), ct);
        return new ScannerStatus(s.State == EsclScannerState.Processing, s.AdfState == EsclAdfState.ScannerAdfLoaded);
    }

    private static SourceCaps? Convert(EsclInputCaps? c)
    {
        if (c?.MaxWidth is not > 0 || c.MaxHeight is not > 0) return null;
        var res = new SortedSet<int>();
        foreach (var p in c.SettingProfiles)
        {
            foreach (var d in p.DiscreteResolutions.Where(d => d.XResolution == d.YResolution)) res.Add(d.XResolution);
            if (p.XResolutionRange is { } r)
                foreach (var dpi in new[] { 75, 100, 150, 200, 300, 400, 600, 1200 })
                    if (dpi >= r.Min && dpi <= r.Max && (r.Step <= 1 || (dpi - r.Min) % r.Step == 0)) res.Add(dpi);
        }
        res.RemoveWhere(r => r is < 50 or > 2400);
        if (res.Count == 0) res.Add(300);
        return new SourceCaps(c.MaxWidth.Value, c.MaxHeight.Value, res.ToList());
    }

    /// <summary>不具合を調べるときに見る、本体の応答そのまま。</summary>
    public async Task<string> GetRawCapabilitiesAsync(CancellationToken ct = default)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15), MaxResponseContentBufferSize = 4 << 20 };
        return await Guard(() => http.GetStringAsync(BaseUri.ToString().TrimEnd('/') + "/ScannerCapabilities", ct), ct);
    }

    /// <summary>スキャンして、届いたページから順に渡す。</summary>
    public async IAsyncEnumerable<ScannedPage> ScanAsync(
        ScanSettings settings, ScannerInfo info, Action<ScanStage>? progress = null,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
    {
        var client = NewClient(ct);
        progress?.Invoke(new("プリンターに接続しています…", $"{info.Name} に接続しました"));
        var status = await Guard(() => client.GetStatus(), ct);
        if (status.State == EsclScannerState.Processing) throw new ScanException("スキャナーが使用中です。終わってからもう一度押してください。");
        if (status.State is EsclScannerState.Stopped or EsclScannerState.Down)
            throw new ScanException("スキャナーが止まっています。本体の画面を確認してください。");

        var feeder = settings.Source switch
        {
            PaperSource.Feeder => true,
            PaperSource.Platen => false,
            _ => info.Platen == null || (info.Feeder != null && status.AdfState == EsclAdfState.ScannerAdfLoaded),
        };
        if (feeder && status.AdfState == EsclAdfState.ScannerAdfEmpty)
            throw new ScanException("ADF（自動給紙）に原稿がありません。");
        ThrowIfAdfError(status.AdfState);

        var duplex = feeder && settings.Duplex && info.Duplex != null;
        var caps = info.CapsFor(feeder ? PaperSource.Feeder : PaperSource.Platen, duplex)
                   ?? throw new ScanException(feeder ? "この機種ではADFを使えません。" : "この機種では原稿台を使えません。");
        var request = BuildRequest(settings, caps, feeder, duplex);

        var how = feeder ? $"ADF・{(duplex ? "両面" : "片面")}" : "原稿台";
        progress?.Invoke(new($"スキャンを始めています…（{how}・{request.XResolution}dpi）", $"スキャンを始めました（{how}・{request.XResolution}dpi）"));
        var job = await Guard(() => client.CreateScanJob(request), ct);
        var finished = false;
        long total = 0;
        try
        {
            for (var i = 0; ; i++)
            {
                if (i >= MaxPages) throw new ScanException($"{MaxPages}ページを超えたので、スキャンを止めました。");
                // ADF に何枚あるかは、終わるまで分からない
                var what = !feeder ? "原稿台" : !duplex ? $"ADF {i + 1}枚目" : $"ADF {i / 2 + 1}枚目の{(i % 2 == 0 ? "表" : "裏")}";
                progress?.Invoke(new($"{what}を読み取っています…", $"{what}を読み取りました"));
                var doc = await Guard(() => client.NextDocument(job), ct);
                if (doc?.Data is not { Length: > 0 }) break;
                total += doc.Data.Length;
                if (doc.Data.Length > MaxPageBytes || total > MaxTotalBytes) throw new ScanException("届いたデータが大きすぎるので、スキャンを止めました。");
                yield return new ScannedPage(doc.Data, doc.ContentType ?? "image/jpeg", request.XResolution, duplex && i % 2 == 1, feeder);
                if (!feeder) break;
            }
            if (feeder)
            {
                // 紙づまりでも「次のページなし」で終わる機種があるので、最後に状態を見る
                var end = await Guard(() => client.GetStatus(), ct);
                ThrowIfAdfError(end.AdfState);
            }
            finished = true;
        }
        finally
        {
            if (!finished) await TryCancel(job);
        }
    }

    internal static EsclScanSettings BuildRequest(ScanSettings s, SourceCaps caps, bool feeder, bool duplex)
    {
        var paper = s.Paper;
        int w = caps.MaxWidth, h = caps.MaxHeight;
        if (paper.WidthMm > 0)
        {
            // ADF は横の開始位置を指定できない機種がある（GX7130 も）。全幅で読み、あとから中央を切り抜く
            if (!feeder) w = Math.Min(w, ToUnits(paper.WidthMm));
            h = Math.Min(h, ToUnits(paper.HeightMm));
        }
        // 選んだ解像度が使えなければ、足りるなかで一番低いもの。なければ最大
        var dpi = caps.Resolutions.Contains(s.Dpi) ? s.Dpi
            : caps.Resolutions.Where(r => r > s.Dpi).DefaultIfEmpty(caps.Resolutions.Max()).Min();
        return new EsclScanSettings
        {
            Width = w,
            Height = h,
            XOffset = 0,
            YOffset = 0,
            InputSource = feeder ? EsclInputSource.Feeder : EsclInputSource.Platen,
            Duplex = duplex,
            XResolution = dpi,
            YResolution = dpi,
            // 白黒は階調を残して受け取り、2値化は補正のあとにアプリ側で行う
            ColorMode = s.Color is ColorChoice.Gray or ColorChoice.BlackWhite ? EsclColorMode.Grayscale8 : EsclColorMode.RGB24,
            DocumentFormat = "image/jpeg",
        };
    }

    private static int ToUnits(double mm) => (int)Math.Round(mm / 25.4 * UnitsPerInch);

    private static void ThrowIfAdfError(EsclAdfState state)
    {
        var msg = state switch
        {
            EsclAdfState.ScannerAdfJam => "ADFで紙がつまりました。取り除いてから、残りをスキャンしてください。",
            EsclAdfState.ScannerAdfMispick => "ADFが紙を送れませんでした。紙をそろえて置き直してください。",
            EsclAdfState.ScannerAdfHatchOpen => "ADFのカバーが開いています。",
            EsclAdfState.ScannerAdfMultipickDetected => "ADFで紙が重なって送られました。最後のページを確認してください。",
            EsclAdfState.ScannerAdfDuplexPageTooShort => "両面スキャンには紙が短すぎます。片面か原稿台を使ってください。",
            EsclAdfState.ScannerAdfDuplexPageTooLong => "両面スキャンには紙が長すぎます。片面か原稿台を使ってください。",
            EsclAdfState.ScannerAdfInputTrayFailed or EsclAdfState.ScannerAdfInputTrayOverloaded => "ADFの原稿トレイを確認してください。",
            _ => null,
        };
        if (msg != null) throw new ScanException(msg);
    }

    private async Task TryCancel(EsclJob job)
    {
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await NewClient(cts.Token).CancelJob(job);
        }
        catch (Exception)
        {
            // 取り消しは届かなくても、本体側の時間切れで終わる
        }
    }

    private static async Task<T> Guard<T>(Func<Task<T>> action, CancellationToken ct)
    {
        try { return await action(); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (HttpRequestException e) when (e.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            throw new ScanException("この機器はeSCL（標準のスキャン方式）に応答しませんでした。", e);
        }
        catch (HttpRequestException e) when (e.StatusCode is { } code)
        {
            throw new ScanException($"スキャナーが要求を受け付けませんでした（HTTP {(int)code}）。", e);
        }
        catch (Exception e) when (IsCertificateError(e))
        {
            throw new ScanException("スキャナーの証明書を確かめられないので、つなぎませんでした。https:// を付けずに、IPアドレスだけを入れてください。", e);
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException or IOException)
        {
            throw new ScanException("スキャナーにつながりません。電源とIPアドレスを確認してください。", e);
        }
        catch (Exception e)
        {
            // 応答の形がおかしいときの失敗は、XML・数字・空の応答などで種類がばらばらなので、まとめて受ける
            throw new ScanException("スキャナーからの応答を読めませんでした。もう一度試してください。", e);
        }
    }

    private static bool IsCertificateError(Exception? e) =>
        e is HttpRequestException && (e.InnerException ?? e).GetBaseException() is System.Security.Authentication.AuthenticationException;
}
