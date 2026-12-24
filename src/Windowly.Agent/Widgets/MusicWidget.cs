using TerraFX.Interop.DirectX;
using TerraFX.Interop.Windows;
using Windowly.Core;

namespace Windowly.Agent.Widgets;

/// <summary>Parts of a widget that react to a click.</summary>
internal enum WidgetButton { None, Previous, Play, Next, Choose }

/// <summary>The three music tiles. Measurements are in widget units, taken from the approved design.</summary>
internal static unsafe class MusicWidget
{
    private const float ButtonSize = 44;

    private static readonly (float, float)[][] PlayIcon = [[(8, 5), (8, 19), (19, 12)]];
    private static readonly (float, float)[][] PauseIcon = [[(7, 5), (10, 5), (10, 19), (7, 19)], [(14, 5), (17, 5), (17, 19), (14, 19)]];
    private static readonly (float, float)[][] PreviousIcon = [[(19, 6), (19, 18), (11, 12)], [(11, 6), (11, 18), (3, 12)]];
    private static readonly (float, float)[][] NextIcon = [[(5, 6), (5, 18), (13, 12)], [(13, 6), (13, 18), (21, 12)]];

    // The progress bar of the medium tile.
    public const float BarX = 162, BarY = 76.6f, BarWidth = 162, BarHeight = 4;

    public static bool HasProgress(WidgetKind kind, Track? track) => kind == WidgetKind.MediumMusic && track is { Length.Ticks: > 0 };

    private static (float X, float Y)? Place(WidgetKind kind, WidgetButton button) => (kind, button) switch
    {
        (WidgetKind.SmallMusic, WidgetButton.Play) => (100, 16),
        (WidgetKind.MediumMusic, WidgetButton.Previous) => (162, 100),
        (WidgetKind.MediumMusic, WidgetButton.Play) => (221, 100),
        (WidgetKind.MediumMusic, WidgetButton.Next) => (280, 100),
        _ => null,
    };

    private static bool Works(WidgetButton button, Track? track) => button switch
    {
        WidgetButton.Previous => track?.CanPrevious == true,
        WidgetButton.Next => track?.CanNext == true,
        _ => true,
    };

    public static WidgetButton ButtonAt(WidgetKind kind, float x, float y, Track? track)
    {
        foreach (var button in (ReadOnlySpan<WidgetButton>)[WidgetButton.Previous, WidgetButton.Play, WidgetButton.Next])
        {
            if (Place(kind, button) is not { } at || !Works(button, track)) continue;
            float dx = x - at.X - ButtonSize / 2, dy = y - at.Y - ButtonSize / 2;
            if (dx * dx + dy * dy <= ButtonSize * ButtonSize / 4) return button;
        }
        return WidgetButton.None;
    }

    public static void DrawBody(Graphics.Canvas c, WidgetKind kind, float width, float height, WidgetPalette p, Track? track, WidgetButton hover)
    {
        c.Tile(width, height, 26, p);
        var title = track?.Title ?? "Nothing playing";
        var artist = track is null ? "Open Spotify" : track.Artist;
        switch (kind)
        {
            case WidgetKind.CoverMusic:
                if (track?.Cover is { } cover)
                {
                    c.Image(cover, 0, 0, width, height, 26);
                    c.Edge(width, height, 26, new(new(255, 255, 255), .14));
                }
                else Note(c, width / 2, height / 2, 56, p.Sub);
                return;
            case WidgetKind.SmallMusic:
                Cover(c, track, 16, 16, 72, 12, p);
                c.Text(title, 16, 108.1f, 14, 600, p.Ink, maxWidth: 128);
                c.Text(artist, 16, 126.7f, 13, 400, p.Sub, maxWidth: 128);
                break;
            default:
                Cover(c, track, 16, 16, 128, 14, p);
                c.Text(title, BarX, 16, 17, 600, p.Ink, maxWidth: BarWidth);
                c.Text(artist, BarX, 38.6f, 14, 400, p.Sub, maxWidth: BarWidth);
                c.Bar(BarX, BarY, BarWidth, BarHeight, 2, p.Chip);
                break;
        }
        foreach (var button in (ReadOnlySpan<WidgetButton>)[WidgetButton.Previous, WidgetButton.Play, WidgetButton.Next])
        {
            if (Place(kind, button) is not { } at) continue;
            float cx = at.X + ButtonSize / 2, cy = at.Y + ButtonSize / 2, icon = kind == WidgetKind.SmallMusic ? 20 : 22;
            if (button == WidgetButton.Play) c.Circle(cx, cy, ButtonSize / 2, p.Chip);
            if (button == hover) c.Circle(cx, cy, ButtonSize / 2, p.Ink with { Opacity = .12 });
            var shape = button switch
            {
                WidgetButton.Previous => PreviousIcon,
                WidgetButton.Next => NextIcon,
                _ => track?.Playing == true ? PauseIcon : PlayIcon,
            };
            var ink = Works(button, track) ? p.Ink : p.Ink with { Opacity = .35 };
            c.Icon(shape, cx - icon / 2, cy - icon / 2, icon, ink);
        }
    }

