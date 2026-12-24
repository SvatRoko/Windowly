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
        }
        dc.Pop();
    }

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
