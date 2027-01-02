using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using ScanHunter.App.Services;
using ScanHunter.App.ViewModels;
using ScanHunter.App.Views;
using ScanHunter.Core.Imaging;
using ScanHunter.Core.Scanning;
using SkiaSharp;

namespace ScanHunter.Tests;

/// <summary>画面を裏で動かし、疑似スキャナーで「接続→スキャン→補正→保存」まで通す。</summary>
public sealed class AppTests : IDisposable
{
    private static readonly HeadlessUnitTestSession Session = HeadlessUnitTestSession.StartNew(typeof(TestApp));
    private readonly string _dir = Directory.CreateTempSubdirectory("scanhunter").FullName;
    public void Dispose() => Directory.Delete(_dir, true);

    public static class TestApp
    {
        public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<ScanHunter.App.App>().UseSkia()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
    }

    private SettingsStore Store => new(Path.Combine(_dir, "settings.json"));

    private static byte[] Document(double degrees, bool stamp = false, bool blank = false)
    {
        // A4 の紙を、灰色の背景（リーガルの長さ）に少し傾けて置く
        using var b = TestPages.New(215.9, 355.6, 200, new SKColor(206, 206, 206));
        const float k = 200 / 25.4f;
        using (var c = new SKCanvas(b))
        {
            c.RotateDegrees((float)degrees, b.Width / 2f, b.Height / 2f);
            using var p = new SKPaint { Color = new SKColor(240, 234, 218), IsAntialias = true };
            c.DrawRect(3 * k, 0, 210 * k, 297 * k, p);
        }
        if (!blank)
        {
            TestPages.Text(b, new SKRect(28, 60, 185, 250), 200, new SKColor(70, 70, 76), degrees);
            // 裏写り
            TestPages.Text(b, new SKRect(40, 63, 180, 200), 200, new SKColor(214, 208, 192), degrees);
            TestPages.Text(b, new SKRect(28, 60, 185, 250), 200, new SKColor(70, 70, 76), degrees);
        }
        using (var c = new SKCanvas(b))
        {
            c.RotateDegrees((float)degrees, b.Width / 2f, b.Height / 2f);
            using var font = new SKFont(SKTypeface.FromFamilyName("Noto Sans CJK JP"), 60);
            using var p = new SKPaint { Color = new SKColor(60, 60, 66), IsAntialias = true };
            if (!blank) c.DrawText("お見積書", 28 * k, 45 * k, font, p);
            p.Color = new SKColor(200, 50, 45); p.Style = SKPaintStyle.Stroke; p.StrokeWidth = 8;
            if (stamp) c.DrawCircle(170 * k, 42 * k, 80, p);
        }
        return TestPages.Jpeg(b);
    }

    private static async Task Until(Func<bool> done, string what)
    {
        for (var i = 0; i < 1500; i++) { if (done()) return; await Task.Delay(10); Dispatcher.UIThread.RunJobs(); }
        Assert.Fail("時間切れ: " + what);
    }

