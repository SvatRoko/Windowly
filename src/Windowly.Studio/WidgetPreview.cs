using System.Globalization;
using System.Windows;
using System.Windows.Media;
using Windowly.Core;

namespace Windowly.Studio;

/// <summary>A half-size picture of a widget in the chosen look. The desktop draws the real one.</summary>
internal sealed class WidgetPreview : FrameworkElement
{
    private readonly WidgetKind _kind;
    private readonly WidgetPalette _palette;
    private readonly double _width, _height;
    private const double Zoom = .5;

    public WidgetPreview(WidgetKind kind, WidgetPalette palette)
    {
        (_kind, _palette) = (kind, palette);
        var (columns, rows) = WidgetItem.SpanOf(kind);
        (_width, _height) = (WidgetGrid.Length(columns), WidgetGrid.Length(rows));
        Width = _width * Zoom;
        Height = _height * Zoom;
        IsHitTestVisible = false;
    }

    protected override void OnRender(DrawingContext dc)
    {
        dc.PushTransform(new ScaleTransform(Zoom, Zoom));
        dc.DrawRoundedRectangle(new LinearGradientBrush(Color(_palette.Top), Color(_palette.Bottom), 80),
            new Pen(Brush(_palette.Edge), 1), new Rect(.5, .5, _width - 1, _height - 1), 26, 26);

        var now = DateTime.Now;
        var time = now.ToString(CultureInfo.CurrentCulture.DateTimeFormat.ShortTimePattern.Replace("tt", "").Trim());
        switch (_kind)
        {
            case WidgetKind.DigitalClock:
                Text(dc, now.ToString("dddd"), 18, 18, 14, FontWeights.SemiBold, _palette.Accent);
                Text(dc, time, 18, 68, 48, FontWeights.Light, _palette.Ink);
                Text(dc, now.ToString("M"), 18, 124, 13, FontWeights.Normal, _palette.Sub);
                break;
            case WidgetKind.FullClock:
                Text(dc, now.ToString("dddd"), 20, 28, 14, FontWeights.SemiBold, _palette.Accent);
                Text(dc, time, 20, 41, 58, FontWeights.Light, _palette.Ink);
                Text(dc, now.ToString("M"), 20, 113, 14, FontWeights.Normal, _palette.Sub);
                Face(dc, 260, 80, 124, now);
                break;
            case WidgetKind.AnalogClock: Face(dc, 80, 80, 136, now); break;
            case WidgetKind.LargeClock: Face(dc, 170, 170, 300, now); break;
            case WidgetKind.SmallMusic:
                Cover(dc, new Rect(16, 16, 72, 72), 12);
                Text(dc, "Song title", 16, 108, 14, FontWeights.SemiBold, _palette.Ink);
                Text(dc, "Artist", 16, 126.5, 13, FontWeights.Normal, _palette.Sub);
                Pause(dc, 122, 38);
                break;
            case WidgetKind.CoverMusic: Cover(dc, new Rect(0, 0, _width, _height), 26); break;
            case WidgetKind.MediumMusic:
                Cover(dc, new Rect(16, 16, 128, 128), 14);
                Text(dc, "Song title", 162, 16, 17, FontWeights.SemiBold, _palette.Ink);
                Text(dc, "Artist", 162, 38.6, 14, FontWeights.Normal, _palette.Sub);
                dc.DrawRoundedRectangle(Brush(_palette.Chip), null, new Rect(162, 76.6, 162, 4), 2, 2);
                dc.DrawRoundedRectangle(Brush(_palette.Ink), null, new Rect(162, 76.6, 62, 4), 2, 2);
                Pause(dc, 243, 122);
                Arrows(dc, 184, 122, -1);
                Arrows(dc, 302, 122, 1);
                break;
            case WidgetKind.SmallPhoto or WidgetKind.MediumPhoto or WidgetKind.LargePhoto: Landscape(dc); break;
        }
        dc.Pop();
    }

    private static void Cover(DrawingContext dc, Rect r, double radius)
    {
        dc.PushClip(new RectangleGeometry(r, radius, radius));
        dc.DrawRectangle(new LinearGradientBrush(Hex("#F0A25E"), Hex("#C9503C"), 90), null, r);
        dc.DrawEllipse(new SolidColorBrush(Hex("#FFE3B0")), null, new Point(r.X + r.Width * .66, r.Y + r.Height * .36), r.Width * .13, r.Width * .13);
        dc.DrawEllipse(new SolidColorBrush(Hex("#8E2F35")), null, new Point(r.X + r.Width * .85, r.Y + r.Height * 1.08), r.Width * .62, r.Height * .4);
        dc.DrawEllipse(new SolidColorBrush(Hex("#43182C")), null, new Point(r.X + r.Width * .12, r.Y + r.Height * 1.12), r.Width * .66, r.Height * .39);
        dc.Pop();
    }

