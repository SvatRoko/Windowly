using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using Windowly.Core;

namespace Windowly.Studio;

/// <summary>Saves arrangements of widgets and switches between them.</summary>
public partial class LayoutsPage : UserControl
{
    private Action<Func<Settings, Settings>> _change = _ => { };
    private Action<string?> _problem = _ => { };
    private WidgetSettings _settings = new();

    public LayoutsPage()
    {
        InitializeComponent();
        LayoutName.MaxLength = Layouts.MaxNameLength;
        IsVisibleChanged += (_, _) => { if (IsVisible) Render(_settings); };
    }

    internal void Attach(Action<Func<Settings, Settings>> change, Action<string?> problem) => (_change, _problem) = (change, problem);

    private void Change(Func<WidgetSettings, WidgetSettings> change) => _change(s => s with { Widgets = change(s.Widgets) });

    internal void Render(WidgetSettings settings)
    {
        _settings = settings;
        if (!IsVisible) return;
        var now = settings.Capture();
        NowPicture.Child = Picture(now, 208, settings);
        NowDetail.Text = Describe(now);
        UndoButton.Visibility = settings.Previous is null ? Visibility.Collapsed : Visibility.Visible;

        Saved.Children.Clear();
        foreach (var layout in settings.Layouts)
        {
            if (Saved.Children.Count > 0) Saved.Children.Add(new Border { Style = (Style)FindResource("RowLine") });
            Saved.Children.Add(Row(layout));
        }
        SavedHint.Text = "Arrange your desktop the way you like it, then give it a name above. The widgets, their places and their look are saved.";
        SavedHint.Visibility = settings.Layouts.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        PutAway.Children.Clear();
        foreach (var note in settings.PutAway.Where(n => !Note.IsEmpty(n))) PutAway.Children.Add(NoteRow(note));
        PutAwaySection.Visibility = PutAway.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private static string Describe(SavedLayout layout) => layout.Items.Count switch
    {
        0 => "No widgets",
        1 => $"1 widget, {layout.Look} look",
        var n => $"{n} widgets, {layout.Look} look",
    };

    /// <summary>A small desktop with the widgets in their places.</summary>
    private static Border Picture(SavedLayout layout, double width, WidgetSettings settings)
    {
        double screenWidth = SystemParameters.WorkArea.Width, screenHeight = SystemParameters.WorkArea.Height;
        var grid = new WidgetGrid(screenWidth, screenHeight);
        var canvas = new Canvas { Width = screenWidth * WidgetPreview.Zoom, Height = screenHeight * WidgetPreview.Zoom };
        foreach (var item in grid.Arrange(layout.Items))
        {
            var preview = new WidgetPreview(item.Kind, WidgetPalette.For(layout.Look, layout.CustomColor, item.Family), settings.WeekStartsOnMonday ? DayOfWeek.Monday : DayOfWeek.Sunday);
            var (x, y) = grid.Position(item.Column, item.Row);
            Canvas.SetLeft(preview, x * WidgetPreview.Zoom);
            Canvas.SetTop(preview, y * WidgetPreview.Zoom);
            canvas.Children.Add(preview);
        }
        var picture = new Border { Width = width, Height = width * screenHeight / screenWidth, CornerRadius = new(8), Child = new Viewbox { Child = canvas } };
        picture.SetResourceReference(Border.BackgroundProperty, "RaisedBrush");
        return picture;
    }

    private DockPanel Row(SavedLayout layout)
    {
        var row = new DockPanel { Margin = new(0, 14, 0, 14) };
        var picture = Picture(layout, 144, _settings);
        picture.Margin = new(0, 0, 16, 0);
        row.Children.Add(picture);
        row.Children.Add(Button("Delete", "Delete " + layout.Name, () =>
        {
            if (Ask($"Delete the layout “{layout.Name}”? Your desktop stays as it is.")) Change(w => w.DeleteLayout(layout.Id));
        }));
        var showing = _settings.IsShowing(layout);
        if (!showing)
        {
            row.Children.Add(Button("Update", "Update " + layout.Name + " to match the desktop", () =>
            {
                if (Ask($"Replace “{layout.Name}” with what is on your desktop now?")) Change(w => w.UpdateLayout(layout.Id));
            }));
            row.Children.Add(Button("Apply", "Apply " + layout.Name, () => Change(w => w.ApplyLayout(layout.Id))));
        }
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = layout.Name, FontSize = 14, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = layout.Name });
        text.Children.Add(new TextBlock { Text = Describe(layout), Style = (Style)FindResource("RowDetail") });
        if (showing) text.Children.Add(new TextBlock { Text = "On your desktop", Style = (Style)FindResource("RowDetail") });
        row.Children.Add(text);
        return row;
    }

    private DockPanel NoteRow(WidgetItem note)
    {
        var name = note.Title.Length > 0 ? note.Title : Note.Entries(note.Text)[0].Text;
        var row = new DockPanel { Margin = new(0, 6, 0, 6) };
        row.Children.Add(Button("Delete", "Delete the note " + name, () =>
        {
            if (Ask("Delete this note? What you wrote in it can't be brought back.")) Change(w => w.Remove(note.Id));
        }));
        row.Children.Add(Button("Show", "Show the note " + name, () =>
        {
            Change(w => w.BringBack(note.Id, new WidgetGrid(SystemParameters.WorkArea.Width, SystemParameters.WorkArea.Height)));
            if (_settings.PutAway.Any(n => n.Id == note.Id)) _problem("There is no free space of that size on your desktop. Remove or move a widget first.");
        }));
        row.Children.Add(new TextBlock { Text = name, FontSize = 14, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
        return row;
    }

    private Button Button(string text, string name, Action click)
    {
        var button = new Button { Content = text, Style = (Style)FindResource("PlainButton"), Margin = new(8, 0, 0, 0) };
        AutomationProperties.SetName(button, name);
        button.Click += (_, _) => click();
        DockPanel.SetDock(button, Dock.Right);
        return button;
    }

    private bool Ask(string question) =>
        MessageBox.Show(Window.GetWindow(this)!, question, "Windowly", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes;

    private void OnUndo(object sender, RoutedEventArgs e) => Change(w => w.UndoLayout());

    private void OnNameKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) OnSave(sender, e);
    }

    private void OnNameChanged(object sender, TextChangedEventArgs e)
    {
        Status.Visibility = Visibility.Collapsed;
        NameHint.Visibility = LayoutName.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnSave(object sender, RoutedEventArgs e)
    {
        var name = LayoutName.Text.Trim();
        var same = _settings.Layouts.FirstOrDefault(l => l.Name.Equals(name, StringComparison.CurrentCultureIgnoreCase));
        var problem = name.Length == 0 ? "Type a name first."
            : same is not null ? $"You already have “{same.Name}”. Pick another name, or use Update below." : "";
        Status.Text = problem;
        Status.Visibility = problem.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (problem.Length > 0) { LayoutName.Focus(); return; }
        Change(w => w.SaveLayout(name));
        LayoutName.Text = "";
    }
}
