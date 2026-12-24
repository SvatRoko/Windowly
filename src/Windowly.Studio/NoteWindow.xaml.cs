using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Windowly.Core;

namespace Windowly.Studio;

/// <summary>Writes one note. Everything is saved while typing, so closing never loses anything.</summary>
public partial class NoteWindow : Window
{
    private readonly SettingsStore _store = new(AppPaths.SettingsFile);
    private readonly DispatcherTimer _save = new() { Interval = TimeSpan.FromMilliseconds(400) };
    private readonly string _id;
    private bool _ready;

    /// <param name="corner">Where to open, in screen pixels: on top of the note's widget.</param>
    public NoteWindow(string id, Point? corner = null)
    {
        _id = id;
        _store.TryLoad(out var settings);
        ThemeResources.Apply(Application.Current.Resources, Theme.From(settings.Theme));
        InitializeComponent();
        var note = settings.Widgets.Items.Concat(settings.Widgets.PutAway).FirstOrDefault(i => i.Id == id) ?? new WidgetItem();
        NoteTitle.Text = note.Title;
        NoteText.Text = Note.Plain(note.Text);
        Checklist.IsChecked = note.Checklist;
        ShowHint();
        _ready = true;

        WindowStartupLocation = corner is null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.Manual;
        if (corner is { } at)
        {
            var dpi = VisualTreeHelper.GetDpi(this);
            var area = SystemParameters.WorkArea;
            Left = Math.Clamp(at.X / dpi.DpiScaleX, area.Left, Math.Max(area.Left, area.Right - Width));
            Top = Math.Clamp(at.Y / dpi.DpiScaleY, area.Top, Math.Max(area.Top, area.Bottom - Height));
        }
        _save.Tick += (_, _) => Save();
        SourceInitialized += (_, _) => StudioWindow.MatchTitleBar(this);
        Loaded += (_, _) =>
        {
            Activate();
            var first = NoteTitle.Text.Length == 0 && NoteText.Text.Length == 0 ? NoteTitle : NoteText;
            first.Focus();
            first.CaretIndex = first.Text.Length;
        };
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
        Closing += (_, e) => { if (_save.IsEnabled && !Save()) e.Cancel = !Discard(); };
    }

    private void ShowHint() => Hint.Text = Checklist.IsChecked == true ? "One thing per line. Tick them off on the desktop." : "Turns every line into something to tick off.";

    private void OnChanged(object sender, RoutedEventArgs e)
    {
        if (!_ready) return;
        _save.Stop();
        _save.Start();
    }

    private void OnChecklist(object sender, RoutedEventArgs e)
    {
        if (!_ready) return;
        ShowHint();
        OnChanged(sender, e);
    }

    private void OnDone(object sender, RoutedEventArgs e) => Close();

    private bool Save()
    {
        _save.Stop();
        string title = NoteTitle.Text.Trim(), text = NoteText.Text.ReplaceLineEndings("\n").TrimEnd();
        var checklist = Checklist.IsChecked == true;
        try
        {
            _store.Update(s => s with
            {
                Widgets = s.Widgets.Edit(_id, n =>
                {
                    var changed = n.Title != title || Note.Plain(n.Text) != text;
                    return n with { Title = title, Text = checklist ? Note.KeepTicks(text, n.Text) : text, Checklist = checklist, Edited = changed ? DateTime.Now : n.Edited };
                }),
            });
            Title = "Note";
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Title = "Note (not saved yet)";
            _save.Start(); // keep trying
            return false;
        }
    }

    private bool Discard() => MessageBox.Show(this, "Your note couldn't be saved because another program is using the settings file. Close and lose the last changes?",
        "Windowly", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes;
}
