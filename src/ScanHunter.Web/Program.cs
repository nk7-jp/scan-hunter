using System.Net;
using Microsoft.AspNetCore.Http.Features;
using ScanHunter.Core.Imaging;
using ScanHunter.Core.Scanning;
using ScanHunter.Web;

await WebApp.Build(args).RunAsync();

public sealed record ScanRequest(bool More);
public sealed record OutputRequest(string? NameTemplate, bool? SkipBlankPages, int? KeepDays, bool? DownloadOnSave);
public sealed record SwitchRequest(bool On);
public sealed record PresetRequest(string? Name);
public sealed record PageRequest(int TurnBy, bool? Included, Corrections? Corrections);
public sealed record MoveRequest(int To);

public static class WebApp
{
    /// <summary>
    /// 設定は環境変数か引数で渡す。
    /// WEBSCAN_SCANNER（スキャナーのIP）、WEBSCAN_DATA（データの置き場所）、WEBSCAN_HOSTS（開くのに使う名前、カンマ区切り）、urls
    /// </summary>
    public static WebApplication Build(string[] args)
    {
        var b = WebApplication.CreateBuilder(new WebApplicationOptions { Args = args, ContentRootPath = AppContext.BaseDirectory });
        if (b.Configuration["urls"] == null) b.WebHost.UseUrls("http://0.0.0.0:8090");
        b.WebHost.ConfigureKestrel(k => { k.Limits.MaxRequestBodySize = 64 * 1024; k.AddServerHeader = false; });
        var options = new DeskOptions(b.Configuration["WEBSCAN_SCANNER"] ?? "10.0.0.3",
            b.Configuration["WEBSCAN_DATA"] ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "webscan"));
        var hosts = (b.Configuration["WEBSCAN_HOSTS"] ?? "nk7-home,nk7-home.local")
            .Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Append("localhost").ToHashSet(StringComparer.OrdinalIgnoreCase);
        b.Services.AddSingleton(options).AddSingleton<Desk>().AddSingleton(new ScanFiles(options.ScansDir)).AddHostedService<ScannerWatch>().AddHostedService<ScanSweeper>();
        b.Services.ConfigureHttpJsonOptions(o =>
        {
            foreach (var c in Desk.Json.Converters) o.SerializerOptions.Converters.Add(c);
            o.SerializerOptions.Encoder = Desk.Json.Encoder;
        });
        var app = b.Build();
        app.Services.GetRequiredService<Desk>(); // フォルダーを作れないなら、起動の時点で失敗させる

