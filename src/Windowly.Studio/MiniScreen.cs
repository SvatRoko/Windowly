using System.IO;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Windowly.Core;

namespace Windowly.Studio;

/// <summary>A small picture of your screen with a window on it. When editable, drag the window or its edges.</summary>
internal sealed class MiniScreen : FrameworkElement
{
    private const double Grip = 9;
    private static readonly ImageBrush? Wallpaper = LoadWallpaper();

    private WindowPreset _preset = new();
    private WindowPreset? _dragStart;
    private Point _mouseStart;
    private Edges _edges;

    public bool Editable { get; init; }
    public bool KeepCentered { get; set; }

    /// <summary>Raised while dragging (false) and once at the end (true).</summary>
    public event Action<WindowPreset, bool>? Edited;

    public WindowPreset Preset
    {
        get => _preset;
        set { _preset = value; InvalidateVisual(); }
    }

    public MiniScreen()
    {
        Loaded += (_, _) => Focusable = Editable;
        SetResourceReference(FocusVisualStyleProperty, "FocusRing");
    }

    private Rect WindowRect => new(
        _preset.X / 100 * ActualWidth, _preset.Y / 100 * ActualHeight,
        _preset.Width / 100 * ActualWidth, _preset.Height / 100 * ActualHeight);

    protected override Size MeasureOverride(Size available)
    {
        // Same shape as the main screen.
        var width = double.IsInfinity(available.Width) ? 320 : available.Width;
        return new(width, width * SystemParameters.PrimaryScreenHeight / SystemParameters.PrimaryScreenWidth);
    }

    protected override void OnRender(DrawingContext dc)
    {
        var screen = new Rect(RenderSize);
        var round = Editable ? 8 : 5;
        dc.DrawRoundedRectangle(Wallpaper as Brush ?? (Brush)FindResource("RaisedBrush"), null, screen, round, round);

        var window = WindowRect;
        window.Inflate(-0.5, -0.5);
        var corner = _preset.Maximized ? round : Editable ? 6 : 3;
        dc.DrawRoundedRectangle((Brush)FindResource("SurfaceBrush"),
            new Pen((Brush)FindResource(Editable ? "AccentBrush" : "HairlineBrush"), Editable ? 2 : 1), window, corner, corner);
        if (!Editable) return;

        var text = new FormattedText($"{_preset.Width:0.#}% × {_preset.Height:0.#}%",
            System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            new Typeface((FontFamily)FindResource("ThemeFont"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal),
            13, (Brush)FindResource("TextBrush"), VisualTreeHelper.GetDpi(this).PixelsPerDip);
        if (text.Width < window.Width - 8 && text.Height < window.Height - 4)
            dc.DrawText(text, new(window.X + (window.Width - text.Width) / 2, window.Y + (window.Height - text.Height) / 2));
    }

    private Edges HitEdges(Point p)
    {
        var r = WindowRect;
        var near = Rect.Inflate(r, Grip, Grip);
        if (!near.Contains(p)) return Edges.None;
        var edges = Edges.None;
        if (Math.Abs(p.X - r.Left) <= Grip) edges |= Edges.Left;
        else if (Math.Abs(p.X - r.Right) <= Grip) edges |= Edges.Right;
        if (Math.Abs(p.Y - r.Top) <= Grip) edges |= Edges.Top;
        else if (Math.Abs(p.Y - r.Bottom) <= Grip) edges |= Edges.Bottom;
        return edges;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (!Editable) return;
        var p = e.GetPosition(this);
        if (_dragStart is null)
        {
            Cursor = HitEdges(p) switch
            {
                Edges.Left or Edges.Right => Cursors.SizeWE,
                Edges.Top or Edges.Bottom => Cursors.SizeNS,
                Edges.Left | Edges.Top or Edges.Right | Edges.Bottom => Cursors.SizeNWSE,
                Edges.Right | Edges.Top or Edges.Left | Edges.Bottom => Cursors.SizeNESW,
                _ => WindowRect.Contains(p) && !KeepCentered ? Cursors.SizeAll : Cursors.Arrow,
            };
            return;
        }
        Preset = Layout.Drag(_dragStart, _edges, (p.X - _mouseStart.X) / ActualWidth * 100, (p.Y - _mouseStart.Y) / ActualHeight * 100, KeepCentered);
        Edited?.Invoke(Preset, false);
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        if (!Editable) return;
        Focus();
        var p = e.GetPosition(this);
        _edges = HitEdges(p);
        if (_edges == Edges.None && !WindowRect.Contains(p)) return;
        _mouseStart = p;
        _dragStart = Preset;
        CaptureMouse();
        e.Handled = true;
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e) => ReleaseMouseCapture();

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        if (_dragStart is null) return;
        var changed = _dragStart != Preset;
        _dragStart = null;
        if (changed) Edited?.Invoke(Preset, true);
    }

    /// <summary>Arrow keys move the window; with Shift they resize it.</summary>
    protected override void OnKeyDown(KeyEventArgs e)
    {
        var (dx, dy) = e.Key switch { Key.Left => (-1, 0), Key.Right => (1, 0), Key.Up => (0, -1), Key.Down => (0, 1), _ => (0, 0) };
        if (!Editable || (dx, dy) == (0, 0)) return;
        e.Handled = true;
        var resize = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
        var edges = !resize ? Edges.None : dx != 0 ? Edges.Right : Edges.Bottom;
        var changed = Layout.Drag(Preset, edges, dx * 2, dy * 2, KeepCentered);
        if (changed == Preset) return;
        Preset = changed;
        Edited?.Invoke(Preset, true);
    }

    protected override AutomationPeer? OnCreateAutomationPeer() => Editable ? new Peer(this) : null;

    private sealed class Peer(MiniScreen owner) : FrameworkElementAutomationPeer(owner)
    {
        protected override string GetNameCore() =>
            $"Window position, {owner.Preset.Width:0.#}% by {owner.Preset.Height:0.#}%. Arrow keys move, Shift and arrow keys resize.";
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Custom;
    }

    private static ImageBrush? LoadWallpaper()
    {
        try
        {
            var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"Microsoft\Windows\Themes\TranscodedWallpaper");
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.CreateOptions = BitmapCreateOptions.IgnoreImageCache;
            image.DecodePixelWidth = 900;
            image.UriSource = new Uri(path);
            image.EndInit();
            var brush = new ImageBrush(image) { Stretch = Stretch.UniformToFill };
            brush.Freeze();
            return brush;
        }
        catch (Exception e) when (e is IOException or NotSupportedException or UnauthorizedAccessException or FileFormatException)
        {
            return null; // a plain color is used instead
        }
    }
}
