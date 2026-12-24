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
        MondaySwitch.IsChecked = settings.WeekStartsOnMonday;
        ShowCalendars(settings);
        ShowPlace(settings);

        var look = (settings.Look, settings.CustomColor + settings.WeekStartsOnMonday);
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
            content.Children.Add(new WidgetPreview(kind, palette, settings.WeekStartsOnMonday ? DayOfWeek.Monday : DayOfWeek.Sunday));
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
        row.Children.Add(RowButton("Remove", "Remove " + name.ToLowerInvariant(), () => Remove(item)));
        if (item.Family == WidgetFamily.Notes) row.Children.Add(RowButton("Edit", "Edit " + name.ToLowerInvariant(), () => EditNote(item.Id)));
        if (item.Family == WidgetFamily.Photos)
        {
            row.Children.Add(RowButton("Folder…", "Choose a folder for the " + name.ToLowerInvariant(), () => ChooseFolder(item)));
            row.Children.Add(RowButton("Photo…", "Choose a picture for the " + name.ToLowerInvariant(), () => ChoosePhoto(item)));
        }
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = name, FontSize = 14 });
        if (item.Family == WidgetFamily.Notes)
            text.Children.Add(new TextBlock
            {
                Style = (Style)FindResource("RowDetail"), TextWrapping = TextWrapping.NoWrap, TextTrimming = TextTrimming.CharacterEllipsis,
                Text = Note.IsEmpty(item) ? "Empty" : item.Title.Length > 0 ? item.Title : Note.Entries(item.Text)[0].Text,
            });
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

    private void Remove(WidgetItem item)
    {
        if (item.Family == WidgetFamily.Notes && !Note.IsEmpty(item) &&
            MessageBox.Show(Window.GetWindow(this)!, "Delete this note? What you wrote in it can't be brought back.", "Windowly", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        Change(w => w.Remove(item.Id));
    }

    /// <summary>Opens in its own program, just as a double-click on the desktop does.</summary>
    private static void EditNote(string id) => System.Diagnostics.Process.Start(Environment.ProcessPath!, ["--note", id]);

    private void ShowCalendars(WidgetSettings settings)
    {
        CalendarList.Children.Clear();
        foreach (var calendar in settings.Calendars)
        {
            var name = calendar.Name.Length > 0 ? calendar.Name : "Calendar";
            var row = new DockPanel { Margin = new(0, 0, 0, 12) };
            var disconnect = new Button { Content = "Disconnect", Style = (Style)FindResource("PlainButton") };
            AutomationProperties.SetName(disconnect, "Disconnect " + name);
            disconnect.Click += (_, _) => Change(w => w with { Calendars = w.Calendars.Where(c => c.Secret != calendar.Secret).ToArray() });
            DockPanel.SetDock(disconnect, Dock.Right);
            row.Children.Add(disconnect);
            row.Children.Add(new TextBlock { Text = name, FontSize = 14, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
            CalendarList.Children.Add(row);
        }
        CalendarHelp.Visibility = settings.Calendars.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnMonday(object sender, RoutedEventArgs e) => Change(w => w with { WeekStartsOnMonday = MondaySwitch.IsChecked == true });

    private void OnOpenGoogle(object sender, RoutedEventArgs e) =>
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("https://calendar.google.com/calendar/r/settings") { UseShellExecute = true });

    private void OnLinkKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) OnConnect(sender, e);
    }

    private async void OnConnect(object sender, RoutedEventArgs e)
    {
        var link = CalendarLink.Text.Trim();
        if (link.StartsWith("webcal://", StringComparison.OrdinalIgnoreCase)) link = "https://" + link["webcal://".Length..];
        if (link.Length == 0 || !ConnectButton.IsEnabled) return;
        if (_settings.Calendars.Any(c => Secret.Reveal(c.Secret) == link)) { ShowStatus("That calendar is already connected."); return; }
        ConnectButton.IsEnabled = false;
        ShowStatus("Connecting…");
        try
        {
            // Trying it now means a wrong address is noticed here, not later on the desktop.
            var today = DateTime.Today;
            var feed = await Task.Run(() => CalendarFeed.Read(System.Text.Encoding.UTF8.GetString(Web.Get(link)), today, today.AddDays(120)));
            Change(w => w with { Calendars = [.. w.Calendars, new CalendarLink { Name = feed.Name, Secret = Secret.Protect(link) }] });
            CalendarLink.Text = "";
            ShowStatus(feed.Events.Count == 0 ? "Connected. There is nothing planned in the next four months." : "Connected. Your next events appear on the desktop in a moment.");
        }
        catch (FormatException) { ShowStatus("That address opens a web page, not a calendar. Copy the one called “Secret address in iCal format”; it ends in .ics."); }
        catch (WebException x) when (x.Status is 404 or 403 or 410) { ShowStatus("Google doesn't recognize that address. Copy the whole “Secret address in iCal format” again."); }
        catch (WebException x) { ShowStatus("That didn't work. " + x.Message); }
        finally { ConnectButton.IsEnabled = true; }
    }

    private void ShowPlace(WidgetSettings settings)
    {
        PlaceName.Text = settings.Place?.Name ?? "My location";
        PlaceDetail.Text = settings.Place is null ? "Uses Windows' location. If that is off, choose a city below." : "Your own location isn't used.";
        MyLocation.Visibility = settings.Place is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private void OnMyLocation(object sender, RoutedEventArgs e) => Change(w => w with { Place = null });

    private void OnLink(object sender, System.Windows.Navigation.RequestNavigateEventArgs e) =>
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true });

    private void OnCityKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) OnFind(sender, e);
    }

    private async void OnFind(object sender, RoutedEventArgs e)
    {
        var name = City.Text.Trim();
        if (name.Length == 0 || !FindButton.IsEnabled) return;
        FindButton.IsEnabled = false;
        Cities.Children.Clear();
        var status = "";
        try
        {
            var language = System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;
            var found = await Task.Run(() => PlaceSearch.Read(Web.Get(PlaceSearch.Address(name, language))));
            if (found.Count == 0) status = $"No place called “{name}” was found. Check the spelling.";
            foreach (var place in found) Cities.Children.Add(PlaceRow(place));
        }
        catch (Exception x) when (x is WebException or FormatException) { status = "That didn't work. " + x.Message; }
        finally { FindButton.IsEnabled = true; }
        CityStatus.Text = status;
        CityStatus.Visibility = status.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private UIElement PlaceRow(PlaceSearch.Found place)
    {
        var row = new DockPanel { Margin = new(0, 12, 0, 0) };
        var choose = new Button { Content = "Choose", Style = (Style)FindResource("PlainButton"), Margin = new(8, 0, 0, 0) };
        AutomationProperties.SetName(choose, $"Choose {place.Name}, {place.Detail}");
        choose.Click += (_, _) =>
        {
            Change(w => w with { Place = new() { Name = place.Name, Latitude = Math.Round(place.Latitude, 2), Longitude = Math.Round(place.Longitude, 2) } });
            Cities.Children.Clear();
            City.Text = "";
        };
        DockPanel.SetDock(choose, Dock.Right);
        row.Children.Add(choose);
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = place.Name, FontSize = 14, TextTrimming = TextTrimming.CharacterEllipsis });
        text.Children.Add(new TextBlock { Text = place.Detail, Style = (Style)FindResource("RowDetail"), TextWrapping = TextWrapping.NoWrap, TextTrimming = TextTrimming.CharacterEllipsis });
        row.Children.Add(text);
        return row;
    }

    private void ShowStatus(string text)
    {
        CalendarStatus.Text = text;
        CalendarStatus.Visibility = Visibility.Visible;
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
        else if (WidgetItem.FamilyOf(kind) == WidgetFamily.Notes) EditNote(_settings.Items[^1].Id);
        else if (WidgetItem.FamilyOf(kind) == WidgetFamily.Calendar && kind != WidgetKind.MonthCalendar && _settings.Calendars.Count == 0) CalendarCard.BringIntoView();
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
