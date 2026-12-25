using System.Net;
using System.Security.Cryptography;
using System.Text;
using ScanHunter.App.Services;

namespace ScanHunter.Tests;

public sealed class UpdaterTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("scanhunter").FullName;
    private readonly HttpListener _http = new();
    private readonly string _root;
    private readonly byte[] _file = Encoding.UTF8.GetBytes("新しい版");
    private string? _json;
    private string Exe => Path.Combine(_dir, "ScanHunter.exe");

    public UpdaterTests()
    {
        var l = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        l.Start(); var port = ((IPEndPoint)l.LocalEndpoint).Port; l.Stop();
        _root = $"http://127.0.0.1:{port}/";
        _http.Prefixes.Add(_root);
        _http.Start();
        _ = Task.Run(async () =>
        {
            while (true)
            {
                HttpListenerContext c;
                try { c = await _http.GetContextAsync(); } catch (Exception) { return; }
                var body = c.Request.Url!.AbsolutePath == "/ScanHunter.exe" ? _file : _json == null ? null : Encoding.UTF8.GetBytes(_json);
                if (body == null) c.Response.StatusCode = 404; else c.Response.OutputStream.Write(body);
                c.Response.Close();
            }
        });
        File.WriteAllText(Exe, "古い版");
    }

    public void Dispose() { _http.Close(); Directory.Delete(_dir, true); }

    private Updater Make(string current = "0.1.9") => new(new Uri(_root + "latest"), Version.Parse(current), Exe, "ScanHunter.exe");

    private void Publish(string tag, string? sha = null, string? url = null) => _json = $$"""
        {"tag_name":"{{tag}}","assets":[{"name":"ScanHunter-Mac.zip","digest":null,"browser_download_url":"x"},
        {"name":"ScanHunter.exe","digest":"sha256:{{sha ?? Convert.ToHexStringLower(SHA256.HashData(_file))}}","browser_download_url":"{{url ?? _root + "ScanHunter.exe"}}"}]}
        """;

    [Theory]
    [InlineData("v0.1.10", true)] // 文字の順ではなく数で比べる
    [InlineData("v0.2.0", true)]
    [InlineData("v0.1.9", false)]
    [InlineData("v0.1.8", false)]
    public async Task 新しい版だけを知らせる(string tag, bool found)
    {
        Publish(tag);
        Assert.Equal(found, await Make().CheckAsync() != null);
    }

    [Fact]
    public async Task まだ何も公開していなければ最新とみなす() => Assert.Null(await Make().CheckAsync());

    [Fact]
    public async Task このOSの分がまだなければ_公開されるまで待つ()
    {
        _json = """{"tag_name":"v0.2.0","assets":[{"name":"ScanHunter-Mac.zip","digest":null,"browser_download_url":"x"}]}""";
        Assert.Null(await Make().CheckAsync());
    }

    [Fact]
    public async Task 入れ替えて起動し_前の版を片付ける()
    {
        Publish("v0.2.0");
        var u = Make();
        await u.DownloadAsync((await u.CheckAsync())!);
        Assert.Equal("古い版", File.ReadAllText(Exe));
        string? launched = null;
        u.Install(p => launched = p);
        Assert.Equal(Exe, launched);
        Assert.Equal("新しい版", File.ReadAllText(Exe));
        await u.CleanUpAsync();
        Assert.Equal([Exe], Directory.GetFiles(_dir));
    }

    [Fact]
    public async Task 中身が違うファイルは使わない()
    {
        Publish("v0.2.0", sha: new string('0', 64));
        var u = Make();
        var update = (await u.CheckAsync())!;
        await Assert.ThrowsAsync<UpdateException>(() => u.DownloadAsync(update));
        Assert.Equal([Exe], Directory.GetFiles(_dir));
        Assert.Equal("古い版", File.ReadAllText(Exe));
    }

    [Fact]
    public async Task 起動できなければ元の版に戻す()
    {
        Publish("v0.2.0");
        var u = Make();
        await u.DownloadAsync((await u.CheckAsync())!);
        Assert.Throws<UpdateException>(() => u.Install(_ => throw new System.ComponentModel.Win32Exception("止められた")));
        Assert.Equal("古い版", File.ReadAllText(Exe));
        Assert.Equal([Exe], Directory.GetFiles(_dir));
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("<html>")]
    [InlineData("""{"tag_name":"v0.2.0"}""")]
    public async Task 読めない応答は更新の失敗として扱う(string json)
    {
        _json = json;
        await Assert.ThrowsAsync<UpdateException>(() => Make().CheckAsync());
    }

    [Fact]
    public async Task 暗号化されていない配布元は使わない()
    {
        Publish("v0.2.0", url: "http://example.com/ScanHunter.exe");
        await Assert.ThrowsAsync<UpdateException>(() => Make().CheckAsync());
    }

    [Fact]
    public async Task つながらなければ更新の失敗として扱う()
    {
        _http.Close();
        await Assert.ThrowsAsync<UpdateException>(() => Make().CheckAsync());
    }
}
