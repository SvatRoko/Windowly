using Windowly.Core;

namespace Windowly.Agent.Widgets;

/// <summary>What a photo widget shows: a picture, or a short reason why there is none.</summary>
internal sealed record Photo(string Key, Picture? Picture, string Path, string Title, string When, string Problem);

internal static class PhotoWidget
{
    private const float PillWidth = 84, PillHeight = 34;

    private static (float X, float Y) Pill(float width, float height) => ((width - PillWidth) / 2, height / 2 + 14);

    public static WidgetButton ButtonAt(WidgetItem item, float width, float height, float x, float y)
    {
        var (left, top) = Pill(width, height);
        return item.Source.Length == 0 && x >= left && x <= left + PillWidth && y >= top && y <= top + PillHeight ? WidgetButton.Choose : WidgetButton.None;
    }

    public static void DrawBody(Graphics.Canvas c, WidgetItem item, float width, float height, WidgetPalette p, Photo? photo, WidgetButton hover)
    {
        c.Tile(width, height, 26, p);
        if (item.Source.Length == 0)
        {
            Scene(c, width / 2, height / 2 - 22, 44, p.Ink);
            var (x, y) = Pill(width, height);
            c.Bar(x, y, PillWidth, PillHeight, PillHeight / 2, p.Chip);
            if (hover == WidgetButton.Choose) c.Bar(x, y, PillWidth, PillHeight, PillHeight / 2, p.Ink with { Opacity = .12 });
            c.TextCentered("Choose", x + PillWidth / 2, y + PillHeight / 2, 14, 600, p.Ink);
            return;
        }
        if (photo is null) return; // still loading, usually for a blink
        if (photo.Picture is not { } picture)
        {
            Scene(c, width / 2, height / 2 - 14, 44, p.Sub);
            c.TextCentered(photo.Problem, width / 2, height / 2 + 28, 13, 400, p.Sub);
            return;
        }
        c.Image(picture, 0, 0, width, height, 26);
        if (item.Kind == WidgetKind.LargePhoto && (photo.Title + photo.When).Length > 0)
        {
            Paint white = new(new(255, 255, 255));
            var both = photo.Title.Length > 0 && photo.When.Length > 0;
            c.Shade(width, height, height - (both ? 102 : 84), 26);
            if (photo.When.Length > 0) c.Text(photo.When, 20, height - 35.3f, 13, 400, white, maxWidth: width - 40);
            if (photo.Title.Length > 0) c.Text(photo.Title, 20, height - (both ? 57.9f : 40.6f), 17, 600, white, maxWidth: width - 40);
        }
        c.Edge(width, height, 26, new(new(255, 255, 255), .14));
    }

    /// <summary>A small framed landscape, standing in for a photo.</summary>
    private static void Scene(Graphics.Canvas c, float x, float y, float size, Paint ink)
    {
        var soft = ink with { Opacity = ink.Opacity * .22 };
        float h = size * .78f, left = x - size / 2, top = y - h / 2;
        c.Bar(left, top, size, h, size * .16f, soft);
        c.Circle(left + size * .3f, top + h * .33f, size * .085f, ink);
        c.Icon([[(4, 17), (9.5f, 11.5f), (12.5f, 14.4f), (16, 9.5f), (20, 14.6f), (20, 17)]], left, y - size / 2 - size * .02f, size, ink);
    }

    /// <summary>Finds and loads the picture due now. Runs on a worker thread and never throws.</summary>
    public static Photo Load(WidgetItem item, string key, long turn, int width, int height)
    {
        try
        {
            if (File.Exists(item.Source))
            {
                var (picture, taken) = PictureLoader.FromFile(item.Source, width, height);
                return new(key, picture, item.Source, "", When(taken), "");
            }
            if (!Directory.Exists(item.Source)) return new(key, null, "", "", "", "Not found");

            // Pictures that exist only in the cloud are left alone, so nothing gets downloaded.
            const FileAttributes cloudOnly = (FileAttributes)0x400000 | FileAttributes.Offline;
            var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, MaxRecursionDepth = 6, AttributesToSkip = FileAttributes.Hidden | FileAttributes.System | cloudOnly };
            var files = PhotoRotation.Order(Directory.EnumerateFiles(item.Source, "*", options).Where(PhotoRotation.IsPhoto).Take(20_000), item.Id);
            for (var i = 0; i < Math.Min(files.Count, 8); i++)
            {
                var file = files[(int)(((turn + i) % files.Count + files.Count) % files.Count)];
                try
                {
                    var (picture, taken) = PictureLoader.FromFile(file, width, height);
                    return new(key, picture, file, Path.GetFileName(Path.GetDirectoryName(file)) ?? "", When(taken), "");
                }
                catch (Exception e) { Log.Write($"Skipping a photo that can't be read ({Path.GetExtension(file)}): {e.Message}"); }
            }
            return new(key, null, "", "", "", files.Count == 0 ? "No photos here" : "Can't be read");
        }
        catch (Exception e)
        {
            Log.Write($"Could not load a photo: {e.Message}");
            return new(key, null, "", "", "", "Can't be read");
        }
    }

    private static string When(DateTime? taken) => taken is { } t ? LocalTime.Month(t, withYear: t.Year != DateTime.Now.Year) : "";
}