    [Fact]
    public Task スキャンして前後を比べて保存する() => Session.Dispatch<bool>(async () =>
    {
        using var scanner = new FakeScanner(Document(1.8, stamp: true), Document(-0.9), Document(1.2), Document(0, blank: true));
        Store.Save(new AppSettings { ScannerHost = scanner.Host, SaveFolder = Path.Combine(_dir, "out"), NameTemplate = "見積", Scan = new ScanSettings { Dpi = 200 } });
        string? opened = null;
        using var vm = new MainViewModel(Store) { OpenFolder = f => opened = f };
        var window = new MainWindow { DataContext = vm, Width = 1200, Height = 1700 };
        window.Show();
        vm.FinishAskingCommand.Execute(null);
        await vm.ConnectOnStartAsync();
        Assert.True(vm.IsConnected, vm.ScannerStatus);
        Shot(window, "1_start.png");

        Assert.Equal((1, true, false), (vm.Step, vm.ScanIsNext, vm.SaveIsNext));
        await vm.ScanCommand.ExecuteAsync(null);
        Assert.Equal((3, false, true), (vm.Step, vm.ScanIsNext, vm.SaveIsNext));
        Assert.Equal([false, false, true, true], vm.Steps.Select(s => s.IsOpen));
        Assert.Equal([false, false, true, true], vm.Steps.Select(s => s.IsNow));
        await FitsMacScreen(window);
        Assert.Equal(4, vm.Pages.Count);
        Assert.All(vm.ScanSteps, s => Assert.Equal("✓", s.Mark));
        Assert.EndsWith("に接続しました", vm.ScanSteps[0].Text);
        Assert.Contains("ADF 2枚目の裏を読み取りました", vm.ScanSteps.Select(s => s.Text));
        Assert.DoesNotContain(vm.ScanSteps, s => s.Text.Contains("3枚目")); // もうない紙は出さない
        Assert.False(vm.Pages[3].Included);
        Assert.All(vm.Pages, p => Assert.Equal("A4", p.Analysis.PaperLabel));
        Assert.Equal([OutputColor.Color, OutputColor.Gray, OutputColor.Gray, OutputColor.Gray], vm.Pages.Select(p => p.Color));
        await Until(() => vm.After != null, "プレビュー");
        Assert.Equal(vm.Before!.PixelSize, vm.After!.PixelSize);
        Shot(window, "2_scanned.png");
        window.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Dark;
        Shot(window, "3_dark.png");

        // 押している間だけ、全体が片方になる。ボタンの外で離しても戻る
        var viewer = window.FindControl<CompareView>("Viewer")!;
        foreach (var (name, side) in new[] { ("HoldBefore", CompareView.Side.Before), ("HoldAfter", CompareView.Side.After) })
        {
            var b = window.FindControl<Button>(name)!;
            var at = b.TranslatePoint(new Point(b.Bounds.Width / 2, b.Bounds.Height / 2), window)!.Value;
            window.MouseDown(at, Avalonia.Input.MouseButton.Left);
            Assert.Equal(side, viewer.Only);
            Shot(window, $"11_{name}.png");
            window.MouseMove(at + new Vector(0, 300));
            window.MouseUp(at + new Vector(0, 300), Avalonia.Input.MouseButton.Left);
            Assert.Null(viewer.Only);
        }

        // 仕上がりの見本を選ぶ。傾きなどの設定は変えない
        await Until(() => vm.Looks.All(l => l.Sample != null), "見本");
        Assert.Equal("おすすめ", vm.Looks.Single(l => l.IsActive).Look.Name);
        vm.Deskew = false;
        vm.UseLookCommand.Execute(vm.Looks[1]);
        Assert.Equal((100, false, true), (vm.Pages[1].Corrections.Whiten, vm.Deskew, vm.Looks[1].IsActive));
        vm.Deskew = true;
        vm.UseLookCommand.Execute(vm.Looks[0]);
        Assert.Equal(new Corrections(), vm.Corrections);

        // 一旦オフにしても、選んだ補正は残る
        vm.CorrectionsOn = false;
        Assert.All(vm.Pages, p => Assert.Equal((0, false, true, 80), (p.Effective.Whiten, p.Effective.Deskew, p.Effective.Crop, p.Corrections.Whiten)));
        Assert.False(vm.Comparing);
        await Task.Delay(1500);
        Shot(window, "6_off.png");
        vm.CorrectionsOn = true;
        window.FindControl<Expander>("FineTune")!.IsExpanded = true;
        await Task.Delay(400);
        Shot(window, "7_fine.png");
        Assert.All(vm.Pages, p => Assert.Equal(p.Corrections, p.Effective));

        // 「このページだけ」はほかのページを変えない
        vm.OnlyThisPage = true;
        vm.Whiten = 10;
        Assert.Equal(10, vm.Pages[0].Corrections.Whiten);
        Assert.Equal(80, vm.Pages[1].Corrections.Whiten);
        vm.OnlyThisPage = false;
        vm.Whiten = 90;
        Assert.All(vm.Pages, p => Assert.Equal(90, p.Corrections.Whiten));

        vm.TurnRightCommand.Execute(null);
        vm.MoveDownCommand.Execute(null);
        Assert.Equal([1, 2, 3, 4], vm.Pages.Select(p => p.Number));
        Assert.True(vm.HasUnsaved);

        // 2ページ目の絵をつかんで、1ページ目の上へ。次に、一番下へ
        var list = window.FindControl<ListBox>("PageList")!;
        Point At(int i, double y)
        {
            Dispatcher.UIThread.RunJobs();
            var c = list.ContainerFromIndex(i)!;
            return c.TranslatePoint(new Point(c.Bounds.Width / 2, c.Bounds.Height * y), window)!.Value;
        }
        void Drag(Point from, Point to, bool cancel = false)
        {
            window.MouseDown(from, Avalonia.Input.MouseButton.Left);
            window.MouseMove(from + (to - from) / 2);
            window.MouseMove(to);
            if (cancel) window.KeyPressQwerty(Avalonia.Input.PhysicalKey.Escape, Avalonia.Input.RawInputModifiers.None);
            else Shot(window, "5_drag.png");
            window.MouseUp(to, Avalonia.Input.MouseButton.Left);
        }
        var before = vm.Pages.ToArray();
        Drag(At(1, 0.4), At(0, 0.1), cancel: true);
        Assert.Equal(before, vm.Pages);
        Drag(At(1, 0.4), At(0, 0.1));
        Assert.Equal([before[1], before[0], before[2], before[3]], vm.Pages);
        Assert.Same(before[1], vm.SelectedPage);
        Assert.Equal([1, 2, 3, 4], vm.Pages.Select(p => p.Number));
        Drag(At(0, 0.4), At(1, 0.9));
        Assert.Equal(before, vm.Pages);
        Assert.False(window.FindControl<Border>("DropLine")!.IsVisible);
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.Equal((1, true, false), (vm.Step, vm.ScanIsNext, vm.SaveIsNext));
        Shot(window, "9_saved.png");

        // 保存したあとのスキャンは、続きか別の書類かを聞く
        await vm.ScanCommand.ExecuteAsync(null);
        Assert.True(vm.IsAskingNext);
        Assert.Equal(4, vm.Pages.Count);
        Shot(window, "10_next.png");
        vm.CancelNextCommand.Execute(null);
        Assert.Equal((false, 4), (vm.IsBlocked, vm.Pages.Count));
        Assert.False(vm.HasUnsaved, vm.Message);
        Assert.Equal(Path.Combine(_dir, "out"), opened);
        var pdf = Assert.Single(Directory.GetFiles(Path.Combine(_dir, "out")));
        Assert.Equal("見積.pdf", Path.GetFileName(pdf));
        Assert.Contains("/Count 3", System.Text.Encoding.Latin1.GetString(File.ReadAllBytes(pdf)));
        if (Environment.GetEnvironmentVariable("SCANHUNTER_SHOTS") is { } d) File.Copy(pdf, Path.Combine(d, "out.pdf"), true);

        await vm.ScanCommand.ExecuteAsync(null);
        await vm.ScanMoreCommand.ExecuteAsync(null); // ADF は空になったので、原稿台の1枚が届く
        Assert.Equal((5, 3, false), (vm.Pages.Count, vm.Step, vm.IsBlocked));
        await vm.ScanCommand.ExecuteAsync(null); // 保存していないページがあるうちは、聞かずに足す
        Assert.Equal((6, false), (vm.Pages.Count, vm.IsAskingNext));
        await vm.SaveCommand.ExecuteAsync(null);
        await vm.ScanCommand.ExecuteAsync(null);
        await vm.ScanAsNewCommand.ExecuteAsync(null);
        Assert.Equal((1, 3, false), (vm.Pages.Count, vm.Step, vm.IsBlocked));
        window.DataContext = null;
        return true; // 値を返す形でないと、最後まで待ってもらえない
    }, CancellationToken.None);

