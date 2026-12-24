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

    private readonly DayOfWeek _weekStart;

    public WidgetPreview(WidgetKind kind, WidgetPalette palette, DayOfWeek weekStart)
    {
        (_kind, _palette, _weekStart) = (kind, palette, weekStart);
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
            case WidgetKind.DayCalendar:
                Text(dc, now.ToString("dddd"), 18, 18, 14, FontWeights.SemiBold, _palette.Accent);
                Text(dc, now.Day.ToString(), 17, 31, 46, FontWeights.Light, _palette.Ink);
                Text(dc, "Dinner", 18, 108, 13, FontWeights.SemiBold, _palette.Ink);
                Text(dc, "All evening", 18, 125.5, 12, FontWeights.Normal, _palette.Sub);
                break;
            case WidgetKind.MonthCalendar:
                Text(dc, now.ToString("MMMM"), 18, 13, 13, FontWeights.SemiBold, _palette.Accent);
                Month(dc, 12, 31, 136, 120, 11, 18, now);
                break;
            case WidgetKind.MediumCalendar:
                Text(dc, now.ToString("dddd"), 20, 16, 14, FontWeights.SemiBold, _palette.Accent);
                Text(dc, now.Day.ToString(), 19, 31, 34, FontWeights.Light, _palette.Ink);
                Entry(dc, "Dinner", "All evening", 20, 113);
                Month(dc, 177, 13, 150, 134, 11, 19, now);
                break;
            case WidgetKind.LargeCalendar:
                Text(dc, now.ToString("MMMM"), 28, 18, 18, FontWeights.SemiBold, _palette.Accent);
                Month(dc, 18, 46, 304, 211, 14, 28, now);
                dc.DrawRectangle(Brush(_palette.Line), null, new Rect(18, 278.5, 304, 1));
                Entry(dc, "Dinner", "All evening", 28, 291);
                Entry(dc, "Morning walk", "Tomorrow", 175, 291);
                break;
            case WidgetKind.SmallNote:
                Text(dc, "Today", 18, 18, 14, FontWeights.SemiBold, _palette.Accent);
                Ticks(dc, 18, 52, 32, 14, "Call Mom", "Buy bread", "Wrap gifts");
                break;
            case WidgetKind.MediumNote:
                Text(dc, "Books to read", 20, 18, 14, FontWeights.SemiBold, _palette.Accent);
                Text(dc, "The Left Hand of Darkness,", 20, 43, 15, FontWeights.Normal, _palette.Ink);
                Text(dc, "Piranesi, and the one about lighthouses.", 20, 65, 15, FontWeights.Normal, _palette.Ink);
                Text(dc, "Edited today", 20, 126, 12, FontWeights.Normal, _palette.Sub);
                break;
            case WidgetKind.LargeNote:
                Text(dc, "Before the trip", 20, 20, 18, FontWeights.SemiBold, _palette.Accent);
                Ticks(dc, 20, 54, 53, 16, "Book the train", "Pack the camera", "Download playlists", "Water the plants", "Charge the headphones");
                break;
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

    private void Month(DrawingContext dc, double x, double y, double width, double height, double size, double dot, DateTime now)
    {
        var weeks = Agenda.Month(now, _weekStart);
        double column = width / 7, row = height / (weeks.Count + 1);
        for (var i = 0; i < 7; i++)
            Middle(CultureInfo.CurrentCulture.DateTimeFormat.AbbreviatedDayNames[((int)_weekStart + i) % 7][..1], x + column * (i + .5), y + row / 2, _palette.Sub);
        for (var w = 0; w < weeks.Count; w++)
            for (var i = 0; i < 7; i++)
            {
                if (weeks[w][i] is not { } day) continue;
                var (cx, cy, today) = (x + column * (i + .5), y + row * (w + 1.5), day == now.Date);
                if (today) dc.DrawEllipse(Brush(_palette.Accent), null, new Point(cx, cy), dot / 2, dot / 2);
                Middle(day.Day.ToString(), cx, cy, today ? _palette.OnAccent : _palette.Ink);
            }

        void Middle(string text, double cx, double cy, Paint paint)
        {
            var t = Format(text, size, FontWeights.Normal, paint);
            dc.DrawText(t, new Point(cx - t.Width / 2, cy + .35 * size - t.Baseline));
        }
    }

    private void Entry(DrawingContext dc, string title, string when, double x, double y)
    {
        dc.DrawRoundedRectangle(Brush(_palette.Accent), null, new Rect(x, y + 1.5, 4, 28), 2, 2);
        Text(dc, title, x + 13, y - 1, 13, FontWeights.SemiBold, _palette.Ink);
        Text(dc, when, x + 13, y + 15, 12, FontWeights.Normal, _palette.Sub);
    }

    private void Ticks(DrawingContext dc, double x, double y, double row, double size, params string[] things)
    {
        for (var i = 0; i < things.Length; i++)
        {
            var middle = y + row * (i + .5);
            if (i > 0) dc.DrawEllipse(null, new Pen(Brush(_palette.Ink), 1.5), new Point(x + 9, middle), 8, 8);
            else
            {
                dc.DrawEllipse(Brush(_palette.Ink), null, new Point(x + 9, middle), 8.75, 8.75);
                var pen = new Pen(Brush(_palette.Top with { Opacity = 1 }), 1.8);
                dc.DrawLine(pen, new Point(x + 5.4, middle + .3), new Point(x + 7.8, middle + 2.7));
                dc.DrawLine(pen, new Point(x + 7.8, middle + 2.7), new Point(x + 12.6, middle - 2.3));
            }
            var text = Format(things[i], size, FontWeights.Normal, i == 0 ? _palette.Sub : _palette.Ink);
            if (i == 0) text.SetTextDecorations(TextDecorations.Strikethrough);
            dc.DrawText(text, new Point(x + 28, middle - text.Height / 2 - .8));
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
        dc.DrawText(Format(text, size, weight, paint), new Point(x, y));

    private FormattedText Format(string text, double size, FontWeight weight, Paint paint) => new(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
        new Typeface(new FontFamily("Segoe UI Variable Display, Segoe UI"), FontStyles.Normal, weight, FontStretches.Normal),
        size, Brush(paint), VisualTreeHelper.GetDpi(this).PixelsPerDip);

    private static Color Color(Paint p) => System.Windows.Media.Color.FromArgb((byte)Math.Round(p.Opacity * 255), p.Color.R, p.Color.G, p.Color.B);
    private static SolidColorBrush Brush(Paint p) => new(Color(p));
}
