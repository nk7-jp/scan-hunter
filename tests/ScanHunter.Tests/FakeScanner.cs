using System.Net;
using System.Text;
using System.Xml.Linq;

namespace ScanHunter.Tests;

/// <summary>GX7130 の実機が返した能力（2026-12-25 に確認）をまねる、eSCL の疑似スキャナー。</summary>
internal sealed class FakeScanner : IDisposable
{
    private readonly HttpListener _http = new();
    private readonly IReadOnlyList<byte[]> _pages;
    private Queue<byte[]> _queue = new();

    public string Host { get; }
    public List<XElement> Requests { get; } = [];
    public string AdfState { get; set; } = "ScannerAdfLoaded";
    public string? AdfStateAfterScan { get; init; }
    /// <summary>能力の応答を、ふつうと違うものに変える</summary>
    public Func<string, string> EditCapabilities { get; init; } = s => s;
    public bool Cancelled { get; private set; }

    public FakeScanner(params byte[][] pages)
    {
        _pages = pages;
        var l = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        l.Start(); var port = ((IPEndPoint)l.LocalEndpoint).Port; l.Stop();
        Host = $"127.0.0.1:{port}";
        _http.Prefixes.Add($"http://{Host}/");
        _http.Start();
        _ = Task.Run(Loop);
    }

    public void Dispose() => _http.Close();

    private async Task Loop()
    {
        while (_http.IsListening)
        {
            HttpListenerContext c;
            try { c = await _http.GetContextAsync(); } catch (Exception) { return; }
            var (method, path) = (c.Request.HttpMethod, c.Request.Url!.AbsolutePath);
            if (path == "/eSCL/ScannerCapabilities") Reply(c, 200, "text/xml", Encoding.UTF8.GetBytes(EditCapabilities(Capabilities())));
            else if (path == "/eSCL/ScannerStatus") Reply(c, 200, "text/xml", Encoding.UTF8.GetBytes(Status()));
            else if (path == "/eSCL/ScanJobs" && method == "POST")
            {
                var x = XElement.Load(c.Request.InputStream);
                Requests.Add(x);
                _queue = new Queue<byte[]>(Value(x, "InputSource") == "Platen" ? _pages.Take(1) : _pages);
                c.Response.Headers["Location"] = $"http://{Host}/eSCL/ScanJobs/1";
                Reply(c, 201, null, []);
            }
            else if (path == "/eSCL/ScanJobs/1/NextDocument")
            {
                if (_queue.TryDequeue(out var p)) Reply(c, 200, "image/jpeg", p);
                else { AdfState = AdfStateAfterScan ?? "ScannerAdfEmpty"; Reply(c, 404, null, []); }
            }
            else if (method == "DELETE") { Cancelled = true; Reply(c, 200, null, []); }
            else Reply(c, 404, null, []);
        }
    }

    public static string? Value(XElement x, string name) => x.Descendants().FirstOrDefault(e => e.Name.LocalName == name)?.Value;

    private static void Reply(HttpListenerContext c, int code, string? type, byte[] body)
    {
        c.Response.StatusCode = code;
        if (type != null) c.Response.ContentType = type;
        c.Response.ContentLength64 = body.Length;
        c.Response.OutputStream.Write(body);
        c.Response.Close();
    }

    private const string Ns = "xmlns:scan=\"http://schemas.hp.com/imaging/escl/2011/05/03\" xmlns:pwg=\"http://www.pwg.org/schemas/2010/12/sm\"";

    private string Status() =>
        $"<?xml version=\"1.0\" encoding=\"UTF-8\"?><scan:ScannerStatus {Ns}><pwg:Version>2.9</pwg:Version><pwg:State>Idle</pwg:State><scan:AdfState>{AdfState}</scan:AdfState></scan:ScannerStatus>";

    private static string Capabilities()
    {
        static string Caps(string tag, int height, int offset, params int[] dpi) =>
            $"<scan:{tag}><scan:MinWidth>1</scan:MinWidth><scan:MaxWidth>2550</scan:MaxWidth><scan:MinHeight>1</scan:MinHeight><scan:MaxHeight>{height}</scan:MaxHeight><scan:MaxXOffset>{offset}</scan:MaxXOffset><scan:SettingProfiles><scan:SettingProfile>"
            + "<scan:ColorModes><scan:ColorMode>Grayscale8</scan:ColorMode><scan:ColorMode scan:default=\"true\">RGB24</scan:ColorMode></scan:ColorModes>"
            + "<scan:DocumentFormats><pwg:DocumentFormat>image/jpeg</pwg:DocumentFormat><scan:DocumentFormatExt>image/jpeg</scan:DocumentFormatExt></scan:DocumentFormats><scan:SupportedResolutions><scan:DiscreteResolutions>"
            + string.Concat(dpi.Select(d => $"<scan:DiscreteResolution><scan:XResolution>{d}</scan:XResolution><scan:YResolution>{d}</scan:YResolution></scan:DiscreteResolution>"))
            + $"</scan:DiscreteResolutions></scan:SupportedResolutions></scan:SettingProfile></scan:SettingProfiles></scan:{tag}>";
        int[] adf = [75, 100, 150, 200, 300, 600];
        return $"<?xml version=\"1.0\" encoding=\"UTF-8\"?><!----><scan:ScannerCapabilities {Ns}><pwg:Version>2.9</pwg:Version><pwg:MakeAndModel>Canon GX7100 series</pwg:MakeAndModel><scan:Platen>"
               + Caps("PlatenInputCaps", 3508, 2549, [.. adf, 1200]) + "</scan:Platen><scan:Adf>"
               + Caps("AdfSimplexInputCaps", 4200, 0, adf) + Caps("AdfDuplexInputCaps", 4200, 0, adf)
               + "<scan:FeederCapacity>35</scan:FeederCapacity></scan:Adf></scan:ScannerCapabilities>";
    }
}
