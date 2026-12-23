using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;
using Windowly.Core;

namespace Windowly.Studio;

/// <summary>Window rules: which apps use which preset, and what the presets look like.</summary>
public partial class WindowsPage : UserControl
{
    private readonly MiniScreen _screen = new() { Editable = true };
    private readonly HashSet<string> _ticked = [];
    private readonly List<AppRule> _added = []; // picked with "Add app", kept in the list until they get a rule
    private List<AppRule> _apps = [];
    private Action<Func<Settings, Settings>> _change = _ => { };
    private Action<string?> _problem = _ => { };
    private WindowSettings _settings = new();
    private string? _selected;
    private bool _loading;

    public WindowsPage()
    {
        InitializeComponent();
        ScreenHost.Content = _screen;
        _screen.Edited += (preset, done) => { if (done) SavePreset(preset); };
        PresetKeys.Changed += keys => { if (Selected is { } p) SavePreset(p with { Shortcut = keys }); };
        SnapKeys.Changed += keys => Change(w => w with { SnapBackShortcut = keys ?? "" });
        PresetKeys.Check = SnapKeys.Check = UsedBy;
        PresetKeys.Problem = SnapKeys.Problem = text => _problem(text);
        IsVisibleChanged += (_, _) => { if (IsVisible) Render(_settings); };
    }

    private WindowPreset? Selected => _settings.FindPreset(_selected);

    internal void Attach(Action<Func<Settings, Settings>> change, Action<string?> problem) => (_change, _problem) = (change, problem);

    private void Change(Func<WindowSettings, WindowSettings> change) => _change(s => s with { Windows = change(s.Windows) });

    internal void Render(WindowSettings settings)
    {
        _settings = settings;
        if (!IsVisible) return;
        _loading = true;
        if (Selected is null) _selected = settings.Presets.FirstOrDefault()?.Name;
        RenderApps();
        RenderPresets();
        SnapKeys.Value = settings.SnapBackShortcut;
        _loading = false;
    }

    // ---- Apps ----

    private void RenderApps()
    {
        var known = AppCatalog.OpenApps().Concat(_added).ToArray();
        // Rules written by hand may lack a name and icon; borrow them from the open app.
        var rules = _settings.Rules.Select(r => known.FirstOrDefault(a => a.App == r.App) is { } a
            ? r with { Name = r.Name ?? a.Name, Source = r.Source ?? a.Source } : r);
        _apps = rules.Concat(known)
            .DistinctBy(a => a.App).OrderBy(a => a.Name ?? a.App, StringComparer.CurrentCultureIgnoreCase).ToList();
        _ticked.IntersectWith(_apps.Select(a => a.App));

        Apps.Children.Clear();
        foreach (var app in _apps)
        {
            var name = app.Name ?? app.App;
            var state = Describe(_settings.FindRule(app.App));
            var content = new DockPanel();
            var status = new TextBlock { Text = state, FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new(12, 0, 0, 0) };
            status.SetResourceReference(TextBlock.ForegroundProperty, "SecondaryTextBrush");
            DockPanel.SetDock(status, Dock.Right);
            content.Children.Add(status);
            content.Children.Add(new Image { Source = AppCatalog.Icon(app), Width = 24, Height = 24, Margin = new(0, 0, 12, 0) });
            content.Children.Add(new TextBlock { Text = name, FontSize = 14, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });

            var row = new CheckBox { Style = (Style)FindResource("TickRow"), Content = content, IsChecked = _ticked.Contains(app.App), ToolTip = app.App };
            AutomationProperties.SetName(row, state.Length > 0 ? $"{name}, {state}" : name);
            row.Checked += (_, _) => { _ticked.Add(app.App); RenderApplyBar(); };
            row.Unchecked += (_, _) => { _ticked.Remove(app.App); RenderApplyBar(); };
            Apps.Children.Add(row);
        }
        RenderApplyBar();
    }

    private string Describe(AppRule? rule)
    {
        if (rule is null) return "";
        var parts = new List<string>();
        if (rule.Preset is { } preset) parts.Add(_settings.FindPreset(preset) is null ? $"Unknown preset “{preset}”" : preset);
        if (rule.Locked) parts.Add("Locked");
        if (rule.ShortcutsOff) parts.Add("Shortcuts off");
        return string.Join(" · ", parts);
    }

