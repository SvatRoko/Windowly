namespace Windowly.Core;

/// <summary>A keyboard shortcut such as Ctrl+Alt+Shift+Home. Modifier values match Win32 RegisterHotKey.</summary>
public readonly record struct Shortcut(uint Modifiers, uint Key)
{
    public const uint Alt = 1, Ctrl = 2, Shift = 4, Win = 8;

    private static readonly (string Name, uint Key)[] NamedKeys =
    [
        ("Space", 0x20), ("PageUp", 0x21), ("PageDown", 0x22), ("End", 0x23), ("Home", 0x24),
        ("Left", 0x25), ("Up", 0x26), ("Right", 0x27), ("Down", 0x28), ("Insert", 0x2D), ("Delete", 0x2E),
    ];

    /// <summary>Shift alone isn't enough: the shortcut would swallow normal typing.</summary>
    public bool IsUsable => (Modifiers & (Alt | Ctrl | Win)) != 0 && KeyName(Key) is not null;

    public static bool TryParse(string? text, out Shortcut shortcut)
    {
        shortcut = default;
        if (string.IsNullOrWhiteSpace(text)) return false;
        uint modifiers = 0, key = 0;
        foreach (var part in text.Split('+', StringSplitOptions.TrimEntries))
        {
            var modifier = part.ToLowerInvariant() switch
            {
                "ctrl" or "control" => Ctrl, "alt" => Alt, "shift" => Shift, "win" or "windows" => Win, _ => 0u,
            };
            if (modifier != 0) { modifiers |= modifier; continue; }
            if (key != 0 || (key = ParseKey(part)) == 0) return false;
        }
        shortcut = new(modifiers, key);
        return shortcut.IsUsable;
    }

    private static uint ParseKey(string part)
    {
        if (part.Length == 1 && char.IsAsciiLetterOrDigit(part[0])) return char.ToUpperInvariant(part[0]);
        if (part.Length is 2 or 3 && part[0] is 'F' or 'f' && uint.TryParse(part.AsSpan(1), out var f) && f is >= 1 and <= 24)
            return 0x6F + f;
        return NamedKeys.FirstOrDefault(k => k.Name.Equals(part, StringComparison.OrdinalIgnoreCase)).Key;
    }

    private static string? KeyName(uint key) => key switch
    {
        >= 'A' and <= 'Z' or >= '0' and <= '9' => ((char)key).ToString(),
        >= 0x70 and <= 0x87 => $"F{key - 0x6F}",
        _ => NamedKeys.FirstOrDefault(k => k.Key == key).Name,
    };

    public override string ToString() =>
        ((Modifiers & Win) != 0 ? "Win+" : "") + ((Modifiers & Ctrl) != 0 ? "Ctrl+" : "") +
        ((Modifiers & Alt) != 0 ? "Alt+" : "") + ((Modifiers & Shift) != 0 ? "Shift+" : "") + (KeyName(Key) ?? "?");
}
