using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ScanHunter.Web;
using SkiaSharp;

namespace ScanHunter.Tests;

/// <summary>webscan を実際に立ち上げ、ブラウザと同じ呼び方で確かめる。</summary>
public sealed class WebTests : IAsyncLifetime
{
    private readonly string _data = Directory.CreateTempSubdirectory("webscan-test-").FullName;
    private FakeScanner _scanner = null!;
    private WebApplication _app = null!;
    private HttpClient _http = null!;

    public async Task InitializeAsync()
    {
        _scanner = new FakeScanner(Page("ONE"), Page(null), Page("TWO"));
        await StartAsync();
    }

    private async Task StartAsync()
    {
        _app = WebApp.Build([$"--urls=http://127.0.0.1:0", $"--WEBSCAN_SCANNER={_scanner.Host}", $"--WEBSCAN_DATA={_data}", "--Logging:LogLevel:Default=Warning"]);
        await _app.StartAsync();
        _http = new HttpClient { BaseAddress = new Uri(_app.Urls.First() + "/api/") };
        _http.DefaultRequestHeaders.Add("X-Webscan", "1");
    }

    private async Task StopAsync() { _http.Dispose(); await _app.StopAsync(); await _app.DisposeAsync(); }

    public async Task DisposeAsync()
    {
        await StopAsync();
        _scanner.Dispose();
        Directory.Delete(_data, true);
    }

    private static byte[] Page(string? text)
    {
        using var b = TestPages.New(210, 297, 100, new SKColor(250, 250, 250));
        if (text != null)
            for (var y = 30; y < 250; y += 12) TestPages.Text(b, new SKRect(25, y, 180, y + 5), 100, new SKColor(40, 40, 40));
        using var d = b.Encode(SKEncodedImageFormat.Jpeg, 90);
        return d.ToArray();
    }

    private async Task<JsonElement> StateAsync() => await _http.GetFromJsonAsync<JsonElement>("state");

    private async Task<JsonElement> WaitAsync(Func<JsonElement, bool> until)
    {
        for (var i = 0; i < 300; i++)
        {
            var s = await StateAsync();
            if (until(s)) return s;
            await Task.Delay(100);
        }
        throw new TimeoutException((await StateAsync()).GetRawText());
    }

    private async Task<JsonElement> ScanAsync(bool more = false, string adf = "ScannerAdfLoaded")
    {
        _scanner.AdfState = adf;
        (await _http.PutAsJsonAsync("scan-settings", new { paperId = "a4", source = "Feeder", duplex = false, dpi = 100, color = "Auto", format = "Pdf" })).EnsureSuccessStatusCode();
        (await _http.PostAsJsonAsync("scan", new { more })).EnsureSuccessStatusCode();
        return await WaitAsync(s => !s.GetProperty("scanning").GetBoolean());
    }

    private static string[] Ids(JsonElement s) => s.GetProperty("pages").EnumerateArray().Select(p => p.GetProperty("id").GetString()!).ToArray();

