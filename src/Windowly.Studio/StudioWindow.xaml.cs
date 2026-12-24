using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using Windowly.Core;

namespace Windowly.Studio;

public partial class StudioWindow : Window
{
    public const string WindowTitle = "Windowly Studio";

    private readonly SettingsStore _store = new(AppPaths.SettingsFile);
    private readonly Autostart _startup = new();
    private readonly DispatcherTimer _saveRadius = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private Settings _settings = new();
    private bool _loading = true;

    private static string AgentPath => Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "Windowly.exe"));

    public StudioWindow()
    {
        ThemeResources.Apply(Application.Current.Resources, Theme.From(_settings.Theme));
        InitializeComponent();

        WindowRules.Attach(Change, ShowProblem);
        WidgetChoices.Attach(Change, ShowProblem);
        WidgetLayouts.Attach(Change, ShowProblem);
        AppIcons.Attach(Change, ShowProblem);
        Dock.Attach(Change);
        SettingsPath.Text = AppPaths.SettingsFile;
        RadiusSlider.Maximum = ThemeSettings.MaxCornerRadius;
        foreach (var (name, color) in Theme.Accents)
        {
            var swatch = new RadioButton
            {
                Style = (Style)FindResource("Swatch"),
                Background = ThemeResources.Brush(color),
                GroupName = "Accent",
                Tag = color.ToString(),
                ToolTip = name,
            };
            AutomationProperties.SetName(swatch, name);
            // Checked rather than Click, so screen readers and arrow keys work too.
            swatch.Checked += (_, _) =>
            {
                if (!_loading) Change(s => s with { Theme = s.Theme with { Accent = (string)swatch.Tag } });
            };
            Swatches.Children.Add(swatch);
        }

        // Dragging the slider updates the look at once but writes the file only when it settles.
        _saveRadius.Tick += (_, _) => SaveRadius();
        SourceInitialized += (_, _) => MatchTitleBar(this);
        Activated += (_, _) => Reload(); // picks up changes from the tray menu or a text editor
        Closing += (_, _) => { if (_saveRadius.IsEnabled) SaveRadius(); };
        Reload();
    }

    internal void ShowDock() => DockNav.IsChecked = true;
    internal void ShowWidgets() => WidgetsNav.IsChecked = true;

    private void Reload()
    {
        if (_saveRadius.IsEnabled) return;
        var readable = _store.TryLoad(out var loaded);
        if (readable) _settings = loaded;
        ShowProblem(readable ? null
            : "The settings file has a mistake in it, so your last working settings are in use. " +
              "Changing anything here saves a fresh file and keeps yours as settings.broken.json.");
        Render();
    }

    private void Render()
    {
        _loading = true;
        ThemeResources.Apply(Application.Current.Resources, Theme.From(_settings.Theme));

        var running = Mutex.TryOpenExisting(AppPaths.AgentMutex, out var mutex);
        mutex?.Dispose();
        AgentStatus.Text = running ? "Windowly is running" : "Windowly isn't running";
        AgentDetail.Text = running ? "You can close Studio; Windowly stays in the system tray." : "Start it to use Windowly's features.";
        StartAgentButton.Visibility = !running && File.Exists(AgentPath) ? Visibility.Visible : Visibility.Collapsed;

        StartupSwitch.IsChecked = _settings.StartAtSignIn;
        StartupDetail.Text = _settings.StartAtSignIn && _startup.IsBlockedByWindows
            ? "Turned off in Windows. Allow Windowly in Settings > Apps > Startup."
            : "Runs quietly in the background from the moment you sign in.";

        foreach (RadioButton swatch in Swatches.Children)
            swatch.IsChecked = (string)swatch.Tag == _settings.Theme.Accent;
        RadiusSlider.Value = _settings.Theme.CornerRadius;
        RadiusValue.Text = $"{_settings.Theme.CornerRadius} px";

        WindowRules.Render(_settings.Windows);
        WidgetChoices.Render(_settings.Widgets);
        WidgetLayouts.Render(_settings.Widgets);
        AppIcons.Render(_settings);
        Dock.Render(_settings);

        var now = DateTime.Now;
        PreviewDay.Text = now.ToString("dddd");
        PreviewTime.Text = now.ToString("t");
        PreviewDate.Text = now.ToString("M");
        _loading = false;
    }

    private void Change(Func<Settings, Settings> change)
    {
        try
        {
            _settings = _store.Update(change);
            ShowProblem(null);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            ShowProblem($"Your change couldn't be saved: {e.Message}");
        }
        Render();
    }

    private void ShowProblem(string? text)
    {
        Problem.Text = text ?? "";
        ProblemCard.Visibility = text is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private void OnNavigate(object sender, RoutedEventArgs e)
    {
        if (AppearancePage is null) return; // fires once while the window is still being built
        GeneralPage.Visibility = GeneralNav.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        WindowRules.Visibility = WindowsNav.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        WidgetChoices.Visibility = WidgetsNav.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        WidgetLayouts.Visibility = LayoutsNav.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        Dock.Visibility = DockNav.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        AppIcons.Visibility = IconsNav.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        AppearancePage.Visibility = AppearanceNav.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnStartupToggled(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        var on = StartupSwitch.IsChecked == true;
        Change(s => s with { StartAtSignIn = on });
        // The agent does this too, but it may not be running.
        if (!AppPaths.IsIsolated && File.Exists(AgentPath)) _startup.Apply(_settings.StartAtSignIn, AgentPath);
    }

    private void OnRadiusChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loading) return;
        _settings = _settings with { Theme = _settings.Theme with { CornerRadius = (int)e.NewValue } };
        ThemeResources.Apply(Application.Current.Resources, Theme.From(_settings.Theme));
        RadiusValue.Text = $"{_settings.Theme.CornerRadius} px";
        _saveRadius.Stop();
        _saveRadius.Start();
    }

    private void SaveRadius()
    {
        _saveRadius.Stop();
        var radius = _settings.Theme.CornerRadius;
        Change(s => s with { Theme = s.Theme with { CornerRadius = radius } });
    }

    private async void OnStartAgent(object sender, RoutedEventArgs e)
    {
        Process.Start(new ProcessStartInfo(AgentPath) { UseShellExecute = true })?.Dispose();
        await Task.Delay(600);
        Render();
    }

    private void OnOpenFolder(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(AppPaths.DataDir);
        Process.Start(new ProcessStartInfo(AppPaths.DataDir) { UseShellExecute = true })?.Dispose();
    }

    /// <summary>Keeps the real Windows title bar and its buttons, colored to blend into the window.</summary>
    internal static void MatchTitleBar(Window window)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        int dark = 1, caption = Theme.Background.R | Theme.Background.G << 8 | Theme.Background.B << 16;
        DwmSetWindowAttribute(hwnd, 20 /* immersive dark mode */, ref dark, 4);
        DwmSetWindowAttribute(hwnd, 35 /* caption color */, ref caption, 4);
    }

    [DllImport("dwmapi")]
    private static extern int DwmSetWindowAttribute(nint hwnd, int attribute, ref int value, int size);
}
