namespace Windowly.Core;

/// <summary>
/// A named arrangement of widgets with their look. It never holds what is written in notes, only
/// which note goes where, so applying an old layout can't bring back old text.
/// </summary>
public sealed record SavedLayout
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public WidgetLook Look { get; set; }
    public string CustomColor { get; set; } = WidgetSettings.DefaultCustomColor;
    public IReadOnlyList<WidgetItem> Items { get; set; } = [];
}

/// <summary>Saving and applying layouts.</summary>
public static class Layouts
{
    public const int MaxNameLength = 40;

    /// <summary>The desktop as it is now, without the notes' text.</summary>
    public static SavedLayout Capture(this WidgetSettings s, string id = "", string name = "") => new()
    {
        Id = id, Name = name, Look = s.Look, CustomColor = s.CustomColor, Items = s.Items.Select(WithoutText).ToArray(),
    };

    public static WidgetSettings SaveLayout(this WidgetSettings s, string name) =>
        s with { Layouts = [.. s.Layouts, s.Capture(WidgetSettings.NewId(), name.Trim())] };

    /// <summary>Makes a saved layout look like the desktop does now.</summary>
    public static WidgetSettings UpdateLayout(this WidgetSettings s, string id) =>
        s with { Layouts = s.Layouts.Select(l => l.Id == id ? s.Capture(l.Id, l.Name) : l).ToArray() };

    public static WidgetSettings DeleteLayout(this WidgetSettings s, string id) =>
        s with { Layouts = s.Layouts.Where(l => l.Id != id).ToArray() };

    /// <summary>True when applying the layout would change nothing.</summary>
    public static bool IsShowing(this WidgetSettings s, SavedLayout layout) =>
        s.Look == layout.Look && (s.Look != WidgetLook.Custom || s.CustomColor == layout.CustomColor) &&
        s.Items.Count == layout.Items.Count && s.Items.Select(WithoutText).ToHashSet().SetEquals(layout.Items);

    public static WidgetSettings ApplyLayout(this WidgetSettings s, string id) =>
        s.Layouts.FirstOrDefault(l => l.Id == id) is { } layout ? s.Show(layout) : s;

    /// <summary>Goes back to what was there before the last layout. Doing it twice returns to that layout.</summary>
    public static WidgetSettings UndoLayout(this WidgetSettings s) => s.Previous is { } previous ? s.Show(previous) : s;

    private static WidgetSettings Show(this WidgetSettings s, SavedLayout layout)
    {
        var notes = s.Items.Concat(s.PutAway).Where(i => i.Family == WidgetFamily.Notes).ToDictionary(n => n.Id);
        var items = layout.Items.Select(i => i.Family == WidgetFamily.Notes && notes.Remove(i.Id, out var note)
            ? note with { Kind = i.Kind, Column = i.Column, Row = i.Row } : i).ToArray();
        return s with { Previous = s.Capture(), Look = layout.Look, CustomColor = layout.CustomColor, Items = items, PutAway = [.. notes.Values] };
    }

    /// <summary>Puts a note back on the desktop. Nothing changes when there is no room for it.</summary>
    public static WidgetSettings BringBack(this WidgetSettings s, string id, WidgetGrid grid) =>
        s.PutAway.FirstOrDefault(n => n.Id == id) is { } note && grid.FindSpot(note, s.Items) is { } spot
            ? s with { Items = [.. s.Items, note with { Column = spot.Column, Row = spot.Row }], PutAway = s.PutAway.Where(n => n.Id != id).ToArray() }
            : s;

    internal static WidgetItem WithoutText(WidgetItem item) =>
        item.Family == WidgetFamily.Notes ? item with { Title = "", Text = "", Checklist = false, Edited = null } : item;
}