    [Fact]
    public Task 設定ボタンは中身を表示し_次の起動でも残る() => Session.Dispatch(() =>
    {
        using (var vm = new MainViewModel(Store))
        {
            Assert.Equal("サイズ自動・両面・色自動・600dpi・PDF", vm.Presets[0].Detail);
            Assert.True(vm.Presets[0].IsActive);
            vm.SelectedPaper = vm.Papers.First(p => p.Label == "B5");
            Assert.False(vm.Presets[0].IsActive);
            vm.NewPresetName = "ノート";
            vm.AddPresetCommand.Execute(null);
            vm.UsePresetCommand.Execute(vm.Presets[0]);
        }
        using var again = new MainViewModel(Store);
        Assert.Equal("サイズ自動・両面・色自動・600dpi・PDF", again.Summary);
        Assert.Equal(("ノート", "B5・両面・色自動・600dpi・PDF"), (again.Presets[^1].Name, again.Presets[^1].Detail));
        again.UsePresetCommand.Execute(again.Presets[^1]);
        Assert.True(again.Presets[^1].IsActive);
    }, CancellationToken.None);

    [Fact]
    public Task 前に閉じたときの大きさで開く() => Session.Dispatch(() =>
    {
        using (var vm = new MainViewModel(Store))
        {
            var window = new MainWindow { DataContext = vm };
            window.Restore(new WindowPlace(120, 90, 900, 1000, false));
            window.Show();
            window.Width = 1000;
            Dispatcher.UIThread.RunJobs();
            window.Close();
        }
        Assert.Equal((1000, 1000, false), (Store.Load().Window!.Width, Store.Load().Window!.Height, Store.Load().Window!.Maximized));

        using (var vm = new MainViewModel(Store))
        {
            var window = new MainWindow { DataContext = vm };
            window.Restore(vm.Window! with { Maximized = true });
            window.Show();
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(WindowState.Maximized, window.WindowState);
            window.Close();
        }
        var last = Store.Load().Window!;
        Assert.Equal((1000, true), (last.Width, last.Maximized)); // 最大化を解いたときの大きさも残る
    }, CancellationToken.None);