    private void Landscape(DrawingContext dc)
    {
        double w = _width, h = _height;
        dc.PushClip(new RectangleGeometry(new Rect(0, 0, w, h), 26, 26));
        dc.DrawRectangle(new SolidColorBrush(Hex("#F2C9A6")), null, new Rect(0, 0, w, h));
        dc.DrawEllipse(new SolidColorBrush(Hex("#FFF1D6")), null, new Point(w * .66, h * .28), h * .08, h * .08);
        dc.DrawGeometry(new SolidColorBrush(Hex("#8C7A93")), null, Hill((0, .5), (.2, .28), (.32, .42), (.5, .18), (.7, .42), (.82, .3), (1, .5)));
        dc.DrawGeometry(new SolidColorBrush(Hex("#4E5A6E")), null, Hill((0, .56), (.3, .5), (.6, .55), (1, .49)));
        dc.DrawRectangle(new SolidColorBrush(Hex("#C99A8C")), null, new Rect(0, h * .62, w, h * .38));
        dc.DrawGeometry(new SolidColorBrush(Hex("#2C3345")), null, Hill((0, .88), (.3, .84), (.62, .91), (1, .83)));
        dc.Pop();

        Geometry Hill(params (double X, double Y)[] points)
        {
            var figure = new PathFigure { StartPoint = new Point(0, h), IsClosed = true };
            foreach (var (x, y) in points) figure.Segments.Add(new LineSegment(new Point(x * w, y * h), false));
            figure.Segments.Add(new LineSegment(new Point(w, h), false));
            return new PathGeometry([figure]);
        }
    }

    private void Pause(DrawingContext dc, double x, double y)
    {
        dc.DrawEllipse(Brush(_palette.Chip), null, new Point(x, y), 22, 22);
        dc.DrawRoundedRectangle(Brush(_palette.Ink), null, new Rect(x - 5.3, y - 7.1, 4.2, 14.2), .7, .7);
        dc.DrawRoundedRectangle(Brush(_palette.Ink), null, new Rect(x + 1.1, y - 7.1, 4.2, 14.2), .7, .7);
    }

    private void Arrows(DrawingContext dc, double x, double y, int direction)
    {
        foreach (var start in (ReadOnlySpan<double>)[-7, .5])
        {
            var figure = new PathFigure { StartPoint = new Point(x + direction * start, y - 6), IsClosed = true };
            figure.Segments.Add(new LineSegment(new Point(x + direction * start, y + 6), false));
            figure.Segments.Add(new LineSegment(new Point(x + direction * (start + 7.8), y), false));
            dc.DrawGeometry(Brush(_palette.Ink), null, new PathGeometry([figure]));
        }
    }

    private static Color Hex(string text) => (Color)ColorConverter.ConvertFromString(text);

    private void Face(DrawingContext dc, double cx, double cy, double size, DateTime now)
    {
        var s = size / 200;
        dc.DrawEllipse(Brush(_palette.Dial), null, new Point(cx, cy), 98 * s, 98 * s);
        for (var i = 0; i < 12; i++) Turned(i * 30, () => dc.DrawRectangle(Brush(_palette.Ink), null, new Rect(cx - 1.5 * s, cy - 92 * s, 3 * s, 11 * s)));
        var t = now.TimeOfDay.TotalSeconds;
        Turned(t / 120, () => dc.DrawRectangle(Brush(_palette.Ink), null, new Rect(cx - 3 * s, cy - 48 * s, 6 * s, 52 * s)));
        Turned(t / 10, () => dc.DrawRectangle(Brush(_palette.Ink), null, new Rect(cx - 2 * s, cy - 78 * s, 4 * s, 82 * s)));
        Turned(t * 6, () => dc.DrawRectangle(Brush(_palette.Hand), null, new Rect(cx - .8 * s, cy - 84 * s, 1.6 * s, 106 * s)));
        dc.DrawEllipse(Brush(_palette.Hand), null, new Point(cx, cy), 5.5 * s, 5.5 * s);

        void Turned(double angle, Action draw)
        {
            dc.PushTransform(new RotateTransform(angle % 360, cx, cy));
            draw();
            dc.Pop();
        }
    }

    private void Text(DrawingContext dc, string text, double x, double y, double size, FontWeight weight, Paint paint) =>
        dc.DrawText(new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            new Typeface(new FontFamily("Segoe UI Variable Display, Segoe UI"), FontStyles.Normal, weight, FontStretches.Normal),
            size, Brush(paint), VisualTreeHelper.GetDpi(this).PixelsPerDip), new Point(x, y));

    private static Color Color(Paint p) => System.Windows.Media.Color.FromArgb((byte)Math.Round(p.Opacity * 255), p.Color.R, p.Color.G, p.Color.B);
    private static SolidColorBrush Brush(Paint p) => new(Color(p));
}
