using Windowly.Core;

namespace Windowly.Agent.Widgets;

/// <summary>Notes and checklists. Measurements are in widget units, taken from the approved design.</summary>
internal static class NoteWidget
{
    private readonly record struct Look(float X, float Right, float TitleSize, float TextSize, float LineHeight, float TextTop, float RowTop, float RowHeight, int Rows);

    private static Look Of(WidgetItem item, int count)
    {
        var titled = !string.IsNullOrWhiteSpace(item.Title);
        if (item.Kind != WidgetKind.LargeNote)
        {
            var wide = item.Kind == WidgetKind.MediumNote;
            var rows = titled ? 3 : 4;
            return new(wide ? 20 : 18, wide ? 20 : 18, 14, wide ? 15 : 14, wide ? 22 : 20, titled ? 42.6f : 17, titled ? 52 : 16, 32, rows);
        }
        // Rows are roomy for a few entries and move closer together as the list grows.
        float top = titled ? 54 : 18, space = 326 - top;
        var row = Math.Clamp(space / Math.Max(1, count), 32, titled ? 53 : 50);
        return new(20, 20, 18, 16, 24, titled ? 54 : 19, top, row, (int)(space / row + .01f));
    }

    /// <summary>The first circle's button; the others follow in order.</summary>
    public const WidgetButton FirstTick = (WidgetButton)100;

    public static WidgetButton ButtonAt(WidgetItem item, float width, float height, float x, float y)
    {
        if (Note.IsEmpty(item)) return MathF.Abs(x - width / 2) <= 42 && MathF.Abs(y - height / 2 - 31) <= 17 ? WidgetButton.Choose : WidgetButton.None;
        if (!item.Checklist) return WidgetButton.None;
        var look = Of(item, Note.Entries(item.Text).Count);
        var row = (int)MathF.Floor((y - look.RowTop) / look.RowHeight);
        if (x < look.X - 10 || x > look.X + 28 || y < look.RowTop) return WidgetButton.None;
        var shown = Note.Fit(item.Text, look.Rows).Shown;
        return row < shown.Count ? FirstTick + shown[row].Line : WidgetButton.None;
    }

    public static string Edited(WidgetItem item, DateTime now) => item.Edited is not { } edited ? "" : (now.Date - edited.Date).Days switch
    {
        <= 0 => "Edited today",
        1 => "Edited yesterday",
        _ => "Edited " + LocalTime.Date(edited),
    };

    public static void DrawBody(Graphics.Canvas c, WidgetItem item, float width, float height, WidgetPalette p, DateTime now, WidgetButton hover)
    {
        c.Tile(width, height, 26, p);
        if (Note.IsEmpty(item))
        {
            Page(c, width / 2, height / 2 - 22, p);
            c.Bar(width / 2 - 42, height / 2 + 14, 84, 34, 17, p.Chip);
            if (hover == WidgetButton.Choose) c.Bar(width / 2 - 42, height / 2 + 14, 84, 34, 17, p.Ink with { Opacity = .12 });
            c.TextCentered("Write", width / 2, height / 2 + 31, 14, 600, p.Ink);
            return;
        }
        var look = Of(item, Note.Entries(item.Text).Count);
        var room = width - look.X - look.Right;
        if (!string.IsNullOrWhiteSpace(item.Title))
            c.Text(item.Title, look.X, item.Kind == WidgetKind.LargeNote ? 20 : 18, look.TitleSize, 600, p.Accent, maxWidth: room);

        if (item.Checklist)
        {
            var (shown, more) = Note.Fit(item.Text, look.Rows);
            for (var i = 0; i < shown.Count; i++)
            {
                var entry = shown[i];
                var middle = look.RowTop + look.RowHeight * (i + .5f);
                Tick(c, look.X + 9, middle, entry.Done, hover == FirstTick + entry.Line, p);
                var lineHeight = look.TextSize * 1.33f;
                c.Text(entry.Text, look.X + 28, middle - lineHeight / 2 - .8f, look.TextSize, 400, entry.Done ? p.Sub : p.Ink, lineHeight, maxWidth: room - 28, strike: entry.Done);
            }
            if (more > 0) c.Text($"{more} more", look.X + 28, look.RowTop + look.RowHeight * (shown.Count + .5f) - 8.8f, 13, 400, p.Sub, maxWidth: room - 28);
            return;
        }

        var bottom = height - 18;
        if (item.Kind != WidgetKind.SmallNote && Edited(item, now) is { Length: > 0 } edited)
        {
            c.Text(edited, look.X, height - 34, 12, 400, p.Sub);
            bottom = height - 40;
        }
        c.Paragraph(item.Text.Trim(), look.X, look.TextTop, look.TextSize, 400, p.Ink, look.LineHeight, room, (int)((bottom - look.TextTop + 3) / look.LineHeight));
    }

    private static void Tick(Graphics.Canvas c, float x, float y, bool done, bool hover, WidgetPalette p)
    {
        if (hover) c.Circle(x, y, 14, p.Ink with { Opacity = .12 });
        if (!done) { c.Ring(x, y, 8, 1.5f, p.Ink); return; }
        c.Circle(x, y, 8.75f, p.Ink);
        c.Stroke([(x - 3.6f, y + .3f), (x - 1.2f, y + 2.7f), (x + 3.6f, y - 2.3f)], 1.8f, p.Top with { Opacity = 1 });
    }

    private static void Page(Graphics.Canvas c, float x, float y, WidgetPalette p)
    {
        c.Bar(x - 16, y - 20, 32, 40, 7, p.Chip);
        for (var i = 0; i < 3; i++) c.Bar(x - 9, y - 9.5f + i * 8, i == 2 ? 11 : 18, 2.6f, 1.3f, p.Ink);
    }
}
