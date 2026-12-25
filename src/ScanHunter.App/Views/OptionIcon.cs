using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;

namespace ScanHunter.App.Views;

/// <summary>選択ボタンに付ける小さな絵。線は文字と同じ色で描く。</summary>
public sealed class OptionIcon : Control
{
    public static readonly StyledProperty<string?> KindProperty = AvaloniaProperty.Register<OptionIcon, string?>(nameof(Kind));
    public string? Kind { get => GetValue(KindProperty); set => SetValue(KindProperty, value); }

    static OptionIcon() => AffectsRender<OptionIcon>(KindProperty, TextElement.ForegroundProperty);

    private static readonly IBrush Red = new SolidColorBrush(Color.Parse("#E5484D")), Green = new SolidColorBrush(Color.Parse("#30A46C")),
        Blue = new SolidColorBrush(Color.Parse("#3E7BFA")), White = Brushes.White, Black = new SolidColorBrush(Color.Parse("#1B1B1B"));
    private static readonly IBrush Grays = new LinearGradientBrush
    {
        StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative), EndPoint = new RelativePoint(1, 0, RelativeUnit.Relative),
        GradientStops = { new GradientStop(Colors.White, 0), new GradientStop(Color.Parse("#2A2A2A"), 1) },
    };

    public override void Render(DrawingContext c)
    {
        var ink = TextElement.GetForeground(this) ?? Brushes.Gray;
        using var _ = c.PushTransform(Matrix.CreateScale(Bounds.Width / 20, Bounds.Height / 20));
        var pen = new Pen(ink, 1.5);
        var thin = new Pen(ink, 1.2);
        var center = new Point(10, 10);
        switch (Kind)
        {
            case "simplex": // 1枚の紙。裏は使わない
                Sheet(5, 2.5);
                break;
            case "duplex": // 表と裏の2枚
                c.DrawRectangle(null, pen, new Rect(8, 2, 9.5, 12.5), 1, 1);
                using (c.PushOpacity(0.45))
                    for (var y = 5; y <= 11; y += 3) c.DrawLine(thin, new Point(14, y), new Point(16, y));
                c.DrawRectangle(Brushes.Transparent, pen, new Rect(2.5, 5.5, 9.5, 12.5), 1, 1);
                for (var y = 9; y <= 15; y += 3) c.DrawLine(thin, new Point(4.7, y), new Point(9.8, y));
                break;
            case "pdf": // 角を折った紙に赤い帯
                Page();
                c.DrawRectangle(Red, null, new Rect(2, 9.5, 11, 5.5), 1, 1);
                break;
            case "jpeg": // 山と太陽の写真
                Photo();
                break;
            case "png": // 市松模様の写真
                using (c.PushOpacity(0.35))
                    for (var i = 0; i < 6; i++) c.DrawRectangle(ink, null, new Rect(2.5 + i % 3 * 5 + (i > 2 ? 2.5 : 0), i > 2 ? 10 : 4, 2.5, 6));
                Photo();
                break;
            case "save": // 受け皿に入る矢印
                c.DrawLine(pen, new Point(10, 2.5), new Point(10, 12));
                c.DrawLine(pen, new Point(6, 8.2), new Point(10, 12.2));
                c.DrawLine(pen, new Point(14, 8.2), new Point(10, 12.2));
                c.DrawLine(pen, new Point(3, 12.5), new Point(3, 17));
                c.DrawLine(pen, new Point(3, 17), new Point(17, 17));
                c.DrawLine(pen, new Point(17, 17), new Point(17, 12.5));
                break;
            case "scan": // 紙と読み取りの光
                c.DrawRectangle(null, pen, new Rect(5, 2, 10, 16), 1, 1);
                c.DrawLine(new Pen(ink, 2), new Point(1.5, 10), new Point(18.5, 10));
                break;
            case "color":
                c.DrawEllipse(Red, null, new Point(10, 6.6), 4.6, 4.6);
                using (c.PushOpacity(0.88))
                {
                    c.DrawEllipse(Green, null, new Point(6.4, 12.6), 4.6, 4.6);
                    c.DrawEllipse(Blue, null, new Point(13.6, 12.6), 4.6, 4.6);
                }
                break;
            case "gray":
                c.DrawEllipse(Grays, pen, center, 7.2, 7.2);
                break;
            case "bw":
                c.DrawEllipse(White, null, center, 7.2, 7.2);
                using (c.PushClip(new Rect(10, 0, 10, 20))) c.DrawEllipse(Black, null, center, 7.2, 7.2);
                c.DrawEllipse(null, pen, center, 7.2, 7.2);
                break;
        }

        void Page()
        {
            c.DrawLine(pen, new Point(5, 2), new Point(12, 2));
            c.DrawLine(pen, new Point(12, 2), new Point(16, 6));
            c.DrawLine(pen, new Point(16, 6), new Point(16, 18));
            c.DrawLine(pen, new Point(16, 18), new Point(5, 18));
            c.DrawLine(pen, new Point(5, 18), new Point(5, 2));
        }

        void Photo()
        {
            c.DrawRectangle(null, pen, new Rect(2, 3.5, 16, 13), 1.5, 1.5);
            c.DrawEllipse(ink, null, new Point(6.3, 7.3), 1.4, 1.4);
            c.DrawLine(pen, new Point(3, 15), new Point(8, 10.5));
            c.DrawLine(pen, new Point(8, 10.5), new Point(11, 13));
            c.DrawLine(pen, new Point(11, 13), new Point(13.5, 9.5));
            c.DrawLine(pen, new Point(13.5, 9.5), new Point(17, 13.5));
        }

        void Sheet(double x, double y)
        {
            c.DrawRectangle(null, pen, new Rect(x, y, 10, 15), 1, 1);
            for (var i = 0; i < 3; i++) c.DrawLine(thin, new Point(x + 2.5, y + 4 + i * 3.5), new Point(x + 7.5, y + 4 + i * 3.5));
        }
    }
}
