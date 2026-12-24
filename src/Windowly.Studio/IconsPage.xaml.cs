using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Security.Principal;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using Windowly.Core;
using Windowly.Core.Icons;

namespace Windowly.Studio;

/// <summary>Shows the icons Windowly makes, and turns them on in Start.</summary>
public partial class IconsPage : UserControl
{
    private Action<Func<Settings, Settings>> _change = _ => { };
    private Action<string?> _problem = _ => { };
    private Settings _settings = new();
    private bool _loading;
    private int _round;

    private readonly Dictionary<string, (Image Image, string Stamp)> _shown = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, BitmapSource> Made = new();

    private static string AgentPath => Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "Windowly.exe"));

    public IconsPage()
    {
        InitializeComponent();
        IsVisibleChanged += (_, _) => { if (IsVisible) Render(_settings); };
    }

    internal void Attach(Action<Func<Settings, Settings>> change, Action<string?> problem) => (_change, _problem) = (change, problem);

    internal void Render(Settings settings)
    {
        _settings = settings;
        if (!IsVisible) return;
        _loading = true;
        StartSwitch.IsChecked = settings.Icons.InStart;
        _loading = false;
        ShowApps();
    }

    /// <summary>Reads the apps and makes their icons in the background, showing each as soon as it is ready.</summary>
    private void ShowApps()
    {
        var round = ++_round;
        var settings = _settings;
        _ = Task.Run(() => Shell.Run(() =>
        {
            var shared = StartIcons.Apps(StartPlace.Shared);
            var apps = StartIcons.Apps(StartPlace.Own).Concat(shared).DistinctBy(a => a.Name.ToLowerInvariant()).OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
            Dispatcher.Invoke(() => { if (round == _round) ShowList(apps, shared.Count(a => a.Changed), shared.Count(a => !a.Changed)); });
            foreach (var app in apps)
            {
                if (round != Volatile.Read(ref _round)) return; // something changed; a newer run is on its way
                var stamp = StartIcons.Stamp(app.Name, settings);
                var picture = Made.GetOrAdd(app.Id + stamp + app.Place.Shortcuts, _ => StartIcons.Make(app, settings) is { } icon ? ToImage(icon) : new BitmapImage());
                Dispatcher.Invoke(() =>
                {
                    if (round != _round || !_shown.TryGetValue(app.Name, out var shown) || shown.Stamp == stamp) return;
                    shown.Image.Source = picture;
                    _shown[app.Name] = (shown.Image, stamp);
                });
            }
        })).ContinueWith(t => Log.Write($"Icons page: {t.Exception!.InnerException}"), TaskContinuationOptions.OnlyOnFaulted);
    }

    private static BitmapSource ToImage(IconPixels icon)
    {
        const int size = 128;
        var scale = (double)size / Math.Max(icon.Width, icon.Height);
        var small = icon.Resized(Math.Max(1, (int)(icon.Width * scale)), Math.Max(1, (int)(icon.Height * scale)));
        var image = BitmapSource.Create(small.Width, small.Height, 96, 96, PixelFormats.Bgra32, null, small.ToBgra(), small.Width * 4);
        image.Freeze();
        return image;
    }

    private void ShowList(IReadOnlyList<StartApp> apps, int changed, int waiting)
    {
        SharedRow.Visibility = _settings.Icons.InStart && waiting > 0 || changed > 0 ? Visibility.Visible : Visibility.Collapsed;
        var add = _settings.Icons.InStart && waiting > 0;
        SharedButton.Content = add ? "Include them" : "Put back";
        SharedDetail.Text = add ? $"{waiting} apps keep their old icon until you include them. Windows asks for permission once."
            : $"{changed} apps have new icons. Windows asks for permission to put the originals back.";

        if (apps.Select(a => a.Name).SequenceEqual(Apps.Children.Cast<Button>().Select(b => (string)b.Tag))) return;
        Apps.Children.Clear();
        _shown.Clear();
        foreach (var app in apps) Apps.Children.Add(Tile(app.Name));
    }

    /// <summary>As many columns as fit, sharing the full width evenly.</summary>
    private void OnAppsSize(object sender, SizeChangedEventArgs e) => Apps.Columns = Math.Max(1, (int)(e.NewSize.Width / 100));

    private Button Tile(string name)
    {
        var image = new Image { Width = 56, Height = 56 };
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
        _shown[name] = (image, "");
        var content = new StackPanel();
        content.Children.Add(image);
        content.Children.Add(new TextBlock { Text = name, FontSize = 12, Margin = new(0, 8, 0, 0), TextAlignment = TextAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
        var tile = new Button { Style = (Style)FindResource("IconItem"), Content = content, Tag = name, ToolTip = name };
        AutomationProperties.SetName(tile, name);
        tile.Click += (_, _) =>
        {
            var choice = _settings.Icons.For(name);
            var menu = new ContextMenu { PlacementTarget = tile, Style = (Style)FindResource("Menu") };
            menu.Items.Add(Item("Windowly icon", choice is null, () => Choose(name, null)));
            menu.Items.Add(Item("Original icon", choice is { Picture: "" }, () => Choose(name, "")));
            menu.Items.Add(Item("Your own picture…", choice is { Picture.Length: > 0 }, () => ChoosePicture(name)));
            menu.IsOpen = true;
        };
        return tile;

        MenuItem Item(string text, bool chosen, Action click)
        {
            var item = new MenuItem { Header = text, IsChecked = chosen, Style = (Style)FindResource("MenuChoice") };
            item.Click += (_, _) => click();
            return item;
        }
    }

    private void Choose(string app, string? picture) => _change(s => s with { Icons = s.Icons.Choose(app, picture) });

    private void ChoosePicture(string app)
    {
        var dialog = new OpenFileDialog
        {
            Title = $"Choose a picture for {app}", Filter = "Pictures and icons|*.png;*.ico;*.jpg;*.jpeg;*.webp;*.bmp;*.gif;*.heic;*.exe",
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
        };
        if (dialog.ShowDialog(Window.GetWindow(this)) == true) Choose(app, dialog.FileName);
    }

    private async void OnStart(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        var on = StartSwitch.IsChecked == true;
        _change(s => s with { Icons = s.Icons with { InStart = on } });
        if (!on && Directory.Exists(StartPlace.Shared.Icons)) await ChangeShared(false);
    }

    private async void OnShared(object sender, RoutedEventArgs e) => await ChangeShared((string)SharedButton.Content == "Include them");

    private async Task ChangeShared(bool on)
    {
        SharedButton.IsEnabled = false;
        try
        {
            var how = on ? $"--shared-icons on {WindowsIdentity.GetCurrent().User!.Value}" : "--shared-icons off";
            var start = new ProcessStartInfo(AgentPath, how) { UseShellExecute = true, Verb = AppPaths.IsIsolated ? "" : "runas" };
            using (var work = Process.Start(start)!)
            {
                await work.WaitForExitAsync();
                if (work.ExitCode != 0) _problem("The shared apps couldn't be changed. Try again, and allow it when Windows asks.");
            }
            if (on)
            {
                using var icons = Process.Start(new ProcessStartInfo(AgentPath, "--icons") { UseShellExecute = true })!;
                await icons.WaitForExitAsync();
            }
        }
        catch (Win32Exception) { } // the user said no, which is fine
        finally { SharedButton.IsEnabled = true; }
        ShowApps();
    }
}
