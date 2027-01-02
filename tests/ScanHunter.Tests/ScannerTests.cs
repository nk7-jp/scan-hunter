using NAPS2.Escl;
using ScanHunter.Core.Scanning;
using SkiaSharp;

namespace ScanHunter.Tests;

public class ScannerTests
{
    private static byte[] Page(byte shade)
    {
        using var b = TestPages.New(50, 50, 75, new SKColor(shade, shade, shade));
        return TestPages.Jpeg(b);
    }

    private static async Task<List<ScannedPage>> Scan(ScannerClient c, ScanSettings s)
    {
        var info = await c.GetInfoAsync();
        var list = new List<ScannedPage>();
        await foreach (var p in c.ScanAsync(s, info)) list.Add(p);
        return list;
    }

    private static string? Req(FakeScanner f, string name) => FakeScanner.Value(f.Requests[^1], name);

    [Theory]
    [InlineData("ScannerAdfLoaded", "Feeder", 2)]
    [InlineData("ScannerAdfEmpty", "Platen", 1)]
    public async Task 自動ならADFに紙があるときだけADFを使う(string state, string source, int count)
    {
        using var f = new FakeScanner(Page(250), Page(200)) { AdfState = state };
        var got = await Scan(ScannerClient.ForHost(f.Host), new ScanSettings());
        Assert.Equal(source, Req(f, "InputSource"));
        Assert.Equal(count, got.Count);
    }

    [Fact]
    public async Task ADFが空ならスキャンを始めない()
    {
        using var f = new FakeScanner(Page(250)) { AdfState = "ScannerAdfEmpty" };
        var e = await Assert.ThrowsAsync<ScanException>(() => Scan(ScannerClient.ForHost(f.Host), new ScanSettings { Source = PaperSource.Feeder }));
        Assert.Contains("原稿がありません", e.Message);
        Assert.Empty(f.Requests);
    }

    [Fact]
    public async Task 紙づまりは終わったように見えても知らせる()
    {
        using var f = new FakeScanner(Page(250), Page(200)) { AdfStateAfterScan = "ScannerAdfJam" };
        var c = ScannerClient.ForHost(f.Host);
        var info = await c.GetInfoAsync();
        var got = 0;
        var e = await Assert.ThrowsAsync<ScanException>(async () => { await foreach (var _ in c.ScanAsync(new ScanSettings(), info)) got++; });
        Assert.Contains("つまりました", e.Message);
        Assert.Equal(2, got);
    }

    [Fact]
    public async Task 途中でやめると本体にも取り消しを送る()
    {
        using var f = new FakeScanner(Page(250), Page(200), Page(150));
        var c = ScannerClient.ForHost(f.Host);
        await foreach (var _ in c.ScanAsync(new ScanSettings(), await c.GetInfoAsync())) break;
        Assert.True(f.Cancelled);
    }

    [Fact]
    public async Task 能力を読み取る()
    {
        using var f = new FakeScanner(Page(200));
        var info = await ScannerClient.ForHost(f.Host).GetInfoAsync();
        Assert.Equal("Canon GX7100 series", info.Name);
        Assert.Equal(1200, info.Platen!.Resolutions.Max());
        Assert.Equal(600, info.Duplex!.Resolutions.Max());
        Assert.Equal(4200, info.Duplex.MaxHeight);
    }

    [Fact]
    public async Task ADF両面は届いた画像をそのまま順に受け取る()
    {
        byte[][] pages = [Page(250), Page(200), Page(150), Page(100)];
        using var f = new FakeScanner(pages);
        var got = await Scan(ScannerClient.ForHost(f.Host), new ScanSettings { Source = PaperSource.Feeder });
        Assert.Equal(pages, got.Select(p => p.Data));
        Assert.Equal([false, true, false, true], got.Select(p => p.IsBack));
        Assert.Equal(("true", "2550", "4200", "0"), (Req(f, "Duplex"), Req(f, "Width"), Req(f, "Height"), Req(f, "XOffset")));
    }

    [Fact]
    public async Task 原稿台は1枚で終わる()
    {
        using var f = new FakeScanner(Page(250), Page(200));
        var got = await Scan(ScannerClient.ForHost(f.Host), new ScanSettings { Source = PaperSource.Platen, PaperId = "a5" });
        Assert.Single(got);
        Assert.Equal(("1748", "2480"), (Req(f, "Width"), Req(f, "Height")));
    }

