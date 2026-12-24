using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;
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
    private static readonly (string Name, int Minutes)[] Intervals = [("Every 15 minutes", 15), ("Every hour", 60), ("Every day", 24 * 60)];

    private (WidgetLook, string)? _shownLook;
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

        var look = (settings.Look, settings.CustomColor);
        if (look != _shownLook) ShowGallery(settings); // otherwise keep it, and with it the keyboard focus
        _shownLook = look;

        Placed.Children.Clear();
        foreach (var item in settings.Items) Placed.Children.Add(Row(item));
        PlacedHint.Text = settings.Items.Count == 0 ? "No widgets yet. Pick one above."
            : "Drag a widget on the desktop to move it. Right-click it to change its type or remove it.";
        _loading = false;
    }

    private void ShowGallery(WidgetSettings settings)
    {
        Gallery.Children.Clear();
        foreach (var family in Enum.GetValues<WidgetFamily>())
        {
            Gallery.Children.Add(new TextBlock { Text = family.ToString(), Style = (Style)FindResource("RowDetail"), FontSize = 13, Margin = new(0, 0, 0, 8) });
            var tiles = new WrapPanel { Margin = new(0, 0, 0, 6) };
            Gallery.Children.Add(tiles);
            var palette = WidgetPalette.For(settings.Look, settings.CustomColor, family);
            foreach (var kind in WidgetItem.KindsOf(family)) tiles.Children.Add(Tile(kind, palette));
        }

        Button Tile(WidgetKind kind, WidgetPalette palette)
        {
            var name = WidgetItem.NameOf(kind);
            var content = new StackPanel();
            content.Children.Add(new WidgetPreview(kind, palette));
            content.Children.Add(new TextBlock { Text = name, FontSize = 13, LineHeight = 20, Margin = new(0, 8, 0, 0), HorizontalAlignment = HorizontalAlignment.Center });
            var add = new Button { Style = (Style)FindResource("GalleryItem"), Content = content, ToolTip = "Add to the desktop" };
            AutomationProperties.SetName(add, "Add " + name.ToLowerInvariant());
            add.Click += (_, _) => Add(kind);
            return add;
        }
    }

    private UIElement Row(WidgetItem item)
    {
        var name = WidgetItem.NameOf(item.Kind);
        var row = new DockPanel { Margin = new(0, 6, 0, 6), Tag = item.Id };
        row.Children.Add(RowButton("Remove", "Remove " + name.ToLowerInvariant(), () => Change(w => w.Remove(item.Id))));
        if (item.Family == WidgetFamily.Photos)
        {
            row.Children.Add(RowButton("Folder…", "Choose a folder for the " + name.ToLowerInvariant(), () => ChooseFolder(item)));
            row.Children.Add(RowButton("Photo…", "Choose a picture for the " + name.ToLowerInvariant(), () => ChoosePhoto(item)));
        }
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = name, FontSize = 14 });
        if (item.Family == WidgetFamily.Photos)
        {
            var isFolder = item.Source.Length > 0 && !PhotoRotation.IsPhoto(item.Source);
            var detail = new TextBlock
            {
                Style = (Style)FindResource("RowDetail"), TextWrapping = TextWrapping.NoWrap, TextTrimming = TextTrimming.CharacterEllipsis,
                Text = item.Source.Length == 0 ? "Pick one photo, or a folder to go through" : System.IO.Path.GetFileName(item.Source.TrimEnd('\\')) is { Length: > 0 } last ? last : item.Source,
                ToolTip = item.Source.Length == 0 ? null : item.Source,
            };
            text.Children.Add(detail);
            if (isFolder)
            {
                var pace = new Button
                {
                    Style = (Style)FindResource("PlainButton"), Margin = new(0, 8, 0, 2), HorizontalAlignment = HorizontalAlignment.Left,
                    Content = "Changes " + (Intervals.FirstOrDefault(i => i.Minutes == item.Minutes).Name ?? $"every {item.Minutes} minutes").ToLowerInvariant(),
                };
                pace.Click += (_, _) =>
                {
                    var menu = new ContextMenu { PlacementTarget = pace, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
                    foreach (var (label, minutes) in Intervals)
                    {
                        var choice = new MenuItem { Header = label, IsChecked = minutes == item.Minutes };
                        choice.Click += (_, _) => Change(w => w.Items.FirstOrDefault(i => i.Id == item.Id) is { } now ? w.Replace(now with { Minutes = minutes }) : w);
                        menu.Items.Add(choice);
                    }
                    menu.IsOpen = true;
                };
                text.Children.Add(pace);
            }
        }
        row.Children.Add(text);
        return row;

        Button RowButton(string label, string fullName, Action action)
        {
            var button = new Button { Content = label, Style = (Style)FindResource("PlainButton"), Margin = new(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            AutomationProperties.SetName(button, fullName);
            button.Click += (_, _) => action();
            DockPanel.SetDock(button, Dock.Right);
            return button;
        }
    }

    // Items may have moved on the desktop while a dialog was open, so only the source is replaced.
    private void SetSource(string id, string source) =>
        Change(w => w.Items.FirstOrDefault(i => i.Id == id) is { } now ? w.Replace(now with { Source = source }) : w);

    private void ChoosePhoto(WidgetItem item)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Choose a photo",
            Filter = "Photos|*.jpg;*.jpeg;*.png;*.heic;*.heif;*.webp;*.avif;*.bmp;*.gif;*.tif;*.tiff;*.jxl",
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
        };
        if (dialog.ShowDialog(Window.GetWindow(this)) == true) SetSource(item.Id, dialog.FileName);
    }

    private void ChooseFolder(WidgetItem item)
    {
        var dialog = new OpenFolderDialog { Title = "Choose a folder of photos", InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures) };
        if (dialog.ShowDialog(Window.GetWindow(this)) == true) SetSource(item.Id, dialog.FolderName);
    }

    private void Add(WidgetKind kind)
    {
        var before = _settings.Items.Count;
        Change(w => w.Add(kind, Grid));
        if (_settings.Items.Count == before) _problem("There is no free space of that size on your desktop. Remove or move a widget first.");
        else if (WidgetItem.FamilyOf(kind) == WidgetFamily.Photos && Placed.Children.Count > 0)
        {
            // The next step is choosing a picture, so show where.
            UpdateLayout();
            (Placed.Children[^1] as FrameworkElement)?.BringIntoView();
        }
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
