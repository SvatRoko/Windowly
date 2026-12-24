using TerraFX.Interop.DirectX;
using TerraFX.Interop.Windows;
using Windowly.Core;

namespace Windowly.Agent.Widgets;

/// <summary>All four clocks. Measurements are in widget units, taken from the approved design.</summary>
internal static unsafe class ClockWidget
{
    /// <summary>True when the widget shows text that changes every minute.</summary>
    public static bool HasText(WidgetKind kind) => kind is WidgetKind.DigitalClock or WidgetKind.FullClock;

    public static bool HasHands(WidgetKind kind) => Dial(kind) is not null;

    private static (float Size, float X, float Y)? Dial(WidgetKind kind) => kind switch
    {
        WidgetKind.AnalogClock => (136, 12, 12),
        WidgetKind.FullClock => (124, 198, 18),
        WidgetKind.LargeClock => (300, 20, 20),
        _ => null,
    };

    public static void DrawBody(Graphics.Canvas c, WidgetKind kind, float width, float height, WidgetPalette p, DateTime now)
    {
        c.Tile(width, height, 26, p);
        if (kind == WidgetKind.DigitalClock)
        {
            c.Text(LocalTime.Weekday(now), 18, 18, 14, 600, p.Accent);
            c.Text(LocalTime.Time(now), 18, 74.7f, 48, 300, p.Ink, 50, -1);
            c.Text(LocalTime.Date(now), 18, 124.7f, 13, 400, p.Sub);
        }
        else if (kind == WidgetKind.FullClock)
        {
            c.Text(LocalTime.Weekday(now), 20, 28.4f, 14, 600, p.Accent);
            c.Text(LocalTime.Time(now), 20, 47, 58, 300, p.Ink, 66, -1.5f);
            c.Text(LocalTime.Date(now), 20, 113, 14, 400, p.Sub);
        }
        if (Dial(kind) is not { } dial) return;

        // The face is designed on a 200-unit circle.
        float s = dial.Size / 200, cx = dial.X + dial.Size / 2, cy = dial.Y + dial.Size / 2;
        c.Circle(cx, cy, 98 * s, p.Dial);
        for (var i = 0; i < 60; i++)
        {
            var (sin, cos) = MathF.SinCos(i * MathF.PI / 30);
            var hour = i % 5 == 0;
            float inner = (hour ? 81 : 87) * s, outer = 92 * s;
            var paint = hour ? p.Ink : p.Ink with { Opacity = p.Ink.Opacity * .45 };
            c.Line(cx + outer * sin, cy - outer * cos, cx + inner * sin, cy - inner * cos, (hour ? 3 : 1.4f) * s, paint);
        }
        if (kind != WidgetKind.LargeClock) return;
        for (var i = 1; i <= 12; i++)
        {
            var (sin, cos) = MathF.SinCos(i * MathF.PI / 6);
            c.TextCentered(i.ToString(), cx + 67 * s * sin, cy - 67 * s * cos, 19 * s, 600, p.Ink);
        }
    }

    /// <summary>
    /// Adds the hands above the body. Each is drawn once, pointing up, and then turned by the
    /// compositor. Clocks behind other windows hold still. With Windows animations off there is no
    /// second hand, and the others step each minute.
    /// </summary>
    public static void AddHands(Graphics g, IDCompositionVisual2* root, WidgetKind kind, float scale, WidgetPalette p, DateTime now, bool seconds, bool animate)
    {
        if (Dial(kind) is not { } dial) return;
        float s = dial.Size / 200, cx = (dial.X + dial.Size / 2) * scale, cy = (dial.Y + dial.Size / 2) * scale;
        var time = now.TimeOfDay.TotalSeconds;

        Hand(6, 48, 4, 0, p.Ink, 43200);
        Hand(4, 78, 4, 0, p.Ink, 3600);
        if (seconds) Hand(1.6f, 84, 22, 5.5f, p.Hand, 60);
        else Hand(0, 5.5f, 5.5f, 5.5f, p.Hand, 60);

        void Hand(float width, float tip, float tail, float hub, Paint paint, int period)
        {
            const float margin = 2; // clear edge, so the turned hand stays smooth
            float half = MathF.Max(width / 2, hub) * s + margin, up = tip * s + margin, down = MathF.Max(tail, hub) * s + margin;

            using ComPtr<IDCompositionVisual2> pivot = default, turn = default, picture = default;
            Graphics.Check(g.Composition->CreateVisual(pivot.GetAddressOf()));
            Graphics.Check(g.Composition->CreateVisual(turn.GetAddressOf()));
            Graphics.Check(g.Composition->CreateVisual(picture.GetAddressOf()));
            pivot.Get()->SetOffsetX(cx);
            pivot.Get()->SetOffsetY(cy);
            picture.Get()->SetOffsetX(-half * scale);
            picture.Get()->SetOffsetY(-up * scale);
            picture.Get()->SetBitmapInterpolationMode(DCOMPOSITION_BITMAP_INTERPOLATION_MODE.DCOMPOSITION_BITMAP_INTERPOLATION_MODE_LINEAR);
            g.Draw(picture.Get(), half * 2, up + down, scale, c =>
            {
                if (width > 0) c.Bar(half - width * s / 2, up - tip * s, width * s, (tip + tail) * s, .6f * s, paint);
                if (hub > 0) c.Circle(half, up, hub * s, paint);
            });

            using ComPtr<IDCompositionRotateTransform> rotation = default;
            Graphics.Check(g.Composition->CreateRotateTransform(rotation.GetAddressOf()));
            var angle = (float)(time % period / period * 360);
            if (animate)
            {
                using ComPtr<IDCompositionAnimation> sweep = default;
                Graphics.Check(g.Composition->CreateAnimation(sweep.GetAddressOf()));
                Graphics.Check(sweep.Get()->AddCubic(0, angle, 360f / period, 0, 0));
                Graphics.Check(rotation.Get()->SetAngle(sweep.Get()));
            }
            else Graphics.Check(rotation.Get()->SetAngle(angle));
            Graphics.Check(turn.Get()->SetTransform((IDCompositionTransform*)rotation.Get()));

            Graphics.AddOnTop(turn.Get(), picture.Get());
            Graphics.AddOnTop(pivot.Get(), turn.Get());
            Graphics.AddOnTop(root, pivot.Get());
        }
    }
}
