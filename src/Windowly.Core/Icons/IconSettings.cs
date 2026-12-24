namespace Windowly.Core.Icons;

/// <summary>What the user decided for one app, by the name it has in Start.</summary>
public sealed record IconChoice
{
    public string App { get; set; } = "";

    /// <summary>A picture to use instead of the app's icon. Empty means: leave the app's own icon as it is.</summary>
    public string Picture { get; set; } = "";
}

public sealed record IconSettings
{
    /// <summary>Whether Start shows Windowly's icons.</summary>
    public bool InStart { get; set; }

    /// <summary>Apps that don't get an automatic icon.</summary>
    public IReadOnlyList<IconChoice> Choices { get; set; } = [];

    public IconChoice? For(string app) => Choices.FirstOrDefault(c => c.App.Equals(app, StringComparison.OrdinalIgnoreCase));

    /// <param name="picture">A picture, an empty text for the original icon, or null for an automatic one.</param>
    public IconSettings Choose(string app, string? picture)
    {
        var others = Choices.Where(c => !c.App.Equals(app, StringComparison.OrdinalIgnoreCase));
        return this with { Choices = picture is null ? [.. others] : [.. others, new IconChoice { App = app, Picture = picture }] };
    }

    public IconSettings Normalized() => this with
    {
        Choices = (Choices ?? []).Where(c => c is not null && !string.IsNullOrWhiteSpace(c.App)).DistinctBy(c => c.App.ToLowerInvariant())
            .Select(c => c with { Picture = c.Picture ?? "" }).ToArray(),
    };
}
