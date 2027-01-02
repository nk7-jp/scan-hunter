using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ScanHunter.App.Services;

public sealed record AppUpdate(Version Version, Uri Url, string Sha256);

public sealed class UpdateException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>GitHub の Releases から新しい版を取り、いま動いているアプリと入れ替える。</summary>
/// <remarks>
/// api.github.com は使わない。認証なしだと IP アドレスごとに1時間60回までで、IPv4 をほかの家と共有する回線（v6プラスなど）では
/// 自分が使っていなくても断られることがある。代わりに、各 Release に置いた「ファイル名.json」を読む。
/// </remarks>
/// <param name="releases">Releases のページの URL。最後は / にする</param>
/// <param name="current">いまの版</param>
/// <param name="target">入れ替える場所。Windows は exe、Mac は .app。開発中など入れ替えられないときは null</param>
/// <param name="assetName">この OS 用のファイル名</param>
/// <param name="publicKey">更新の情報（.json）の署名を確かめる公開鍵（P-256、SPKI の base64）</param>
public sealed partial class Updater(Uri releases, Version current, string? target, string assetName, string publicKey)
{
    private static readonly HttpClient Http = CreateClient();
    private static readonly TimeSpan Stall = TimeSpan.FromSeconds(30);

    public Version Current => current;
    public bool CanInstall => target != null;
    private string Staged => target + ".new";
    private string Old => target + ".old";

    public static Updater Default()
    {
        var assembly = typeof(Updater).Assembly;
        string Meta(string key) => assembly.GetCustomAttributes<AssemblyMetadataAttribute>().First(a => a.Key == key).Value ?? "";
        var mac = OperatingSystem.IsMacOS();
        return new Updater(new Uri(Meta("UpdateFeed")), Normalize(assembly.GetName().Version!), mac ? MacBundle() : WindowsExe(),
            mac ? "ScanHunter-Mac.zip" : "ScanHunter.exe", Meta("UpdateKey"));
    }

    // 1つの exe にまとめた版だけが対象。dotnet run で動かしたときは、部品が別のファイルになっている
    private static string? WindowsExe() =>
        OperatingSystem.IsWindows() && !File.Exists(Path.Combine(AppContext.BaseDirectory, "ScanHunter.dll")) ? Environment.ProcessPath : null;

    private static string? MacBundle()
    {
        var app = new DirectoryInfo(AppContext.BaseDirectory).Parent?.Parent; // X.app/Contents/MacOS/
        // ダウンロードした場所から直接開くと、macOS が読み取り専用の仮の場所で動かす。そこは入れ替えられない
        return app?.Extension == ".app" && !app.FullName.Contains("/AppTranslocation/") ? app.FullName : null;
    }