    [Theory]
    [InlineData(-5000, 1600, true)] // 左の画面
    [InlineData(-5000, 100, false)] // 左の画面より上
    [InlineData(200, 200, false)] // 外した画面
    public void 見えない場所には開かない(int x, int y, bool visible) =>
        Assert.Equal(visible, MainWindow.TitleVisible(new WindowPlace(x, y, 1000, 800, false), new PixelRect(-5760, 1502, 5760, 3240)));

    [Fact]
    public void 前の版の設定は一度だけ600dpiにする()
    {
        File.WriteAllText(Path.Combine(_dir, "settings.json"), """
            { "ScannerHost": "10.0.0.9", "Scan": { "Dpi": 300 }, "Presets": [
              { "Name": "控え", "Scan": { "Dpi": 200, "Duplex": false }, "Corrections": {} }, { "Name": "細かく", "Scan": { "Dpi": 1200 }, "Corrections": {} } ] }
            """);
        var s = Store.Load();
        Assert.Equal(("10.0.0.9", 600), (s.ScannerHost, s.Scan.Dpi));
        Assert.Equal([600, 1200], s.Presets.Select(p => p.Scan.Dpi));
        Assert.False(s.Presets[0].Scan.Duplex);
        Store.Save(s with { Scan = s.Scan with { Dpi = 300 } }); // あとで本人が選んだ値は変えない
        Assert.Equal(300, Store.Load().Scan.Dpi);
        Assert.All(new AppSettings().Presets, p => Assert.Equal(600, p.Scan.Dpi));
    }

    [Fact]
    public Task 起動時に設定を1回聞く() => Session.Dispatch(() =>
    {
        using (var vm = new MainViewModel(Store))
        {
            var window = new MainWindow { DataContext = vm, Width = 980, Height = 600 };
            window.Show();
            Assert.True(vm.IsAsking);
            Shot(window, "0_ask.png");
            var start = window.FindControl<Button>("StartButton")!;
            var bottom = start.TranslatePoint(new Point(0, start.Bounds.Height), window)!.Value.Y;
            Assert.InRange(bottom, 0, 600); // 一番小さい窓でも押せる
            vm.SelectedPaper = vm.Papers.First(p => p.Label == "B5");
            window.KeyPressQwerty(Avalonia.Input.PhysicalKey.Enter, Avalonia.Input.RawInputModifiers.None);
            Assert.False(vm.IsAsking);
            vm.AskOnStart = false;
            window.DataContext = null;
        }
        using var again = new MainViewModel(Store);
        Assert.False(again.IsAsking);
        Assert.StartsWith("B5・", again.Summary);
    }, CancellationToken.None);

    [Fact]
    public Task おかしなページが届いても_前のページは残る() => Session.Dispatch<bool>(async () =>
    {
        using var scanner = new FakeScanner(Document(0), [1, 2, 3]);
        Store.Save(new AppSettings { ScannerHost = scanner.Host, AskOnStart = false, Scan = new ScanSettings { Dpi = 200 } });
        using var vm = new MainViewModel(Store);
        await vm.ConnectOnStartAsync();
        await vm.ScanCommand.ExecuteAsync(null);
        Assert.Single(vm.Pages);
        Assert.Contains("届いた1ページは残っています", vm.Message);
        Assert.False(vm.IsScanning);
        return true;
    }, CancellationToken.None);

