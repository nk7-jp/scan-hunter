using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ScanHunter.App.Services;

namespace ScanHunter.Tests;

public sealed class UpdaterTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("scanhunter").FullName;
    private readonly HttpListener _http = new();
    private readonly string _root;
    private readonly byte[] _file = Encoding.UTF8.GetBytes("新しい版");
    private string? _json;
    private int _status;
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
                var body = c.Request.Url!.AbsolutePath switch
                {
                    "/download/v0.2.0/ScanHunter.exe" => _file,
                    "/latest/download/ScanHunter.exe.json" when _json != null => Encoding.UTF8.GetBytes(_json),
                    _ => null,
                };
                if (_status != 0) c.Response.StatusCode = _status; else if (body == null) c.Response.StatusCode = 404; else c.Response.OutputStream.Write(body);
                c.Response.Close();
            }
        });
        File.WriteAllText(Exe, "古い版");
    }

    public void Dispose() { _http.Close(); Directory.Delete(_dir, true); }

    private Updater Make(string current = "0.1.9") => new(new Uri(_root), Version.Parse(current), Exe, "ScanHunter.exe", PublicKey);

    private static readonly ECDsa Key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    internal static readonly string PublicKey = Convert.ToBase64String(Key.ExportSubjectPublicKeyInfo());

    private void Publish(string version, string? sha = null, string signedAs = "ScanHunter.exe", ECDsa? key = null) =>
        _json = Manifest(version, sha ?? Convert.ToHexStringLower(SHA256.HashData(_file)), signedAs, key);

    internal static string Manifest(string version, string sha, string signedAs, ECDsa? key = null)
    {
        var sig = (key ?? Key).SignData(Encoding.UTF8.GetBytes($"ScanHunter\n{signedAs}\n{version}\n{sha}"), HashAlgorithmName.SHA256);
        return JsonSerializer.Serialize(new { version, sha256 = sha, sig = Convert.ToBase64String(sig) });
    }

    [Fact]
    public async Task 署名が合わない更新は受け付けない()
    {
        using var other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var cases = new Action[]
        {
            () => Publish("0.2.0", key: other),
            () => Publish("0.2.0", signedAs: "ScanHunter-Mac.zip"), // 別のファイルの署名の使い回し
            () => { Publish("0.2.0"); _json = _json!.Replace("0.2.0", "0.3.0"); },
            () => { Publish("0.2.0"); _json = _json!.Replace("\"sig\":\"", "\"sig\":\"!"); },
            () => { Publish("0.2.0"); _json = _json!.Replace("\"sig\"", "\"other\""); },
        };
        foreach (var c in cases) { c(); await Assert.ThrowsAsync<UpdateException>(() => Make().CheckAsync()); }
        Publish("0.2.0");
        Assert.NotNull(await Make().CheckAsync());
        await Assert.ThrowsAsync<UpdateException>(() => new Updater(new Uri(_root), new Version(0, 1, 9), Exe, "ScanHunter.exe", "").CheckAsync());
    }

    [Fact]
    public void 署名の道具で作った署名を確かめられる()
    {
        // packaging/sign.py の keygen と manifest で作ったもの（鍵は捨てた）
        Assert.True(Updater.Verify("MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAE7PURpV9hl/9SWlHDAaJkYYwiBp6DfvX/2FHtWmlxmDA17Hgr1EPQ/Ilsh1QUNRpVHJGV9FQrGfA4KdZc0sUkgg==", "a.txt", "1.2.3", "98ea6e4f216f2fb4b69fff9b3a44842c38686ca685f3f55dc48c5d3fb1107be4", "j5P3odDVtUlH0QcUZEY4F2xST89PAVl8bW0oiU3x88C/5sLjaCjRoShpYKQku0SwkZfrXVOcN5I4uU2yW/tqhg=="));
    }

    [Theory]
    [InlineData("0.1.10", true)] // 文字の順ではなく数で比べる
    [InlineData("0.2.0", true)]
    [InlineData("0.1.9", false)]
    [InlineData("0.1.8", false)]
    public async Task 新しい版だけを知らせる(string version, bool found)
    {
        Publish(version);
        Assert.Equal(found, await Make().CheckAsync() != null);
    }

    [Fact]
    public async Task まだ公開されていなければ最新とみなす() => Assert.Null(await Make().CheckAsync());

    private string Staged => Exe + ".new";
    private const int NoProcess = int.MaxValue; // 前の版はもう終わっている

    private Task<bool> Swap(Action<string, string[]> launch) => Updater.SwapAsync(Staged, Exe, NoProcess, launch, TimeSpan.Zero);

    private async Task<Updater> Download()
    {
        Publish("0.2.0");
        var u = Make();
        await u.DownloadAsync((await u.CheckAsync())!);
        return u;
    }

    [Fact]
    public async Task 新しい版が入れ替えて起動し_前の版を片付ける()
    {
        var u = await Download();
        (string File, string[] Args) started = default;
        u.Install((f, a) => started = (f, a));
        Assert.Equal("古い版", File.ReadAllText(Exe)); // 動いている間は、自分のファイルに触らない
        Assert.Equal(OperatingSystem.IsMacOS() ? Path.Combine(Staged, "Contents/MacOS/ScanHunter") : Staged, started.File);
        Assert.Equal(["--install", Exe, Environment.ProcessId.ToString()], started.Args!);

        string? launched = null;
        Assert.True(await Swap((p, a) => { Assert.Empty(a); launched = p; }));
        Assert.Equal((Exe, "新しい版"), (launched, File.ReadAllText(Exe)));
        await u.CleanUpAsync();
        Assert.Equal([Exe], Directory.GetFiles(_dir));
    }

    [Fact]
    public async Task ウイルス対策ソフトの検査中なら_待って起動し直す()
    {
        await Download();
        var tries = 0;
        Assert.True(await Swap((_, _) => { if (++tries < 4) throw new System.ComponentModel.Win32Exception("使用中"); }));
        Assert.Equal((4, "新しい版"), (tries, File.ReadAllText(Exe)));
    }

    [Fact]
    public async Task 起動できなければ元の版に戻し_理由を渡して起動する()
    {
        var u = await Download();
        string[]? told = null;
        Assert.False(await Swap((_, a) => { if (a.Length == 0) throw new IOException(""); told = a; }));
        Assert.Equal("--update-failed", told![0]);
        Assert.Contains("IOException", told[1]); // 説明のない例外でも、理由を空にしない
        Assert.Equal("古い版", File.ReadAllText(Exe));
        await u.CleanUpAsync();
        Assert.Equal([Exe], Directory.GetFiles(_dir));
    }

    [Fact]
    public async Task 入れ替え役を起動できなければ何も変えない()
    {
        var u = await Download();
        var e = Assert.Throws<UpdateException>(() => u.Install((_, _) => throw new System.ComponentModel.Win32Exception("止められた")));
        Assert.Contains("止められた", e.Message);
        Assert.Equal("古い版", File.ReadAllText(Exe));
    }

    [Fact]
    public async Task 中身が違うファイルは使わない()
    {
        Publish("0.2.0", sha: new string('0', 64));
        var u = Make();
        var update = (await u.CheckAsync())!;
        await Assert.ThrowsAsync<UpdateException>(() => u.DownloadAsync(update));
        Assert.Equal([Exe], Directory.GetFiles(_dir));
        Assert.Equal("古い版", File.ReadAllText(Exe));
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("<html>")]
    [InlineData("""{"version":"0.2.0"}""")]
    public async Task 読めない応答は更新の失敗として扱う(string json)
    {
        _json = json;
        await Assert.ThrowsAsync<UpdateException>(() => Make().CheckAsync());
    }

    [Fact]
    public async Task 断られたときは_番号も知らせる()
    {
        _status = 403;
        Assert.Contains("403", (await Assert.ThrowsAsync<UpdateException>(() => Make().CheckAsync())).Message);
    }

    [Fact]
    public async Task つながらなければ更新の失敗として扱う()
    {
        _http.Close();
        await Assert.ThrowsAsync<UpdateException>(() => Make().CheckAsync());
    }
}
