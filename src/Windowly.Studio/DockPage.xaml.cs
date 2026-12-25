using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media.Imaging;
using Windowly.Core;
using Windowly.Core.Icons;

namespace Windowly.Studio;

/// <summary>Turns the dock on and chooses its apps.</summary>
public partial class DockPage : UserControl
{
    private const int MostShown = 24;

    private Action<Func<Settings, Settings>> _change = _ => { };
    private Settings _settings = new();
    private bool _loading;
    private int _round;
    private IReadOnlyList<DockApp> _apps = [];

    private static readonly ConcurrentDictionary<string, BitmapSource> Made = new();

    public DockPage()
    {
        InitializeComponent();
        IsVisibleChanged += (_, _) => { if (IsVisible) Load(); };
    }

    internal void Attach(Action<Func<Settings, Settings>> change) => _change = change;

    internal void Render(Settings settings)
    {
        _settings = settings;
        if (!IsVisible) return;
        _loading = true;
        DockSwitch.IsChecked = settings.Dock.Enabled;
        StatusSwitch.IsChecked = settings.Dock.StatusBar;
        StatusSwitch.IsEnabled = settings.Dock.Enabled;
        TaskbarSwitch.IsChecked = TaskbarHides;
        _loading = false;
        ShowApps();
    }

    private async void Load()
    {
        Render(_settings);
        if (_apps.Count > 0) return;
        try { _apps = await Task.Run(() => Ask(Shell.StartApps)); }
        catch (Exception e) { Log.Write($"Dock page: {e}"); }
        ShowApps();
    }

    private static IReadOnlyList<DockApp> Ask(Func<IReadOnlyList<DockApp>> question)
    {
        IReadOnlyList<DockApp> answer = [];
        Shell.Run(() => answer = question());
        return answer;
    }

    private void ShowApps()
    {
        var round = ++_round;
        var images = new List<(DockApp App, Image Image)>();
        Kept.Children.Clear();
        More.Children.Clear();
        foreach (var app in _settings.Dock.Apps)
        {
            var name = app.Name.Length > 0 ? app.Name : _apps.FirstOrDefault(a => a.Key() == app.Key())?.Name ?? app.Id;
            Add(Kept, app with { Name = name }, tile => AppTiles.OpenMenu(this, tile,
                [.. AppTiles.IconChoices(this, name, _settings.Icons, p => _change(s => s with { Icons = s.Icons.Choose(name, p) })),
                 ("Remove from dock", false, () => _change(s => s with { Dock = s.Dock.Remove(app) }))]));
        }
        NoneKept.Visibility = _settings.Dock.Apps.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        var words = Search.Text.Trim();
        var found = _apps.Where(a => !_settings.Dock.Keeps(a) && a.Name.Contains(words, StringComparison.CurrentCultureIgnoreCase))
            .OrderByDescending(a => a.Name.StartsWith(words, StringComparison.CurrentCultureIgnoreCase)).ThenBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
        foreach (var app in found.Take(MostShown)) Add(More, app, _ => _change(s => s with { Dock = s.Dock.Keep(app) }));
        NoneFound.Text = _apps.Count == 0 ? "Looking for apps…" : found.Length == 0 ? $"No app is called “{words}”." : $"{found.Length - MostShown} more. Type a name to find them.";
        NoneFound.Visibility = found.Length is 0 or > MostShown ? Visibility.Visible : Visibility.Collapsed;

        MakeIcons(round, images);

        void Add(UniformGrid grid, DockApp app, Action<Button> click)
        {
            var image = new Image();
            grid.Children.Add(AppTiles.Create(this, app.Name, image, click));
            images.Add((app, image));
        }
    }

    /// <summary>Makes the icons in the background and shows each as soon as it is ready.</summary>
    private void MakeIcons(int round, IReadOnlyList<(DockApp App, Image Image)> images)
    {
        var settings = _settings;
        var waiting = new List<(DockApp App, Image Image, string Key)>();
        foreach (var (app, image) in images)
        {
            var key = app.Key() + StartIcons.Stamp(app.Name, settings);
            if (Made.TryGetValue(key, out var ready)) image.Source = ready;
            else waiting.Add((app, image, key));
        }
        if (waiting.Count == 0) return;
        _ = Task.Run(() => Shell.Run(() =>
        {
            var changed = StartIcons.Changed();
            foreach (var (app, image, key) in waiting)
            {
                if (round != Volatile.Read(ref _round)) return; // something changed; a newer run is on its way
                var picture = Made.GetOrAdd(key, _ => StartIcons.Make(app.Name, StartIcons.SourceOf(app, changed), settings) is { } icon ? AppTiles.ToImage(icon) : new BitmapImage());
                Dispatcher.Invoke(() => image.Source = picture);
            }
        })).ContinueWith(t => Log.Write($"Dock page: {t.Exception!.InnerException}"), TaskContinuationOptions.OnlyOnFaulted);
    }

    private void OnSize(object sender, SizeChangedEventArgs e) => ((UniformGrid)sender).Columns = Math.Max(1, (int)(e.NewSize.Width / 100));

    private void OnSearch(object sender, TextChangedEventArgs e) => ShowApps();

    private async void OnDock(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        var on = DockSwitch.IsChecked == true;
        IReadOnlyList<DockApp> first = [];
        if (on && _settings.Dock.Apps.Count == 0) // start with what is on the taskbar
        {
            try { first = await Task.Run(() => Ask(DockIcons.FromTaskbar)); }
            catch (Exception problem) { Log.Write($"Dock page: {problem}"); }
        }
        _change(s => s with { Dock = s.Dock with { Enabled = on, Apps = s.Dock.Apps.Count == 0 ? first : s.Dock.Apps } });
    }

    private void OnStatus(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        var on = StatusSwitch.IsChecked == true;
        _change(s => s with { Dock = s.Dock with { StatusBar = on } });
    }

    // ---- The Windows taskbar ----

    private static bool TaskbarHides
    {
        get
        {
            var data = new AppBarData { Size = Marshal.SizeOf<AppBarData>() };
            return (SHAppBarMessage(4 /* get state */, ref data) & 1) != 0;
        }
    }

    private void OnTaskbar(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        var data = new AppBarData { Size = Marshal.SizeOf<AppBarData>(), Window = FindWindow("Shell_TrayWnd", null), Param = TaskbarSwitch.IsChecked == true ? 1 : 0 };
        SHAppBarMessage(10 /* set state */, ref data);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct AppBarData { public int Size; public nint Window; public uint Message, Edge; public int Left, Top, Right, Bottom; public nint Param; }

    [DllImport("shell32")]
    private static extern nint SHAppBarMessage(uint message, ref AppBarData data);
    [DllImport("user32", CharSet = CharSet.Unicode)]
    private static extern nint FindWindow(string className, string? title);
}