    [Fact]
    public Task LANにスキャナーがなくても止まらない() => Session.Dispatch<bool>(async () =>
    {
        using var vm = new MainViewModel(Store);
        await vm.ConnectOnStartAsync();
        Assert.False(vm.IsConnected);
        Assert.True(vm.FindCommand.CanExecute(null));
        Assert.Contains("IPアドレスを入れてください", vm.ScannerStatus);
        return true;
    }, CancellationToken.None);

    [Fact]
    public Task 新しい版があれば更新ボタンを出す() => Session.Dispatch<bool>(async () =>
    {
        using var http = new System.Net.HttpListener();
        var l = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        l.Start(); var root = $"http://127.0.0.1:{((System.Net.IPEndPoint)l.LocalEndpoint).Port}/"; l.Stop();
        http.Prefixes.Add(root);
        http.Start();
        using var vm = new MainViewModel(Store, new Updater(new Uri(root), new Version(0, 1, 2), null, "a", UpdaterTests.PublicKey));
        var window = new MainWindow { DataContext = vm, Width = 1280, Height = 860 };
        window.Show();
        var button = window.FindControl<Avalonia.Controls.Button>("UpdateButton")!;
        Assert.False(button.IsVisible);
        var check = vm.CheckUpdateCommand.ExecuteAsync(null);
        var c = await http.GetContextAsync();
        c.Response.Close(System.Text.Encoding.UTF8.GetBytes(
            UpdaterTests.Manifest("0.1.3", new string('0', 64), "a")), true);
        await check;
        Assert.Equal((true, "0.1.3 に更新"), (button.IsVisible, vm.UpdateLabel));
        Shot(window, "4_update.png");
        Assert.False(await vm.DownloadUpdateAsync()); // 開発中の起動では入れ替えない
        Assert.NotEqual("", vm.Message);
        window.DataContext = null;
        return true;
    }, CancellationToken.None);

    [Fact]
    public void 壊れた設定ファイルでも起動でき_元は残す()
    {
        File.WriteAllText(Path.Combine(_dir, "settings.json"), "{ こわれた");
        Assert.Equal(4, Store.Load().Presets.Count);
        Assert.True(File.Exists(Path.Combine(_dir, "settings.json.broken")));
    }

    [Fact]
    public void フォルダーを開くプログラムは場所まで決める()
    {
        if (OperatingSystem.IsLinux()) return;
        Assert.True(Path.IsPathFullyQualified(FolderOpener.Program));
        Assert.True(File.Exists(FolderOpener.Program));
    }

    [Theory]
    [InlineData("a b", true)]
    [InlineData("保存先", true)]
    [InlineData("other", false)]
    public void 開いているフォルダーかを見分ける(string name, bool same)
    {
        var url = new Uri(Path.Combine(_dir, name)).AbsoluteUri;
        Assert.Equal(same, FolderOpener.SameFolder(url, Path.Combine(_dir, same ? name : "x") + Path.DirectorySeparatorChar));
        Assert.False(FolderOpener.SameFolder("", _dir));
        // 実際のエクスプローラーにも問い合わせてみる（Windows だけ）
        if (OperatingSystem.IsWindows()) Assert.False(FolderOpener.IsOpenInExplorer(_dir));
    }

    /// <summary>横長の画面（MacBook Air の大きさ）でも、補正と保存の段、保存のボタンが一度に見える</summary>
    private static async Task FitsMacScreen(MainWindow w)
    {
        var (width, height) = (w.Width, w.Height);
        (w.Width, w.Height) = (1440, 800);
        await Task.Delay(1600); // ボタンの明滅が終わるまで
        Shot(w, "8_mac.png");
        double Bottom(string name) { var c = w.FindControl<Control>(name)!; return c.TranslatePoint(new Point(0, c.Bounds.Height), w)!.Value.Y; }
        Assert.InRange(Bottom("Step4"), 0, Bottom("ScanButton") - 40);
        Assert.InRange(Bottom("SaveButton"), 0, 800);
        (w.Width, w.Height) = (width, height);
        Dispatcher.UIThread.RunJobs();
    }

    private static void Shot(MainWindow w, string name)
    {
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        using var frame = w.CaptureRenderedFrame();
        Assert.NotNull(frame);
        if (Environment.GetEnvironmentVariable("SCANHUNTER_SHOTS") is { } dir) frame.Save(Path.Combine(dir, name), PngBitmapEncoderOptions.Default);
    }
}