    [Fact]
    public void ADFでは小さい紙でも全幅で読み_横の位置を指定しない()
    {
        var caps = new SourceCaps(2550, 4200, [75, 100, 150, 200, 300, 600]);
        var r = ScannerClient.BuildRequest(new ScanSettings { PaperId = "b5", Dpi = 1200, Color = ColorChoice.BlackWhite }, caps, true, true);
        Assert.Equal((2550, 0, 3035), (r.Width, r.XOffset, r.Height));
        Assert.Equal(600, r.XResolution);
        Assert.Equal(EsclColorMode.Grayscale8, r.ColorMode);
        Assert.Equal(600, ScannerClient.BuildRequest(new ScanSettings { Dpi = 400 }, caps, true, true).XResolution);
    }

    [Fact]
    public async Task つながらないときは日本語で伝える()
    {
        var e = await Assert.ThrowsAsync<ScanException>(() => ScannerClient.ForHost("127.0.0.1:1").GetInfoAsync());
        Assert.Contains("つながりません", e.Message);
    }

    [Theory]
    [InlineData(2, 1000, 2, "2ページを超えた")]
    [InlineData(500, 1, 0, "大きすぎる")]
    public async Task 届きすぎたら止めて_本体にも取り消しを送る(int pages, int kilobytes, int count, string message)
    {
        using var f = new FakeScanner(Page(250), Page(200), Page(150));
        var c = new ScannerClient(ScannerClient.ForHost(f.Host).BaseUri) { MaxPages = pages, MaxTotalBytes = kilobytes * 1000 / 10 };
        var info = await c.GetInfoAsync();
        var got = 0;
        var e = await Assert.ThrowsAsync<ScanException>(async () => { await foreach (var _ in c.ScanAsync(new ScanSettings(), info)) got++; });
        Assert.Contains(message, e.Message);
        Assert.Equal(count, got);
        Assert.True(f.Cancelled);
    }

    [Theory]
    [InlineData("1000000000")]
    [InlineData("1")]
    public async Task ありえない解像度は使わない(string dpi)
    {
        using var f = new FakeScanner(Page(250)) { EditCapabilities = s => System.Text.RegularExpressions.Regex.Replace(s, @"(?<=[XY]Resolution>)\d+", dpi) };
        Assert.Equal([300], (await ScannerClient.ForHost(f.Host).GetInfoAsync()).AllResolutions);
    }

    [Theory]
    [InlineData("<html>")]
    [InlineData("")]
    [InlineData("<a/>")]
    public async Task 読めない応答は日本語で伝える(string body)
    {
        using var f = new FakeScanner(Page(250)) { EditCapabilities = _ => body };
        var e = await Assert.ThrowsAsync<ScanException>(() => ScannerClient.ForHost(f.Host).GetInfoAsync());
        Assert.Contains("応答を読めませんでした", e.Message);
    }

    [Fact]
    public async Task 確かめられない証明書の相手にはつながない()
    {
        using var key = System.Security.Cryptography.RSA.Create(2048);
        using var made = new System.Security.Cryptography.X509Certificates.CertificateRequest("CN=scanner", key,
            System.Security.Cryptography.HashAlgorithmName.SHA256, System.Security.Cryptography.RSASignaturePadding.Pkcs1)
            .CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        // Windows は、鍵をファイルに持つ証明書でないとサーバーに使えない
        using var cert = System.Security.Cryptography.X509Certificates.X509CertificateLoader.LoadPkcs12(
            made.Export(System.Security.Cryptography.X509Certificates.X509ContentType.Pfx), null);
        using var l = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        l.Start();
        var completed = 0;
        _ = Task.Run(async () =>
        {
            while (true)
            {
                try
                {
                    using var c = await l.AcceptTcpClientAsync();
                    await using var tls = new System.Net.Security.SslStream(c.GetStream());
                    await tls.AuthenticateAsServerAsync(cert);
                    if (await tls.ReadAsync(new byte[1]) > 0) Interlocked.Increment(ref completed);
                }
                catch (ObjectDisposedException) { return; }
                catch (System.Net.Sockets.SocketException) { return; }
                catch (Exception) { } // 相手が断った
            }
        });
        var client = ScannerClient.ForHost($"https://127.0.0.1:{((System.Net.IPEndPoint)l.LocalEndpoint).Port}");
        Assert.Contains("証明書", (await Assert.ThrowsAsync<ScanException>(() => client.GetInfoAsync())).Message);
        Assert.Contains("証明書", (await Assert.ThrowsAsync<ScanException>(() => client.GetRawCapabilitiesAsync())).Message);
        Assert.Equal(0, completed); // 要求は1つも送っていない
    }

    [Fact]
    public void 設定の中身を文字にする() => Assert.Equal("A4・両面・カラー・600dpi・PDF",
        new ScanSettings { PaperId = "a4", Color = ColorChoice.Color }.Describe());
}
