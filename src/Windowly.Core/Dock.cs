namespace Windowly.Core;

/// <summary>An app in the dock. Store apps have only an id; ordinary programs may have only a path.</summary>
public sealed record DockApp
{
    public const string AppsFolder = @"shell:AppsFolder\";

    /// <summary>The name Windows knows the app by, as in its list of all apps.</summary>
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Path { get; set; } = "";

    /// <summary>What to open to start the app. Also where its icon comes from.</summary>
    public string Source() => Id.Length > 0 ? AppsFolder + Id : Path;

    public string Key() => (Id.Length > 0 ? Id : Path).ToLowerInvariant();

    /// <summary>How well a window belongs to this app: 0 not at all, higher is better.</summary>
    public int Match(string windowId, string windowPath)
    {
        if (Id.Length > 0 && Id.Equals(windowId, StringComparison.OrdinalIgnoreCase)) return 3;
        if (Path.Length == 0 || windowPath.Length == 0) return 0;
        if (Path.Equals(windowPath, StringComparison.OrdinalIgnoreCase)) return 2;
        // Some apps move to a new folder with every update, so the folder above that must do.
        return System.IO.Path.GetFileName(Path).Equals(System.IO.Path.GetFileName(windowPath), StringComparison.OrdinalIgnoreCase) &&
            Above(Path) is { Length: > 3 } home && home.Equals(Above(windowPath), StringComparison.OrdinalIgnoreCase) ? 1 : 0;

        static string? Above(string path) => System.IO.Path.GetDirectoryName(System.IO.Path.GetDirectoryName(path));
    }
}

public sealed record DockSettings
{
    public bool Enabled { get; set; }

    /// <summary>Whether the time, battery and so on are shown in the corner. Only while the Windows taskbar hides.</summary>
    public bool StatusBar { get; set; } = true;

    /// <summary>The apps that stay in the dock, in order.</summary>
    public IReadOnlyList<DockApp> Apps { get; set; } = [];

    public bool Keeps(DockApp app) => Apps.Any(a => a.Key() == app.Key());
    public DockSettings Keep(DockApp app) => Keeps(app) ? this : this with { Apps = [.. Apps, app] };
    public DockSettings Remove(DockApp app) => this with { Apps = [.. Apps.Where(a => a.Key() != app.Key())] };

    /// <summary>Puts an app where another one is now; the ones between make room.</summary>
    public DockSettings Move(DockApp app, int to)
    {
        var apps = Apps.Where(a => a.Key() != app.Key()).ToList();
        if (apps.Count == Apps.Count) return this;
        apps.Insert(Math.Clamp(to, 0, apps.Count), app);
        return this with { Apps = apps };
    }

    public DockSettings Normalized() => this with
    {
        Apps = (Apps ?? []).Where(a => a is not null).Select(a => a with { Id = a.Id ?? "", Name = a.Name ?? "", Path = a.Path ?? "" })
            .Where(a => a.Id.Length + a.Path.Length > 0).DistinctBy(a => a.Key()).ToArray(),
    };
}

/// <summary>The dock's sizes in whole pixels, so that everything is sharp and exactly centered.</summary>
public sealed record DockSizes(int Icon, int Gap, int Pad, int LineRoom, int Line)
{
    public int Height => Icon + 2 * Pad;

    public static DockSizes At(double scale)
    {
        int Whole(double units) => Math.Max(1, (int)Math.Round(units * scale));
        int gap = Whole(8), line = Whole(1), room = Whole(17);
        if ((gap + room - line) % 2 != 0) room++; // so a line can stand exactly between two icons
        return new(Whole(52), gap, Whole(10), room, line);
    }
}

/// <summary>
/// Where everything in the dock goes, in pixels from the dock's middle. Icons near the mouse grow,
/// and the others move aside so that what is under the mouse stays under it.
/// </summary>
public sealed class DockLayout
{
    public const double Growth = .42;
    private const double Reach = 150 / 52.0; // in icons

    private readonly double[] _rest;
    private readonly DockSizes _sizes;

    public double[] Centers { get; }
    public double[] Sizes { get; }

    /// <summary>The left side of every dividing line.</summary>
    public double[] Lines { get; }
    public double Left { get; }
    public double Right { get; }
    public int Count => _rest.Length;

    /// <param name="lineBefore">For every icon, whether a dividing line comes before it.</param>
    /// <param name="mouse">Where the mouse is, or null when it is elsewhere.</param>
    /// <param name="strength">How far icons have grown, from 0 to 1.</param>
    public DockLayout(DockSizes sizes, IReadOnlyList<bool> lineBefore, double? mouse, double strength = 1)
    {
        var n = lineBefore.Count;
        _sizes = sizes;
        (_rest, Centers, Sizes) = (new double[n], new double[n], new double[n]);
        double run = 0;
        for (var i = 0; i < n; i++)
        {
            if (lineBefore[i]) run += sizes.LineRoom;
            _rest[i] = run + sizes.Icon / 2.0;
            run += sizes.Icon + sizes.Gap;
        }
        var half = Math.Max(0, run - sizes.Gap) / 2;

        double left = 0, reach = Reach * sizes.Icon;
        for (var i = 0; i < n; i++)
        {
            _rest[i] -= half;
            var distance = mouse is { } m ? Math.Abs(_rest[i] - m) : reach;
            var grow = distance < reach ? strength * sizes.Icon * Growth * (1 + Math.Cos(Math.PI * distance / reach)) / 2 : 0;
            Sizes[i] = sizes.Icon + grow;
            if (mouse is { } at) left += grow * Math.Clamp((at - _rest[i]) / sizes.Icon + .5, 0, 1); // growth on the mouse's left goes left
        }

        var lines = new List<double>();
        var x = -half - left;
        for (var i = 0; i < n; i++)
        {
            if (lineBefore[i])
            {
                lines.Add(x + (sizes.LineRoom - sizes.Gap - sizes.Line) / 2.0); // the middle between both neighbors
                x += sizes.LineRoom;
            }
            Centers[i] = x + Sizes[i] / 2;
            x += Sizes[i] + sizes.Gap;
        }
        Lines = [.. lines];
        Left = -half - left - sizes.Pad;
        Right = (n == 0 ? Left + sizes.Pad : x - sizes.Gap) + sizes.Pad;
    }

    /// <summary>The icon a point belongs to, or -1. Every icon also gets half of the gap beside it.</summary>
    public int At(double x)
    {
        for (var i = 0; i < _rest.Length; i++)
            if (Math.Abs(x - _rest[i]) <= (_sizes.Icon + _sizes.Gap) / 2.0) return i;
        return -1;
    }

    /// <summary>The scale at which a full dock still fits on the screen.</summary>
    /// <param name="side">What must stay free on either side, in units.</param>
    public static double Fit(IReadOnlyList<bool> lineBefore, double screen, double scale, double side = 50)
    {
        var smallest = .3 * scale;
        var fits = Math.Clamp(screen / (Width(scale) / scale + 2 * side), smallest, scale);
        while (fits > smallest && Width(fits) + 2 * side * fits > screen) fits -= .01 * scale; // whole pixels can add up
        return fits;

        double Width(double at)
        {
            var dock = new DockLayout(DockSizes.At(at), lineBefore, null);
            return dock.Right - dock.Left;
        }
    }
}