    private void RenderApplyBar()
    {
        var wasLoading = _loading;
        _loading = true;
        var any = _ticked.Count > 0;
        ApplyHint.Text = _apps.Count == 0 ? "No apps are open. Open one, or use Add app."
            : any ? $"{_ticked.Count} {(_ticked.Count == 1 ? "app" : "apps")} ticked. Always open as:" : "Nothing ticked yet.";
        var rules = _ticked.Select(_settings.FindRule).ToArray();

        ApplyButtons.Children.Clear();
        ApplyButtons.Visibility = TickedOptions.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
        foreach (var preset in _settings.Presets) ApplyButtons.Children.Add(ApplyButton(preset.Name, preset.Name, rules));
        ApplyButtons.Children.Add(ApplyButton("No rule", null, rules));

        LockSwitch.IsChecked = any && rules.All(r => r is { Locked: true });
        LockSwitch.IsEnabled = any && rules.All(r => r?.Preset is not null);
        LockSwitch.Opacity = LockSwitch.IsEnabled ? 1 : 0.4;
        KeysSwitch.IsChecked = !rules.Any(r => r is { ShortcutsOff: true });
        _loading = wasLoading;
    }

    private Button ApplyButton(string text, string? preset, AppRule?[] rules)
    {
        var button = new Button { Content = text, Margin = new(0, 0, 8, 8), Style = (Style)FindResource("PlainButton") };
        if (preset is not null && rules.All(r => preset.Equals(r?.Preset, StringComparison.OrdinalIgnoreCase)))
        {
            button.FontWeight = FontWeights.SemiBold;
            button.SetResourceReference(ForegroundProperty, "AccentBrush");
        }
        button.Click += (_, _) => ChangeTicked(r => r with { Preset = preset });
        return button;
    }

    private void ChangeTicked(Func<AppRule, AppRule> change)
    {
        var apps = _apps.Where(a => _ticked.Contains(a.App)).ToArray();
        Change(w => w.ChangeRules(apps, change));
    }

    private void OnLockToggled(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        var on = LockSwitch.IsChecked == true;
        ChangeTicked(r => r with { Locked = on });
    }

    private void OnKeysToggled(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        var off = KeysSwitch.IsChecked != true;
        ChangeTicked(r => r with { ShortcutsOff = off });
    }

