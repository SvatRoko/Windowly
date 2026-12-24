namespace Windowly.Core;

/// <summary>
/// Notes are plain text. In a checklist every line is one thing to do, and finished lines start
/// with "[x] ", so switching between the two never loses a word.
/// </summary>
public static class Note
{
    private const string Mark = "[x] ";

    public readonly record struct Entry(int Line, string Text, bool Done);

    public static IReadOnlyList<Entry> Entries(string text) =>
        Lines(text).Select((line, i) => new Entry(i, line.StartsWith(Mark) ? line[Mark.Length..] : line, line.StartsWith(Mark)))
            .Where(e => !string.IsNullOrWhiteSpace(e.Text)).ToArray();

    /// <summary>
    /// Entries that fit in some rows. When there are too many, open ones come first and the last row
    /// is left to say how many more there are.
    /// </summary>
    public static (IReadOnlyList<Entry> Shown, int More) Fit(string text, int rows)
    {
        var all = Entries(text);
        if (all.Count <= rows) return (all, 0);
        return (all.OrderBy(e => e.Done).Take(rows - 1).ToArray(), all.Count - rows + 1);
    }

    public static string Toggle(string text, int line)
    {
        var lines = Lines(text);
        if (line < 0 || line >= lines.Length) return text;
        lines[line] = lines[line].StartsWith(Mark) ? lines[line][Mark.Length..] : Mark + lines[line];
        return string.Join('\n', lines);
    }

    /// <summary>The text without its ticks, for reading and editing.</summary>
    public static string Plain(string text) => string.Join('\n', Lines(text).Select(l => l.StartsWith(Mark) ? l[Mark.Length..] : l));

    /// <summary>Puts ticks back on edited text: lines that say the same as before stay finished.</summary>
    public static string KeepTicks(string edited, string before)
    {
        var done = Entries(before).Where(e => e.Done).Select(e => e.Text).ToList();
        return string.Join('\n', Lines(edited).Select(l => done.Remove(l) ? Mark + l : l));
    }

    public static bool IsEmpty(WidgetItem note) => string.IsNullOrWhiteSpace(note.Title) && string.IsNullOrWhiteSpace(note.Text);

    private static string[] Lines(string text) => text.ReplaceLineEndings("\n").Split('\n');
}