    [Fact]
    public async Task スキャンして直して保存しダウンロードできる()
    {
        var s = await ScanAsync();
        Assert.Equal("3ページをスキャンしました。白紙の1ページは保存から外しています。", s.GetProperty("message").GetString());
        var ids = Ids(s);
        Assert.Equal([true, false, true], s.GetProperty("pages").EnumerateArray().Select(p => p.GetProperty("included").GetBoolean()));

        // 向きを変えると、画像の印も変わる
        var before = s.GetProperty("pages")[0].GetProperty("v").GetString();
        (await _http.PatchAsJsonAsync($"pages/{ids[0]}", new { turnBy = -1 })).EnsureSuccessStatusCode();
        (await _http.PostAsJsonAsync($"pages/{ids[2]}/move", new { to = 0 })).EnsureSuccessStatusCode();
        s = await StateAsync();
        Assert.Equal([ids[2], ids[0], ids[1]], Ids(s));
        var key = s.GetProperty("pages")[1].GetProperty("v").GetString();
        Assert.NotEqual(before, key);

        using var img = await _http.GetAsync($"pages/{ids[0]}/after?v={key}");
        Assert.Contains("immutable", img.Headers.CacheControl!.ToString());
        using var bmp = SKBitmap.Decode(await img.Content.ReadAsByteArrayAsync());
        Assert.True(bmp.Width > bmp.Height);
        using var old = await _http.GetAsync($"pages/{ids[0]}/after?v={before}");
        Assert.True(old.Headers.CacheControl!.NoStore);

        (await _http.PutAsJsonAsync("output", new { nameTemplate = "../見積/A" })).EnsureSuccessStatusCode();
        var saved = await (await _http.PostAsync("save", null)).Content.ReadFromJsonAsync<JsonElement>();
        var name = saved.GetProperty("files")[0].GetString()!;
        Assert.Equal("_見積_A.pdf", name);
        Assert.True(File.Exists(Path.Combine(_data, "scans", name)));
        Assert.True((await StateAsync()).GetProperty("saved").GetBoolean());

        using var pdf = await _http.GetAsync($"files/{Uri.EscapeDataString(name)}?download=true");
        Assert.Equal("application/pdf", pdf.Content.Headers.ContentType!.MediaType);
        Assert.Equal("attachment", pdf.Content.Headers.ContentDisposition!.DispositionType);
        Assert.StartsWith("%PDF", await pdf.Content.ReadAsStringAsync());
        var list = await _http.GetFromJsonAsync<JsonElement>("files");
        Assert.Equal(name, Assert.Single(list.EnumerateArray()).GetProperty("name").GetString());

        using var zip = new System.IO.Compression.ZipArchive(await _http.GetStreamAsync($"zip?name={Uri.EscapeDataString(name)}"));
        Assert.Equal(name, Assert.Single(zip.Entries).Name);

        (await _http.DeleteAsync($"files/{Uri.EscapeDataString(name)}")).EnsureSuccessStatusCode();
        Assert.False(File.Exists(Path.Combine(_data, "scans", name)));
    }

    [Fact]
    public async Task 止めて立ち上げ直しても続きから使える()
    {
        var ids = Ids(await ScanAsync());
        await StopAsync();
        File.WriteAllText(Path.Combine(_data, "work", "leftover.full"), "");
        await StartAsync();
        Assert.Equal(ids, Ids(await StateAsync()));
        Assert.False(File.Exists(Path.Combine(_data, "work", "leftover.full")));
        (await _http.GetAsync($"pages/{ids[0]}/thumb")).EnsureSuccessStatusCode();

        // 新しい書類にすると前のページは消え、続きに足すと残る
        var next = Ids(await ScanAsync());
        Assert.Equal(3, next.Length);
        Assert.Empty(next.Intersect(ids));
        Assert.Equal(6, Ids(await ScanAsync(more: true)).Length);
        Assert.Equal(12, Directory.GetFiles(Path.Combine(_data, "work")).Length);
        (await _http.DeleteAsync("pages")).EnsureSuccessStatusCode();
        Assert.Empty(Directory.GetFiles(Path.Combine(_data, "work")));
    }

    [Fact]
    public async Task 補正は全部のページか1ページだけにかけられる()
    {
        var ids = Ids(await ScanAsync());
        (await _http.PatchAsJsonAsync($"pages/{ids[0]}", new { turnBy = 0, corrections = new { whiten = 10 } })).EnsureSuccessStatusCode();
        int Whiten(JsonElement e) => e.GetProperty("corrections").GetProperty("whiten").GetInt32();
        var s = await StateAsync();
        Assert.Equal([10, 80, 80], s.GetProperty("pages").EnumerateArray().Select(Whiten));
        Assert.Equal(80, Whiten(s));
        (await _http.PutAsJsonAsync("corrections", new { whiten = 500 })).EnsureSuccessStatusCode();
        s = await StateAsync();
        Assert.Equal([100, 100, 100], s.GetProperty("pages").EnumerateArray().Select(Whiten));
        Assert.Equal(100, Whiten(s));
    }