    private static void Cover(Graphics.Canvas c, Track? track, float x, float y, float size, float radius, WidgetPalette p)
    {
        if (track?.Cover is { } cover)
        {
            c.Image(cover, x, y, size, size, radius);
            return;
        }
        c.Bar(x, y, size, size, radius, p.Chip);
        Note(c, x + size / 2, y + size / 2, size * .42f, p.Sub);
    }

    /// <summary>A pair of beamed notes, centered on a point.</summary>
    private static void Note(Graphics.Canvas c, float x, float y, float size, Paint paint)
    {
        var solid = paint with { Opacity = 1 }; // overlapping see-through parts would show their seams
        float s = size / 24, left = x - 12 * s, top = y - 12 * s;
        c.Circle(left + 5 * s, top + 19.5f * s, 3.5f * s, solid);
        c.Circle(left + 18 * s, top + 17 * s, 3.5f * s, solid);
        c.Icon([[(7.6f, 5.2f), (20.6f, 2.2f), (20.6f, 5.4f), (7.6f, 8.4f)]], left, top, size, solid);
        c.Line(left + 7.6f * s, top + 5.2f * s, left + 7.6f * s, top + 19.5f * s, 1.8f * s, solid);
        c.Line(left + 20.6f * s, top + 2.2f * s, left + 20.6f * s, top + 17 * s, 1.8f * s, solid);
    }

    /// <summary>
    /// Adds the played part of the bar as its own layer, uncovered from the left by a clip. Moving
    /// the clip costs far less than drawing the tile again.
    /// </summary>
    public static ComPtr<IDCompositionRectangleClip> AddProgress(Graphics g, IDCompositionVisual2* root, float scale, WidgetPalette p, Track track)
    {
        using ComPtr<IDCompositionVisual2> bar = default;
        Graphics.Check(g.Composition->CreateVisual(bar.GetAddressOf()));
        bar.Get()->SetOffsetX(BarX * scale);
        bar.Get()->SetOffsetY(BarY * scale);
        g.Draw(bar.Get(), BarWidth, BarHeight, scale, c => c.Bar(0, 0, BarWidth, BarHeight, 2, p.Ink));
        ComPtr<IDCompositionRectangleClip> clip = default;
        Graphics.Check(g.Composition->CreateRectangleClip(clip.GetAddressOf()));
        clip.Get()->SetTop(0);
        clip.Get()->SetLeft(0);
        clip.Get()->SetBottom(MathF.Ceiling(BarHeight * scale));
        SetProgress(clip.Get(), scale, track);
        Graphics.Check(bar.Get()->SetClip((IDCompositionClip*)clip.Get()));
        Graphics.AddOnTop(root, bar.Get());
        return clip;
    }

    public static void SetProgress(IDCompositionRectangleClip* clip, float scale, Track track) =>
        Graphics.Check(clip->SetRight((float)(BarWidth * scale * track.Progress)));

    /// <summary>How long the bar takes to grow by half a pixel, the smallest step worth showing.</summary>
    public static uint StepMilliseconds(float scale, Track track) =>
        (uint)Math.Clamp(track.Length.TotalMilliseconds / (BarWidth * scale * 2 * Math.Max(.1, track.Speed)), 500, 10_000);
}