    private void OnAddApp(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Choose an app",
            Filter = "Apps|*.exe;*.lnk",
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
        };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
        var app = AppRule.AppId(dialog.FileName);
        _added.Add(AppCatalog.FromSource(app, dialog.FileName));
        _ticked.Add(app);
        Render(_settings);
    }

    // ---- Presets ----

    private void RenderPresets()
    {
        Presets.Children.Clear();
        foreach (var preset in _settings.Presets)
        {
            var content = new StackPanel { Width = 116 };
            content.Children.Add(new MiniScreen { Preset = preset });
            content.Children.Add(new TextBlock { Text = preset.Name, FontSize = 13, Margin = new(2, 8, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis });
            var card = new RadioButton { Style = (Style)FindResource("PresetCard"), Content = content, GroupName = "Preset", IsChecked = preset.Name == _selected };
            AutomationProperties.SetName(card, preset.Name + " preset");
            card.Checked += (_, _) => { _selected = preset.Name; RenderEditor(); };
            Presets.Children.Add(card);
        }
        var add = new Button { Content = "New preset", Style = (Style)FindResource("PlainButton"), Margin = new(0, 0, 0, 10) };
        add.Click += (_, _) => AddPreset();
        Presets.Children.Add(add);
        RenderEditor();
    }

    private void RenderEditor()
    {
        var wasLoading = _loading;
        _loading = true;
        Editor.Visibility = Selected is null ? Visibility.Collapsed : Visibility.Visible;
        if (Selected is { } preset)
        {
            PresetName.Text = preset.Name;
            PlaceEditor.Visibility = preset.Maximized ? Visibility.Collapsed : Visibility.Visible;
            _screen.Preset = preset;
            _screen.KeepCentered = Layout.IsCentered(preset);
            CenterSwitch.IsChecked = _screen.KeepCentered;
            PresetKeys.Value = preset.Shortcut;
        }
        _loading = wasLoading;
    }

    private void SavePreset(WindowPreset preset)
    {
        if (_selected is not { } old) return;
        var keepCentered = _screen.KeepCentered;
        _selected = preset.Name;
        Change(w => w.ReplacePreset(old, preset));
        // A free preset that happens to land in the middle stays free.
        _loading = true;
        CenterSwitch.IsChecked = _screen.KeepCentered = keepCentered;
        _loading = false;
    }

    private void AddPreset()
    {
        var name = "My preset";
        for (var i = 2; _settings.FindPreset(name) is not null; i++) name = $"My preset {i}";
        _selected = name;
        Change(w => w with { Presets = [.. w.Presets, WindowPreset.Island with { Name = name, Shortcut = null, X = 15, Y = 15, Width = 70, Height = 70 }] });
        PresetName.Focus();
        PresetName.SelectAll();
    }

    private void OnDeletePreset(object sender, RoutedEventArgs e)
    {
        if (Selected is not { } preset) return;
        var apps = _settings.Rules.Where(r => preset.Name.Equals(r.Preset, StringComparison.OrdinalIgnoreCase)).Select(r => r.Name ?? r.App).ToArray();
        if (apps.Length > 0 && MessageBox.Show(Window.GetWindow(this)!,
                $"“{preset.Name}” is used by {string.Join(", ", apps)}. Delete it and remove those rules?",
                "Delete preset", MessageBoxButton.OKCancel) != MessageBoxResult.OK) return;
        _selected = null;
        Change(w => w.ReplacePreset(preset.Name, null));
    }

    private void OnNameKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) OnNameEntered(sender, e);
    }

    private void OnNameEntered(object sender, RoutedEventArgs e)
    {
        var name = PresetName.Text.Trim();
        if (_loading || Selected is not { } preset || name == preset.Name) return;
        if (name.Length == 0 || _settings.FindPreset(name) is { } other && other.Name != preset.Name)
        {
            _problem(name.Length == 0 ? "A preset needs a name." : $"There is already a preset called “{name}”.");
            PresetName.Text = preset.Name;
            return;
        }
        SavePreset(preset with { Name = name });
    }

    private void OnCenterToggled(object sender, RoutedEventArgs e)
    {
        if (_loading || Selected is not { } preset) return;
        _screen.KeepCentered = CenterSwitch.IsChecked == true;
        if (_screen.KeepCentered) SavePreset(Layout.Center(preset));
    }

    private void OnCopyFrom(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = CopyButton, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        foreach (var (window, app) in AppCatalog.OpenWindows())
        {
            if (AppWindow.IsMinimized(window) || !AppWindow.TryGetRects(window, out var visible, out _) || !AppWindow.TryGetScreen(window, out _, out var work)) continue;
            var label = new TextBlock { Text = $"{app.Name}: {AppWindow.Title(window)}", TextTrimming = TextTrimming.CharacterEllipsis };
            var item = new MenuItem { Header = label };
            item.Click += (_, _) =>
            {
                if (Selected is not { } preset) return;
                var captured = Layout.Capture(preset, visible, work);
                _screen.KeepCentered = Layout.IsCentered(captured);
                SavePreset(captured);
            };
            menu.Items.Add(item);
        }
        if (menu.Items.Count == 0) menu.Items.Add(new MenuItem { Header = "No open windows", IsEnabled = false });
        menu.IsOpen = true;
    }

    private string? UsedBy(Shortcut shortcut)
    {
        var text = shortcut.ToString();
        if (Shortcut.TryParse(_settings.SnapBackShortcut, out var snap) && snap == shortcut) return $"{text} is already your snap-back shortcut.";
        var preset = _settings.Presets.FirstOrDefault(p => Shortcut.TryParse(p.Shortcut, out var s) && s == shortcut);
        return preset is null ? null : $"{text} is already used for the “{preset.Name}” preset.";
    }
}
