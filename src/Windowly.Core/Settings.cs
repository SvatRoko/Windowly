using System.Text.Json;
using System.Text.Json.Serialization;
using Windowly.Core.Icons;

namespace Windowly.Core;

// Setters, not init: the source-generated JSON reader ignores the defaults of init properties missing from the file.
public sealed record Settings
{
    public bool StartAtSignIn { get; set; } = true;
    public ThemeSettings Theme { get; set; } = new();
    public WindowSettings Windows { get; set; } = new();
    public WidgetSettings Widgets { get; set; } = new();
    public IconSettings Icons { get; set; } = new();
    public DockSettings Dock { get; set; } = new();

    /// <summary>Replaces missing or out-of-range values, since the file can be edited by hand.</summary>
    public Settings Normalized() => this with
    {
        Theme = (Theme ?? new()).Normalized(),
        Windows = (Windows ?? new()).Normalized(),
        Widgets = (Widgets ?? new()).Normalized(),
        Icons = (Icons ?? new()).Normalized(),
        Dock = (Dock ?? new()).Normalized(),
    };

    public string ToJson() => JsonSerializer.Serialize(this, SettingsWriter.Json.Settings);
}

public sealed record ThemeSettings
{
    public const string DefaultAccent = "#0A84FF";
    public const string DefaultFont = "Segoe UI Variable Text, Segoe UI";
    public const int MaxCornerRadius = 24;

    public string Accent { get; set; } = DefaultAccent;
    public int CornerRadius { get; set; } = 14;
    public string FontFamily { get; set; } = DefaultFont;

    public ThemeSettings Normalized() => this with
    {
        Accent = Rgb.TryParse(Accent, out var c) ? c.ToString() : DefaultAccent,
        CornerRadius = Math.Clamp(CornerRadius, 0, MaxCornerRadius),
        FontFamily = string.IsNullOrWhiteSpace(FontFamily) ? DefaultFont : FontFamily.Trim(),
    };
}

[JsonSourceGenerationOptions(
    WriteIndented = true,
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    PropertyNameCaseInsensitive = true,
    ReadCommentHandling = JsonCommentHandling.Skip,
    AllowTrailingCommas = true,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(Settings))]
internal sealed partial class SettingsJson : JsonSerializerContext;

internal static class SettingsWriter
{
    /// <summary>Writes characters such as + and é as themselves, since people read and edit this file.</summary>
    public static readonly SettingsJson Json = new(new JsonSerializerOptions(SettingsJson.Default.Options)
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    });
}