        app.Use(async (c, next) =>
        {
            var h = c.Response.Headers;
            h.ContentSecurityPolicy = "default-src 'self'; style-src 'self' 'unsafe-inline'; img-src 'self' data:; object-src 'none'; base-uri 'none'; form-action 'none'; frame-ancestors 'none'";
            h.XContentTypeOptions = "nosniff";
            h["Referrer-Policy"] = "no-referrer";
            // 家の中で開いたよそのサイトから操作されないように、知らない名前での呼び出しと、
            // この画面が付ける印のない変更を断る（印の付いた要求は、ブラウザが別サイトからは送らせない）
            var host = c.Request.Host.Host;
            if (!hosts.Contains(host) && !IPAddress.TryParse(host.Trim('[', ']'), out _)) { c.Response.StatusCode = 421; return; }
            if (!HttpMethods.IsGet(c.Request.Method) && !HttpMethods.IsHead(c.Request.Method) && c.Request.Headers["X-Webscan"] != "1") { c.Response.StatusCode = 403; return; }
            try { await next(); }
            catch (DeskException e) when (!c.Response.HasStarted)
            {
                c.Response.StatusCode = 409;
                await c.Response.WriteAsJsonAsync(new { error = e.Message });
            }
            catch (FileNotFoundException) when (!c.Response.HasStarted)
            {
                c.Response.StatusCode = 404;
                await c.Response.WriteAsJsonAsync(new { error = "そのファイルは、もうありません。" });
            }
            catch (OperationCanceledException) when (c.RequestAborted.IsCancellationRequested) { }
        });
        app.UseDefaultFiles();
        app.UseStaticFiles(new StaticFileOptions { OnPrepareResponse = c => c.Context.Response.Headers.CacheControl = "no-cache" });
        Map(app.MapGroup("api"));
        return app;
    }

    private static void Map(RouteGroupBuilder api)
    {
        api.MapGet("state", (Desk d) => Results.Text(d.ViewJson(), "application/json"));
        api.MapGet("options", () => new
        {
            Papers = Paper.All.Select(p => new { p.Id, p.Name, Tip = p.Id switch { "auto" => "紙の大きさを見て決めます", "receipt" => "幅100mmまで。長さは紙に合わせます", _ => $"{p.WidthMm}×{p.HeightMm}mm" } }),
            Looks = Look.All.Select(l => new { l.Name, l.Tip, l.Tone.Whiten, l.Tone.BleedThrough, l.Tone.TextDarken, l.Tone.Brightness, l.Tone.Contrast }),
        });
        api.MapGet("events", async (Desk d, HttpContext c, IHostApplicationLifetime life) =>
        {
            c.Response.ContentType = "text/event-stream";
            c.Response.Headers.CacheControl = "no-store";
            c.Response.Headers["X-Accel-Buffering"] = "no";
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(c.RequestAborted, life.ApplicationStopping);
            try
            {
                await foreach (var s in d.Listen(stop.Token))
                {
                    await c.Response.WriteAsync($"data: {s}\n\n", stop.Token);
                    await c.Response.Body.FlushAsync(stop.Token);
                }
            }
            catch (OperationCanceledException) { }
        });

        api.MapPost("scan", (Desk d, ScanRequest r) => d.StartScan(r.More));
        api.MapPost("scan/stop", (Desk d) => d.StopScan());
        api.MapPost("scanner/check", (Desk d) => d.CheckScannerAsync());
        api.MapPut("scan-settings", (Desk d, ScanSettings s) => d.SetScan(s));
        api.MapPut("output", (Desk d, OutputRequest r) => d.SetOutput(r.NameTemplate, r.SkipBlankPages, r.KeepDays, r.DownloadOnSave));
        api.MapPut("corrections", (Desk d, Corrections c) => d.SetCorrections(c));
        api.MapPut("corrections/on", (Desk d, SwitchRequest r) => d.SwitchCorrections(r.On));

        api.MapPost("presets", (Desk d, PresetRequest r) => d.AddPreset(r.Name));
        api.MapPost("presets/{i:int}/use", (Desk d, int i) => d.UsePreset(i));
        api.MapPut("presets/{i:int}", (Desk d, int i) => d.OverwritePreset(i));
        api.MapDelete("presets/{i:int}", (Desk d, int i) => d.RemovePreset(i));

        api.MapDelete("pages", (Desk d) => d.Clear());
        api.MapPatch("pages/{id}", (Desk d, string id, PageRequest r) => d.EditPage(id, r.TurnBy, r.Included, r.Corrections));
        api.MapPost("pages/{id}/move", (Desk d, string id, MoveRequest r) => d.MovePage(id, r.To));
        api.MapDelete("pages/{id}", (Desk d, string id) => d.DeletePage(id));
        api.MapGet("pages/{id}/{kind:regex(^(thumb|before|after)$)}", async (Desk d, HttpContext c, string id, string kind, string? v) =>
        {
            var (data, key) = await d.ImageAsync(id, kind, c.RequestAborted);
            // 頼まれたあとで見た目が変わっていたら、古い印のまま覚えさせない
            c.Response.Headers.CacheControl = v == key ? "private, max-age=86400, immutable" : "no-store";
            return Results.Bytes(data, "image/jpeg");
        });
        api.MapGet("looks", async (Desk d, HttpContext c, string? page) =>
        {
            c.Response.Headers.CacheControl = "no-store";
            return Results.Bytes(await d.LooksAsync(string.IsNullOrEmpty(page) ? null : page, c.RequestAborted), "image/jpeg");
        });

        api.MapPost("save", async (Desk d) => new { files = await d.SaveAsync() });
        api.MapGet("files", (ScanFiles f) => f.List());
        api.MapGet("files/{name}", (ScanFiles f, HttpContext c, string name, bool? download) =>
        {
            var (path, type) = f.Find(name);
            c.Response.Headers.CacheControl = "private, no-cache";
            return Results.File(path, type, download == true ? name : null, enableRangeProcessing: true);
        });
        api.MapDelete("files/{name}", (ScanFiles f, string name) => f.Delete(name));
        api.MapGet("zip", (ScanFiles f, HttpContext c, string[] name) =>
        {
            if (name.Length is 0 or > 300) return Results.BadRequest();
            foreach (var n in name) f.Find(n); // ないものがあれば、流し始める前に断る
            // zip の区切りだけは .NET が同期で書くので、この応答に限って許す
            c.Features.GetRequiredFeature<IHttpBodyControlFeature>().AllowSynchronousIO = true;
            return Results.Stream(s => f.ZipAsync(name, s, c.RequestAborted), "application/zip", $"スキャン_{DateTime.Now:yyyy-MM-dd_HHmmss}.zip");
        });
    }
}