    private static HttpClient CreateClient()
    {
        var http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("ScanHunter", null));
        return http;
    }

    private static Version Normalize(Version v) => new(v.Major, v.Minor, Math.Max(0, v.Build));

    /// <returns>新しい版。なければ null</returns>
    public async Task<AppUpdate?> CheckAsync()
    {
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            using var res = await Http.GetAsync(new Uri(releases, $"latest/download/{assetName}.json"), cts.Token);
            // まだ公開していないか、この OS の分がまだ（Windows 版だけ先に公開されることがある）
            if (res.StatusCode == HttpStatusCode.NotFound) return null;
            res.EnsureSuccessStatusCode();
            using var json = JsonDocument.Parse(await res.Content.ReadAsStringAsync(cts.Token));
            var text = json.RootElement.GetProperty("version").GetString()!;
            if (!VersionText().IsMatch(text)) throw new FormatException();
            var version = Normalize(Version.Parse(text));
            if (version <= current) return null;
            var sha256 = json.RootElement.GetProperty("sha256").GetString()!;
            if (!Sha256Text().IsMatch(sha256)) throw new FormatException();
            if (!Verify(publicKey, assetName, text, sha256, json.RootElement.GetProperty("sig").GetString()!))
                throw new UpdateException("更新の情報の署名を確かめられませんでした。今の版のまま使えます。");
            return new AppUpdate(version, new Uri(releases, $"download/v{version}/{assetName}"), sha256);
        }
        catch (HttpRequestException e) when (e.StatusCode is { } code)
        {
            throw new UpdateException($"更新の確認先が応答しませんでした（HTTP {(int)code}）。しばらくしてからもう一度試してください。", e);
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException)
        {
            throw new UpdateException("更新を確認できませんでした。ネットの接続を確かめてください。", e);
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException or FormatException or ArgumentException or OverflowException)
        {
            throw new UpdateException("更新の情報を読み取れませんでした。", e);
        }
    }

    [GeneratedRegex(@"^\d{1,6}(\.\d{1,6}){1,3}\z")] private static partial Regex VersionText();
    [GeneratedRegex(@"^[0-9a-fA-F]{64}\z")] private static partial Regex Sha256Text();

    /// <summary>署名の対象は "ScanHunter\n&lt;ファイル名&gt;\n&lt;版&gt;\n&lt;SHA-256 の小文字&gt;"。packaging/sign.py と同じ。</summary>
    internal static bool Verify(string publicKey, string assetName, string version, string sha256, string signature)
    {
        try
        {
            using var key = ECDsa.Create();
            key.ImportSubjectPublicKeyInfo(Convert.FromBase64String(publicKey), out _);
            return key.KeySize == 256 && key.VerifyData(Encoding.UTF8.GetBytes($"ScanHunter\n{assetName}\n{version}\n{sha256.ToLowerInvariant()}"),
                Convert.FromBase64String(signature), HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        }
        catch (Exception e) when (e is FormatException or CryptographicException) { return false; }
    }

    /// <summary>となりに新しい版を置く。いまの版にはまだ触らない。</summary>
    public async Task DownloadAsync(AppUpdate update, IProgress<int>? progress = null)
    {
        if (target == null) throw new UpdateException(OperatingSystem.IsMacOS()
            ? "「Scan Hunter」をアプリケーションに移して開き直すと、更新できます。" : "この起動方法では更新できません。");
        await _cleanUp; // これから置くファイルを、前の更新の片付けが消さないように
        var file = target + ".download";
        try
        {
            Remove(Staged);
            await FetchAsync(update, file, progress);
            if (assetName.EndsWith(".zip")) await UnzipAsync(file);
            else File.Move(file, Staged);
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException)
        {
            throw new UpdateException("新しい版をダウンロードできませんでした。もう一度試してください。", e);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or Win32Exception)
        {
            throw new UpdateException("新しい版を置けませんでした: " + e.Message, e);
        }
        finally { TryRemove(file); }
    }

    private static async Task FetchAsync(AppUpdate update, string file, IProgress<int>? progress)
    {
        using var stall = new CancellationTokenSource(Stall);
        using var res = await Http.GetAsync(update.Url, HttpCompletionOption.ResponseHeadersRead, stall.Token);
        res.EnsureSuccessStatusCode();
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        await using (var from = await res.Content.ReadAsStreamAsync(stall.Token))
        await using (var to = File.Create(file))
        {
            var buffer = new byte[1 << 17];
            long done = 0;
            for (int n, last = -1; (n = await from.ReadAsync(buffer, stall.Token)) > 0;)
            {
                stall.CancelAfter(Stall);
                hash.AppendData(buffer, 0, n);
                await to.WriteAsync(buffer.AsMemory(0, n), stall.Token);
                done += n;
                if (res.Content.Headers.ContentLength is > 0 and var total && (int)(done * 100 / total) is var percent && percent != last)
                    progress?.Report(last = percent);
            }
        }
        if (!Convert.ToHexString(hash.GetHashAndReset()).Equals(update.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new UpdateException("ダウンロードしたファイルが壊れていたため、更新をやめました。もう一度試してください。");
    }

    private async Task UnzipAsync(string zip)
    {
        var dir = target + ".unzip";
        Remove(dir);
        try
        {
            // 実行権限と署名を保つため、macOS の ditto で展開する
            using var p = Process.Start(new ProcessStartInfo("/usr/bin/ditto") { ArgumentList = { "-x", "-k", zip, dir } })!;
            await p.WaitForExitAsync();
            if (p.ExitCode != 0 || Directory.GetDirectories(dir, "*.app") is not [var app])
                throw new UpdateException("新しい版を展開できませんでした。");
            Directory.Move(app, Staged);
        }
        finally { TryRemove(dir); }
    }

    /// <summary>
    /// となりに置いた新しい版を、入れ替え役として起動する。このあとすぐにアプリを終えること。
    /// いまの版の終わりを待って、新しい版の側が <see cref="SwapAsync"/> で入れ替える。
    /// </summary>
    /// <remarks>
    /// 動いている間に自分の exe を入れ替えてはいけない。1つにまとめた exe は、部品を使うときに初めて自分のファイルから読むので、
    /// 中身が変わると残りの部品を読めなくなる（0.1.7 までは、このため新しい版を起動できずに更新が失敗していた）。
    /// </remarks>
    public void Install(Action<string, string[]>? start = null)
    {
        if (target == null) throw new InvalidOperationException();
        try { (start ?? Start)(Program(Staged), ["--install", target, Environment.ProcessId.ToString()]); }
        catch (Exception e) when (IsFileError(e)) { throw new UpdateException("新しい版に入れ替えられませんでした。今の版のまま使えます: " + Reason(e), e); }
    }

    /// <summary>入れ替え役として起動されたときの処理。source（自分）を target に置き、起動する。だめなら元の版に戻して起動する。</summary>
    /// <returns>入れ替えられたか</returns>
    public static async Task<bool> SwapAsync(string source, string target, int waitFor, Action<string, string[]>? launch = null, TimeSpan? retryDelay = null)
    {
        if (!await WaitExitAsync(waitFor)) return false; // まだ使われているので、何も変えない
        launch ??= Launch;
        var delay = retryDelay ?? TimeSpan.FromSeconds(1);
        string copy = target + ".copy", old = target + ".old";
        try
        {
            // 自分は動いているので動かさず、写しを置く
            await RetryAsync(() => { Remove(copy); Copy(source, copy); }, delay);
            await RetryAsync(() => Remove(old), delay);
            await RetryAsync(() => Move(target, old), delay);
            try
            {
                await RetryAsync(() => Move(copy, target), delay);
                await RetryAsync(() => launch(target, []), delay);
                return true;
            }
            catch (Exception e) when (IsFileError(e))
            {
                await RetryAsync(() => { if (Exists(target)) Remove(target); }, delay);
                await RetryAsync(() => Move(old, target), delay);
                throw;
            }
        }
        catch (Exception e) when (IsFileError(e))
        {
            TryRemove(copy);
            if (Exists(target)) launch(target, ["--update-failed", Reason(e)]);
            return false;
        }
    }

    private static async Task<bool> WaitExitAsync(int pid)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            await p.WaitForExitAsync().WaitAsync(TimeSpan.FromMinutes(1));
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException) { } // もう終わっている
        catch (TimeoutException) { return false; }
        return true;
    }

    /// <summary>入れ替え役として動いているときの、自分の場所。Mac は .app 全体</summary>
    public static string Self() => OperatingSystem.IsMacOS()
        ? new DirectoryInfo(AppContext.BaseDirectory).Parent!.Parent!.FullName : Environment.ProcessPath!;

    private static string Program(string app) => OperatingSystem.IsMacOS() ? Path.Combine(app, "Contents/MacOS/ScanHunter") : app;

    private static bool IsFileError(Exception e) => e is IOException or UnauthorizedAccessException or Win32Exception;

    private static string Reason(Exception e) => e.Message.Length > 0 ? e.Message : $"{e.GetType().Name} 0x{e.HResult:X8}";

    /// <summary>置いたばかりのファイルは、ウイルス対策ソフトが調べ終わるまで開けないことがあるので、少し待って繰り返す。</summary>
    private static async Task RetryAsync(Action action, TimeSpan delay)
    {
        for (var i = 0; ; i++)
        {
            try { action(); return; }
            catch (Exception e) when (IsFileError(e) && i < 10) { await Task.Delay(delay); }
        }
    }

    private static bool Exists(string path) => File.Exists(path) || Directory.Exists(path);

    private static void Start(string file, string[] args) => Process.Start(new ProcessStartInfo(file, args))?.Dispose();

    private static void Launch(string app, string[] args)
    {
        if (OperatingSystem.IsMacOS()) Run("/usr/bin/open", ["-n", app, "--args", .. args]); else Start(app, args);
    }

    private static void Run(string file, string[] args)
    {
        using var p = Process.Start(new ProcessStartInfo(file, args))!;
        p.WaitForExit();
        if (p.ExitCode != 0) throw new IOException($"{Path.GetFileName(file)} が失敗しました（{p.ExitCode}）。");
    }

    private Task _cleanUp = Task.CompletedTask;

    /// <summary>更新で残った前の版と入れ替え役を消す。どちらも終わりきるまで少し待つ。</summary>
    public Task CleanUpAsync() => _cleanUp = target == null ? Task.CompletedTask : CleanUp();

    private async Task CleanUp()
    {
        for (var i = 0; i < 20 && !(TryRemove(Old) & TryRemove(Staged)); i++) await Task.Delay(1000);
    }

    private static void Copy(string from, string to)
    {
        // Mac は実行権限と署名を保つため ditto で写す
        if (Directory.Exists(from)) Run("/usr/bin/ditto", [from, to]); else File.Copy(from, to);
    }

    private static void Move(string from, string to)
    {
        if (Directory.Exists(from)) Directory.Move(from, to); else File.Move(from, to);
    }

    private static void Remove(string path)
    {
        if (Directory.Exists(path)) Directory.Delete(path, true); else File.Delete(path);
    }

    private static bool TryRemove(string path)
    {
        try { Remove(path); return true; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }
}
