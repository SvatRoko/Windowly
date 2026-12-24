using Windowly.Core;

namespace Windowly.Core.Tests;

public class SavedLayoutTests
{
    private static readonly WidgetSettings Desktop = new()
    {
        Look = WidgetLook.Dark,
        Items =
        [
            new() { Id = "clock", Kind = WidgetKind.AnalogClock },
            new() { Id = "note", Kind = WidgetKind.SmallNote, Column = 1, Title = "Today", Text = "Buy bread", Checklist = true },
        ],
    };

    private static WidgetSettings Saved => Desktop.SaveLayout(" Work ");
    private static string Id(WidgetSettings s) => s.Layouts[0].Id;

    [Fact]
    public void Saves_places_and_look_but_no_note_text()
    {
        var layout = Saved.Layouts.Single();
        Assert.Equal(("Work", WidgetLook.Dark, 2), (layout.Name, layout.Look, layout.Items.Count));
        Assert.DoesNotContain("bread", new Settings { Widgets = new() { Layouts = Saved.Layouts } }.ToJson());
        Assert.True(Saved.IsShowing(layout));
    }

    [Fact]
    public void Applying_puts_everything_back_with_the_newest_note_text()
    {
        var changed = (Saved with { Look = WidgetLook.Light }).Remove("clock").Edit("note", n => n with { Column = 4, Text = "Buy milk" });
        Assert.False(changed.IsShowing(changed.Layouts[0]));
        var applied = changed.ApplyLayout(Id(changed));
        Assert.True(applied.IsShowing(applied.Layouts[0]));
        var note = applied.Items.Single(i => i.Id == "note");
        Assert.Equal(("Buy milk", 1, true), (note.Text, note.Column, note.Checklist));
    }

    [Fact]
    public void A_note_outside_the_layout_is_put_away_and_can_come_back()
    {
        var empty = (Desktop with { Items = [] }).SaveLayout("Empty") with { Items = Desktop.Items };
        var applied = empty.ApplyLayout(Id(empty)).Normalized();
        Assert.Empty(applied.Items);
        Assert.Equal("Buy bread", applied.PutAway.Single().Text);

        // An editor that is still open keeps saving into it.
        applied = applied.Edit("note", n => n with { Text = "Buy jam" });
        var back = applied.BringBack("note", new WidgetGrid(1000, 800));
        Assert.Equal(("Buy jam", 0), (back.Items.Single().Text, back.PutAway.Count));
        Assert.Equal("Buy jam", applied.UndoLayout().Items.Single(i => i.Id == "note").Text);
    }

    [Fact]
    public void Undo_goes_back_and_undoing_again_returns()
    {
        var other = Saved with { Look = WidgetLook.Light, Items = [new() { Id = "sun", Kind = WidgetKind.SunWeather }] };
        var applied = other.ApplyLayout(Id(other));
        var undone = applied.UndoLayout();
        Assert.Equal((WidgetLook.Light, "sun"), (undone.Look, undone.Items.Single().Id));
        Assert.True(undone.UndoLayout().IsShowing(applied.Layouts[0]));
        Assert.Same(Desktop, Desktop.UndoLayout());
    }

    [Fact]
    public void A_deleted_note_stays_deleted()
    {
        var deleted = Saved.Remove("note");
        Assert.DoesNotContain(deleted.ApplyLayout(Id(deleted)).Items, i => i.Id == "note");
    }

    [Fact]
    public void Update_and_delete_change_only_that_layout()
    {
        var two = Saved.Remove("clock").SaveLayout("Home");
        var updated = two.UpdateLayout(Id(two));
        Assert.Equal([("Work", 1), ("Home", 1)], updated.Layouts.Select(l => (l.Name, l.Items.Count)));
        Assert.Equal("Home", two.DeleteLayout(Id(two)).Layouts.Single().Name);
    }

    [Fact]
    public void Hand_edited_layouts_are_cleaned()
    {
        var s = new WidgetSettings
        {
            Items = [new() { Id = "a", Kind = WidgetKind.SmallNote }],
            PutAway = [new() { Id = "a", Kind = WidgetKind.SmallNote, Text = "keep" }, new() { Id = "b", Kind = WidgetKind.AnalogClock }],
            Layouts = [new() { Id = "x", Name = null!, Items = null! }, new() { Id = "x", Name = "Y", Items = [new() { Id = "n", Kind = WidgetKind.SmallNote, Text = "old" }] }, null!],
        }.Normalized();
        Assert.Equal(2, s.Items.Concat(s.PutAway).Select(i => i.Id).Distinct().Count());
        Assert.Equal("keep", s.PutAway.Single().Text);
        Assert.Equal(2, s.Layouts.Select(l => l.Id).Distinct().Count());
        Assert.Equal("", s.Layouts[1].Items[0].Text);
    }

    [Fact]
    public void Survives_the_settings_file()
    {
        var file = Path.Combine(Path.GetTempPath(), $"windowly-{Guid.NewGuid():N}.json");
        try
        {
            var store = new SettingsStore(file);
            var saved = Saved;
            store.Save(new Settings { Widgets = saved.ApplyLayout(Id(saved)) });
            Assert.True(store.TryLoad(out var loaded));
            Assert.True(loaded.Widgets.IsShowing(loaded.Widgets.Layouts.Single()));
            Assert.NotNull(loaded.Widgets.Previous);
        }
        finally { File.Delete(file); }
    }
}
