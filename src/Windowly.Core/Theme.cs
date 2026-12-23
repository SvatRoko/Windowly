using System.Globalization;

namespace Windowly.Core;

public readonly record struct Rgb(byte R, byte G, byte B)
{
    public static bool TryParse(string? text, out Rgb color)
    {
        color = default;
        if (text is null) return false;
        var hex = text.AsSpan().Trim();
        if (hex.Length != 7 || hex[0] != '#') return false;
        if (!uint.TryParse(hex[1..], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var v)) return false;
        color = new Rgb((byte)(v >> 16), (byte)(v >> 8), (byte)v);
        return true;
    }

    public static Rgb Parse(string text) =>
        TryParse(text, out var c) ? c : throw new FormatException($"'{text}' is not a #RRGGBB color.");

    public override string ToString() => $"#{R:X2}{G:X2}{B:X2}";

    /// <summary>WCAG relative luminance, 0 (black) to 1 (white).</summary>
    public double Luminance
    {
        get
        {
            static double Channel(byte b)
            {
                var c = b / 255.0;
                return c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
            }
            return 0.2126 * Channel(R) + 0.7152 * Channel(G) + 0.0722 * Channel(B);
        }
    }
}

/// <summary>The one look shared by widgets, dock and Studio. Nothing else should define its own colors.</summary>
public sealed record Theme(Rgb Accent, int CornerRadius, string FontFamily)
{
    public static readonly Rgb Background = Rgb.Parse("#1C1C1E");
    public static readonly Rgb Surface = Rgb.Parse("#2C2C2E");
    public static readonly Rgb Raised = Rgb.Parse("#3A3A3C");
    public static readonly Rgb Hairline = Rgb.Parse("#3D3D41");
    public static readonly Rgb Text = Rgb.Parse("#F5F5F7");
    public static readonly Rgb SecondaryText = Rgb.Parse("#A1A1A6");

    public static readonly IReadOnlyList<(string Name, Rgb Color)> Accents =
    [
        ("Blue", Rgb.Parse("#0A84FF")),
        ("Indigo", Rgb.Parse("#7D7AFF")),
        ("Pink", Rgb.Parse("#FF375F")),
        ("Orange", Rgb.Parse("#FF9F0A")),
        ("Green", Rgb.Parse("#30D158")),
        ("Graphite", Rgb.Parse("#98989D")),
    ];

    /// <summary>White text where it is readable (3:1 or better), otherwise dark text.</summary>
    public Rgb OnAccent => 1.05 / (Accent.Luminance + 0.05) >= 3 ? new Rgb(255, 255, 255) : Background;

    public static Theme From(ThemeSettings settings)
    {
        var s = settings.Normalized();
        return new Theme(Rgb.Parse(s.Accent), s.CornerRadius, s.FontFamily);
    }
}
