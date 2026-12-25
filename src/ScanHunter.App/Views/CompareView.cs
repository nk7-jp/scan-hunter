using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace ScanHunter.App.Views;

/// <summary>
/// 補正の前（左）と後（右）を1枚に重ねて見せる。境目は左右に動かせる。
/// <see cref="Only"/> で片方だけを全体に出せる。ホイールで拡大、ドラッグで移動、ダブルクリックで全体表示。前後は常に同じ位置・同じ倍率。
/// </summary>
public sealed class CompareView : Control
{
    public enum Side { Before, After }

    public static readonly StyledProperty<Bitmap?> BeforeProperty = AvaloniaProperty.Register<CompareView, Bitmap?>(nameof(Before));
    public static readonly StyledProperty<Bitmap?> AfterProperty = AvaloniaProperty.Register<CompareView, Bitmap?>(nameof(After));
    public static readonly StyledProperty<bool> CompareProperty = AvaloniaProperty.Register<CompareView, bool>(nameof(Compare), true);

    public static readonly StyledProperty<Side?> OnlyProperty = AvaloniaProperty.Register<CompareView, Side?>(nameof(Only));

    public Bitmap? Before { get => GetValue(BeforeProperty); set => SetValue(BeforeProperty, value); }
    public Bitmap? After { get => GetValue(AfterProperty); set => SetValue(AfterProperty, value); }
    public bool Compare { get => GetValue(CompareProperty); set => SetValue(CompareProperty, value); }

    /// <summary>片方だけを全体に出す。null なら <see cref="Compare"/> のとおり</summary>
    public Side? Only { get => GetValue(OnlyProperty); set => SetValue(OnlyProperty, value); }

    private double _split = 0.5, _zoom = 1;
    private Vector _pan;
    private bool _dragSplit;
    private Point? _last;

    static CompareView() => AffectsRender<CompareView>(BeforeProperty, AfterProperty, CompareProperty, OnlyProperty);

    public CompareView() => ClipToBounds = true;

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        // 大きさの違うページに移ったら全体表示へ戻す。補正を変えただけなら位置を保つ
        if (change.Property == AfterProperty && change.OldValue is Bitmap a && change.NewValue is Bitmap b && a.PixelSize != b.PixelSize) Fit();
    }

    private void Fit() { _zoom = 1; _pan = default; InvalidateVisual(); }

    private Rect ImageRect(Bitmap b)
    {
        const double margin = 20;
        var k = Math.Min((Bounds.Width - margin * 2) / b.Size.Width, (Bounds.Height - margin * 2) / b.Size.Height);
        k = Math.Max(0.01, k) * _zoom;
        double w = b.Size.Width * k, h = b.Size.Height * k;
        return new Rect((Bounds.Width - w) / 2 + _pan.X, (Bounds.Height - h) / 2 + _pan.Y, w, h);
    }

    private double SplitX(Rect r) => Math.Clamp(r.X + r.Width * _split, Math.Max(0, r.X), Math.Min(Bounds.Width, r.Right));

    public override void Render(DrawingContext ctx)
    {
        ctx.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));
        if (After is not { } after) return;
        var r = ImageRect(after);
        using (ctx.PushRenderOptions(new RenderOptions { BitmapInterpolationMode = BitmapInterpolationMode.HighQuality }))
        {
            if (Only is { } only)
            {
                // 元の画像の用意が間に合っていなければ、補正後のまま（表示の名前も合わせる）
                var isBefore = only == Side.Before && Before != null;
                ctx.DrawImage(isBefore ? Before! : after, r);
                DrawTag(ctx, isBefore ? "補正前" : "補正後", 12, !isBefore);
                return;
            }
            if (Before is not { } before || !Compare) { ctx.DrawImage(after, r); return; }
            var x = SplitX(r);
            using (ctx.PushClip(new Rect(0, 0, x, Bounds.Height))) ctx.DrawImage(before, r);
            using (ctx.PushClip(new Rect(x, 0, Math.Max(0, Bounds.Width - x), Bounds.Height))) ctx.DrawImage(after, r);
            var accent = new SolidColorBrush(Color.Parse("#0B6E72"));
            ctx.DrawLine(new Pen(accent, 2), new Point(x, 0), new Point(x, Bounds.Height));
            var c = new Point(x, Bounds.Height / 2);
            ctx.DrawEllipse(accent, new Pen(Brushes.White, 2), c, 15, 15);
            var arrows = new StreamGeometry();
            using (var g = arrows.Open())
                foreach (var s in new[] { -1, 1 })
                {
                    g.BeginFigure(c + new Vector(s * 4, -5), false); g.LineTo(c + new Vector(s * 9, 0)); g.LineTo(c + new Vector(s * 4, 5)); g.EndFigure(false);
                }
            ctx.DrawGeometry(null, new Pen(Brushes.White, 2), arrows);
        }
        DrawTag(ctx, "補正前", 12, false);
        DrawTag(ctx, "補正後", 12, true);
    }

    private void DrawTag(DrawingContext ctx, string text, double margin, bool right)
    {
        var t = new FormattedText(text, System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            new Typeface(Font()), 12, Brushes.White);
        var w = t.Width + 16;
        var box = new Rect(right ? Bounds.Width - margin - w : margin, margin, w, t.Height + 8);
        ctx.DrawRectangle(new SolidColorBrush(Color.FromArgb(200, 20, 30, 34)), null, box, 4, 4);
        ctx.DrawText(t, box.TopLeft + new Vector(8, 4));
    }

    private FontFamily Font() => Avalonia.Controls.Documents.TextElement.GetFontFamily(this);

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (After == null || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        if (e.ClickCount == 2) { Fit(); return; }
        var p = e.GetPosition(this);
        _dragSplit = Compare && Math.Abs(p.X - SplitX(ImageRect(After))) < 18;
        _last = p;
        e.Pointer.Capture(this);
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (After == null) return;
        var p = e.GetPosition(this);
        var r = ImageRect(After);
        if (_last is not { } last)
        {
            Cursor = new Cursor(Compare && Math.Abs(p.X - SplitX(r)) < 18 ? StandardCursorType.SizeWestEast : StandardCursorType.Arrow);
            return;
        }
        if (_dragSplit) _split = Math.Clamp((p.X - r.X) / r.Width, 0, 1);
        else { _pan += p - last; _last = p; }
        InvalidateVisual();
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e) { base.OnPointerReleased(e); _last = null; }
    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e) { base.OnPointerCaptureLost(e); _last = null; }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        if (After == null) return;
        // カーソルの下の場所が動かないように拡大する
        var next = Math.Clamp(_zoom * Math.Pow(1.2, e.Delta.Y), 0.5, 12);
        var fromCenter = e.GetPosition(this) - new Point(Bounds.Width / 2, Bounds.Height / 2);
        var v = new Vector(fromCenter.X, fromCenter.Y);
        _pan = v - (v - _pan) * (next / _zoom);
        _zoom = next;
        InvalidateVisual();
        e.Handled = true;
    }
}