    [Fact]
    public async Task スキャナーの失敗は理由を出して次のスキャンに進める()
    {
        var s = await ScanAsync(adf: "ScannerAdfEmpty");
        Assert.Equal("ADF（自動給紙）に原稿がありません。", s.GetProperty("message").GetString());
        using var save = await _http.PostAsync("save", null);
        Assert.Equal(HttpStatusCode.Conflict, save.StatusCode);
        Assert.Equal(3, Ids(await ScanAsync()).Length);
    }

    [Fact]
    public async Task 置き場所の外のファイルは出さない()
    {
        File.WriteAllText(Path.Combine(_data, "outside.pdf"), "x");
        File.WriteAllText(Path.Combine(_data, "scans", ".hidden.pdf"), "x");
        File.WriteAllText(Path.Combine(_data, "scans", "memo.txt"), "x");
        foreach (var name in new[] { "..%2Foutside.pdf", "%2E%2E%2Foutside.pdf", ".hidden.pdf", "memo.txt", "none.pdf" })
        {
            Assert.Equal(HttpStatusCode.NotFound, (await _http.GetAsync("files/" + name)).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await _http.GetAsync("zip?name=" + name)).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await _http.DeleteAsync("files/" + name)).StatusCode);
        }
        Assert.Empty((await _http.GetFromJsonAsync<JsonElement>("files")).EnumerateArray());
    }

    [Fact]
    public async Task 残す日数を過ぎたスキャンだけを消す()
    {
        var now = DateTimeOffset.UtcNow;
        void Put(string name, double daysAgo)
        {
            var path = Path.Combine(_data, "scans", name);
            File.WriteAllText(path, "x");
            File.SetLastWriteTimeUtc(path, now.UtcDateTime.AddDays(-daysAgo));
        }
        Put("old.pdf", 7.1); Put("new.pdf", 6.9); Put("memo.txt", 100);
        var files = _app.Services.GetRequiredService<ScanFiles>();
        Assert.Equal(0, files.DeleteOlderThan(0, now));
        Assert.Equal(1, files.DeleteOlderThan(7, now));
        Assert.Equal(["memo.txt", "new.pdf"], Directory.GetFiles(Path.Combine(_data, "scans")).Select(Path.GetFileName).Order());

        (await _http.PutAsJsonAsync("output", new { keepDays = 30, downloadOnSave = false })).EnsureSuccessStatusCode();
        var s = await StateAsync();
        Assert.Equal(30, s.GetProperty("keepDays").GetInt32());
        Assert.False(s.GetProperty("downloadOnSave").GetBoolean());
        Assert.True(s.GetProperty("skipBlankPages").GetBoolean());
    }

    [Fact]
    public async Task よそのサイトからの操作は断る()
    {
        using var plain = new HttpClient { BaseAddress = _http.BaseAddress };
        Assert.Equal(HttpStatusCode.Forbidden, (await plain.PostAsJsonAsync("scan", new { more = false })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await plain.DeleteAsync("pages")).StatusCode);
        using var other = new HttpRequestMessage(HttpMethod.Get, "state") { Headers = { Host = "evil.example" } };
        Assert.Equal(HttpStatusCode.MisdirectedRequest, (await plain.SendAsync(other)).StatusCode);
        using var home = new HttpRequestMessage(HttpMethod.Get, "state") { Headers = { Host = "nk7-home.local:8090" } };
        Assert.Equal(HttpStatusCode.OK, (await plain.SendAsync(home)).StatusCode);
    }

    [Fact]
    public async Task 開いている画面に変化が届く()
    {
        using var stream = new StreamReader(await _http.GetStreamAsync("events"));
        Assert.StartsWith("data: {", await stream.ReadLineAsync());
        await _http.PostAsJsonAsync("presets", new { name = "ノート" });
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        string? line;
        do line = await stream.ReadLineAsync(limit.Token); while (line != null && !line.Contains("ノート"));
        Assert.NotNull(line);
    }
}
