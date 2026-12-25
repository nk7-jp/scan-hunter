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
        Blue = new SolidColorBrush(Color.Parse("#3E7BFA")), White = Brushes.White, Cream = new SolidColorBrush(Color.Parse("#E9CF94")), Black = new SolidColorBrush(Color.Parse("#1B1B1B"));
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
            case "page":
                Sheet(5, 2.5);
                break;
            case "pages": // 重なった紙
                c.DrawRectangle(null, pen, new Rect(2.5, 6, 10, 12), 1, 1);
                c.DrawLine(pen, new Point(5.5, 3.7), new Point(15, 3.7));
                c.DrawLine(pen, new Point(15, 3.7), new Point(15, 15));
                c.DrawLine(pen, new Point(8, 1.5), new Point(17.5, 1.5));
                c.DrawLine(pen, new Point(17.5, 1.5), new Point(17.5, 12.5));
                break;
            case "straight": // 傾いた紙と、まっすぐな紙
                using (c.PushOpacity(0.45))
                using (c.PushTransform(Matrix.CreateTranslation(-10, -10) * Matrix.CreateRotation(-0.3) * Matrix.CreateTranslation(10, 10)))
                    c.DrawRectangle(null, new Pen(ink, 1.2, new DashStyle([2, 1.5], 0)), new Rect(4.5, 3, 11, 14), 1, 1);
                Sheet(5, 2.5);
                break;
            case "turn": // 向きを直した「A」と矢印
                c.DrawGeometry(null, pen, Geometry.Parse("M 3.2,12.5 A 7.3,7.3 0 1 1 10,17.3"));
                c.DrawGeometry(ink, null, Geometry.Parse("M 10.6,14.4 L 10.6,20 L 6.6,17.2 Z"));
                c.DrawGeometry(null, pen, Geometry.Parse("M 7,13 L 10,5.8 L 13,13 M 8.1,10.6 L 11.9,10.6"));
                break;
            case "crop": // 切り抜きの枠
                c.DrawGeometry(null, new Pen(ink, 1.8), Geometry.Parse("M 5.5,1.5 L 5.5,14.5 L 18.5,14.5 M 1.5,5.5 L 14.5,5.5 L 14.5,18.5"));
                break;
            case "whiten": // 黄ばんだ紙が白くなる
                c.DrawRectangle(Cream, null, new Rect(4, 2.5, 12, 15), 1, 1);
                using (c.PushClip(new Rect(10, 0, 10, 20))) c.DrawRectangle(White, null, new Rect(4, 2.5, 12, 15), 1, 1);
                c.DrawRectangle(null, pen, new Rect(4, 2.5, 12, 15), 1, 1);
                break;
            case "bleed": // うしろに透ける文字
                using (c.PushOpacity(0.35)) c.DrawGeometry(null, new Pen(ink, 1.8), Geometry.Parse("M 17.5,16 L 13,4 L 8.5,16 M 15.9,12 L 10.1,12"));
                c.DrawGeometry(null, new Pen(ink, 1.8), Geometry.Parse("M 2,16 L 6.5,4 L 11,16 M 3.6,12 L 9.4,12"));
                break;
            case "bold": // 細い字から太い字へ
                c.DrawGeometry(null, new Pen(ink, 0.9), Geometry.Parse("M 1.5,15 L 4.5,7 L 7.5,15 M 2.6,12.2 L 6.4,12.2"));
                c.DrawGeometry(null, new Pen(ink, 2.6), Geometry.Parse("M 9.3,16 L 13.7,4.5 L 18.1,16 M 10.8,12.4 L 16.6,12.4"));
                break;
            case "sun":
                c.DrawEllipse(null, pen, center, 3.6, 3.6);
                for (var i = 0; i < 8; i++)
                {
                    var (sin, cos) = Math.SinCos(i * Math.PI / 4);
                    c.DrawLine(pen, new Point(10 + cos * 6, 10 + sin * 6), new Point(10 + cos * 8.4, 10 + sin * 8.4));
                }
                break;
            case "compare": // 左右で濃さの違う紙と境目
                c.DrawRectangle(null, pen, new Rect(2.5, 4, 15, 12), 1, 1);
                using (c.PushOpacity(0.45)) c.DrawRectangle(ink, null, new Rect(2.5, 4, 7.5, 12));
                c.DrawLine(pen, new Point(10, 1.5), new Point(10, 18.5));
                break;
            case "before": // 全体が補正前（うすい紙）
                using (c.PushOpacity(0.45)) c.DrawRectangle(ink, null, new Rect(2.5, 4, 15, 12), 1, 1);
                c.DrawRectangle(null, pen, new Rect(2.5, 4, 15, 12), 1, 1);
                break;
            case "after": // 全体が補正後（白い紙）
                c.DrawRectangle(null, pen, new Rect(2.5, 4, 15, 12), 1, 1);
                break;
            case "eye":
                c.DrawGeometry(null, pen, Geometry.Parse("M 1.8,10 Q 10,1.5 18.2,10 Q 10,18.5 1.8,10 Z"));
                c.DrawEllipse(ink, null, center, 2.6, 2.6);
                break;
            case "left" or "right": // 回す矢印
                using (c.PushTransform(Kind == "left" ? Matrix.CreateScale(-1, 1) * Matrix.CreateTranslation(20, 0) : Matrix.Identity))
                {
                    c.DrawGeometry(null, new Pen(ink, 1.8), Geometry.Parse("M 15.2,14.6 A 6.8,6.8 0 1 1 15.6,6.8"));
                    c.DrawGeometry(ink, null, Geometry.Parse("M 17.8,2.8 L 17.8,9.2 L 11.6,8.4 Z"));
                }
                break;
            case "up" or "down":
                using (c.PushTransform(Kind == "down" ? Matrix.CreateScale(1, -1) * Matrix.CreateTranslation(0, 20) : Matrix.Identity))
                    c.DrawGeometry(null, new Pen(ink, 1.8), Geometry.Parse("M 10,17 L 10,3.5 M 4.5,9 L 10,3.5 L 15.5,9"));
                break;
            case "trash":
                c.DrawGeometry(null, pen, Geometry.Parse("M 3,5.5 L 17,5.5 M 7.5,5.5 L 7.5,3 L 12.5,3 L 12.5,5.5 M 4.8,5.5 L 5.8,17.5 L 14.2,17.5 L 15.2,5.5 M 8.3,8.5 L 8.6,14.5 M 11.7,8.5 L 11.4,14.5"));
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
