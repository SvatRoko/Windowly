using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using Windowly.Core;

namespace Windowly.Studio;

/// <summary>Chooses the shared look and which widgets are on the desktop.</summary>
public partial class WidgetsPage : UserControl
{
    private static readonly (string Name, string Color)[] CustomColors =
        [("Pine", "#2F6455"), ("Lake", "#235B7C"), ("Plum", "#6A3B63"), ("Clay", "#96483A"), ("Slate", "#4B515C"), ("Sand", "#DCC8A4")];

    private Action<Func<Settings, Settings>> _change = _ => { };
    private Action<string?> _problem = _ => { };
    private WidgetSettings _settings = new();
    private WidgetPalette? _shownPalette;
    private bool _loading;

    public WidgetsPage()
    {
        InitializeComponent();
        foreach (var look in Enum.GetValues<WidgetLook>())
        {
            var choice = new RadioButton
            {
                Style = (Style)FindResource("NavItem"), GroupName = "Look", Tag = look, Margin = new(2, 0, 2, 0),
                Content = new TextBlock { Text = look.ToString(), HorizontalAlignment = HorizontalAlignment.Center },
                HorizontalContentAlignment = HorizontalAlignment.Center,
            };
            AutomationProperties.SetName(choice, look + " look");
            choice.Checked += (_, _) => Change(w => w with { Look = look });
            Looks.Children.Add(choice);
        }
        foreach (var (name, color) in CustomColors)
        {
            var swatch = new RadioButton
            {
                Style = (Style)FindResource("Swatch"), Background = ThemeResources.Brush(Rgb.Parse(color)),
                GroupName = "CustomColor", Tag = color, ToolTip = name, Margin = new(0, 0, 8, 0),
            };
            AutomationProperties.SetName(swatch, name + " widgets");
            swatch.Checked += (_, _) => Change(w => w with { CustomColor = color });
            Colors.Children.Add(swatch);
        }
        IsVisibleChanged += (_, _) => { if (IsVisible) Render(_settings); };
    }

    // The same grid the desktop uses, so Studio knows when it is full.
    private static WidgetGrid Grid => new(SystemParameters.WorkArea.Width, SystemParameters.WorkArea.Height);

    internal void Attach(Action<Func<Settings, Settings>> change, Action<string?> problem) => (_change, _problem) = (change, problem);

    private void Change(Func<WidgetSettings, WidgetSettings> change)
    {
        if (!_loading) _change(s => s with { Widgets = change(s.Widgets) });
    }

    internal void Render(WidgetSettings settings)
    {
        _settings = settings;
        if (!IsVisible) return;
        _loading = true;
        foreach (RadioButton choice in Looks.Children) choice.IsChecked = (WidgetLook)choice.Tag == settings.Look;
        foreach (RadioButton swatch in Colors.Children) swatch.IsChecked = (string)swatch.Tag == settings.CustomColor;
        CustomRow.Visibility = settings.Look == WidgetLook.Custom ? Visibility.Visible : Visibility.Collapsed;
        CustomHex.Text = settings.CustomColor;

        var palette = WidgetPalette.For(settings.Look, settings.CustomColor);
        if (palette != _shownPalette) Gallery.Children.Clear(); // otherwise keep it, and with it the keyboard focus
        _shownPalette = palette;
        if (Gallery.Children.Count == 0) foreach (var kind in Enum.GetValues<WidgetKind>())
        {
            var name = WidgetItem.NameOf(kind);
            var content = new StackPanel();
            content.Children.Add(new WidgetPreview(kind, palette));
            content.Children.Add(new TextBlock { Text = name, FontSize = 13, LineHeight = 20, Margin = new(0, 8, 0, 0), HorizontalAlignment = HorizontalAlignment.Center });
            var add = new Button { Style = (Style)FindResource("GalleryItem"), Content = content, ToolTip = "Add to the desktop" };
            AutomationProperties.SetName(add, "Add " + name.ToLowerInvariant());
            add.Click += (_, _) => Add(kind);
            Gallery.Children.Add(add);
        }

        Placed.Children.Clear();
        foreach (var item in settings.Items)
        {
            var name = WidgetItem.NameOf(item.Kind);
            var row = new DockPanel { Margin = new(0, 6, 0, 6) };
            var remove = new Button { Content = "Remove", Style = (Style)FindResource("PlainButton") };
            AutomationProperties.SetName(remove, "Remove " + name.ToLowerInvariant());
            remove.Click += (_, _) => Change(w => w.Remove(item.Id));
            DockPanel.SetDock(remove, Dock.Right);
            row.Children.Add(remove);
            row.Children.Add(new TextBlock { Text = name, FontSize = 14, VerticalAlignment = VerticalAlignment.Center });
            Placed.Children.Add(row);
        }
        PlacedHint.Text = settings.Items.Count == 0 ? "No widgets yet. Pick one above."
            : "Drag a widget on the desktop to move it. Right-click it to change its type or remove it.";
        _loading = false;
    }

    private void Add(WidgetKind kind)
    {
        var before = _settings.Items.Count;
        Change(w => w.Add(kind, Grid));
        if (_settings.Items.Count == before) _problem("There is no free space of that size on your desktop. Remove or move a widget first.");
    }

    private void OnHexKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) OnHexEntered(sender, e);
    }

    private void OnHexEntered(object sender, RoutedEventArgs e)
    {
        var text = CustomHex.Text.Trim();
        if (_loading) return;
        if (!Rgb.TryParse(text.StartsWith('#') ? text : "#" + text, out var color))
        {
            _problem($"“{text}” isn't a color code. Use six digits, such as #2F6455.");
            CustomHex.Text = _settings.CustomColor;
        }
        else if (color.ToString() != _settings.CustomColor) Change(w => w with { CustomColor = color.ToString() });
    }
}
