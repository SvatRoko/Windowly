namespace Windowly.Core;

/// <summary>A named place for a window. Position and size are percentages of the usable screen.</summary>
public sealed record WindowPreset
{
    public const double MinSize = 10;

    public string Name { get; set; } = "";
    public bool Maximized { get; set; }
    public double X { get; set; } = 10;
    public double Y { get; set; } = 7.5;
    public double Width { get; set; } = 80;
    public double Height { get; set; } = 85;

    /// <summary>Optional shortcut that applies this preset to the current window.</summary>
    public string? Shortcut { get; set; }

    public WindowPreset Normalized()
    {
        if (Maximized) return this with { Name = Name.Trim(), X = 0, Y = 0, Width = 100, Height = 100 };
        var w = Math.Clamp(Width, MinSize, 100);
        var h = Math.Clamp(Height, MinSize, 100);
        return this with
        {
            Name = Name.Trim(),
            Width = w,
            Height = h,
            X = Math.Clamp(X, 0, 100 - w),
            Y = Math.Clamp(Y, 0, 100 - h),
        };
    }

    public static WindowPreset Island => new() { Name = "Island", Shortcut = "Ctrl+Alt+Shift+I" };
    public static WindowPreset Maximize => new() { Name = "Maximized", Maximized = true, X = 0, Y = 0, Width = 100, Height = 100, Shortcut = "Ctrl+Alt+Shift+M" };
}

/// <summary>What Windowly does with one app, recognized by its program file name (such as chrome.exe).</summary>
public sealed record AppRule
{
    public string App { get; set; } = "";
    public string? Name { get; set; }

    /// <summary>Where Studio finds the app's icon. Only for show; never used for matching.</summary>
    public string? Source { get; set; }

    /// <summary>The preset to use, or null when the rule only turns shortcuts off.</summary>
    public string? Preset { get; set; }

    /// <summary>Always return to the preset, even after moving the window by hand.</summary>
    public bool Locked { get; set; }

    /// <summary>Leave Windowly's shortcuts to this app while it is in front.</summary>
    public bool ShortcutsOff { get; set; }

    public AppRule Normalized() => this with { App = AppId(App) };

    /// <summary>Accepts a full path or a bare name.</summary>
    public static string AppId(string? pathOrName) =>
        Path.GetFileName((pathOrName ?? "").Trim().Trim('"')).ToLowerInvariant();
}

public sealed record WindowSettings
{
    public const string DefaultSnapBack = "Ctrl+Alt+Shift+B";

    /// <summary>Returns the current window to its rule. Empty means no shortcut.</summary>
    public string? SnapBackShortcut { get; set; } = DefaultSnapBack;
    public IReadOnlyList<WindowPreset> Presets { get; set; } = [WindowPreset.Island, WindowPreset.Maximize];
    public IReadOnlyList<AppRule> Rules { get; set; } = [];

    public WindowPreset? FindPreset(string? name) =>
        name is null ? null : Presets.FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    public AppRule? FindRule(string? app) =>
        string.IsNullOrEmpty(app) ? null : Rules.FirstOrDefault(r => r.App.Equals(app, StringComparison.OrdinalIgnoreCase));

    /// <summary>The preset an app's windows should use, if any.</summary>
    public WindowPreset? PresetFor(string? app) => FindPreset(FindRule(app)?.Preset);

    /// <summary>
    /// Cleans up hand-edited values. A rule naming an unknown preset is kept, because dropping it
    /// would turn a typo into lost work; it simply does nothing until the name matches.
    /// </summary>
    public WindowSettings Normalized() => this with
    {
        Presets = (Presets ?? [WindowPreset.Island, WindowPreset.Maximize])
            .Where(p => !string.IsNullOrWhiteSpace(p?.Name))
            .Select(p => p.Normalized())
            .DistinctBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToArray(),
        Rules = (Rules ?? [])
            .Where(r => r is not null && AppRule.AppId(r.App).Length > 0)
            .Select(r => r.Normalized())
            .DistinctBy(r => r.App).ToArray(),
    };

    /// <summary>Changes the rules of several apps at once, adding rules where needed and dropping empty ones.</summary>
    public WindowSettings ChangeRules(IEnumerable<AppRule> apps, Func<AppRule, AppRule> change)
    {
        var rules = Rules.ToList();
        foreach (var app in apps)
        {
            var i = rules.FindIndex(r => r.App == app.App);
            var updated = change(i >= 0 ? rules[i] : app with { Preset = null, Locked = false, ShortcutsOff = false });
            if (updated.Preset is null) updated = updated with { Locked = false };
            var empty = updated.Preset is null && !updated.ShortcutsOff;
            if (i >= 0 && empty) rules.RemoveAt(i);
            else if (i >= 0) rules[i] = updated;
            else if (!empty) rules.Add(updated);
        }
        return this with { Rules = rules };
    }

    /// <summary>Replaces a preset; a rename carries its rules along. A null replacement deletes both.</summary>
    public WindowSettings ReplacePreset(string name, WindowPreset? replacement)
    {
        bool Same(string? other) => name.Equals(other, StringComparison.OrdinalIgnoreCase);
        var changed = this with
        {
            Presets = Presets.Select(p => Same(p.Name) ? replacement : p).OfType<WindowPreset>().ToArray(),
        };
        return changed.ChangeRules(Rules.Where(r => Same(r.Preset)).ToArray(), r => r with { Preset = replacement?.Name });
    }
}
