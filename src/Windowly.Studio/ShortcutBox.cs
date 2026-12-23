using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using Windowly.Core;

namespace Windowly.Studio;

/// <summary>Shows a shortcut. Click it and press keys to change it, Backspace to clear, Esc to cancel.</summary>
internal sealed class ShortcutBox : Button
{
    private string? _value;
    private bool _recording;

    /// <summary>Returns why a shortcut can't be used, or null if it's fine.</summary>
    public Func<Shortcut, string?>? Check { get; set; }
    public Action<string?>? Problem { get; set; }
    public event Action<string?>? Changed;

    public string? Value
    {
        get => _value;
        set { _value = value; Show(); }
    }

    public ShortcutBox()
    {
        SetResourceReference(StyleProperty, "PlainButton");
        MinWidth = 150;
        ToolTip = "Click, then press the new keys. Backspace clears it, Esc cancels.";
        Click += (_, _) => { _recording = true; Problem?.Invoke(null); Focus(); Show(); };
        LostKeyboardFocus += (_, _) => { _recording = false; Show(); };
        Show();
    }

    private void Show()
    {
        Content = _recording ? "Press the keys…" : string.IsNullOrEmpty(_value) ? "None" : _value;
        AutomationProperties.SetHelpText(this, (string)Content);
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        if (!_recording) { base.OnPreviewKeyDown(e); return; }
        e.Handled = true;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin) return;

        var held = Keyboard.Modifiers;
        uint modifiers = (held.HasFlag(ModifierKeys.Alt) ? Shortcut.Alt : 0) | (held.HasFlag(ModifierKeys.Control) ? Shortcut.Ctrl : 0) |
            (held.HasFlag(ModifierKeys.Shift) ? Shortcut.Shift : 0) |
            (Keyboard.IsKeyDown(Key.LWin) || Keyboard.IsKeyDown(Key.RWin) ? Shortcut.Win : 0);
        if (modifiers == 0 && key == Key.Escape) { Finish(); return; }
        if (modifiers == 0 && key is Key.Back or Key.Delete) { Finish(); Changed?.Invoke(null); return; }

        var shortcut = new Shortcut(modifiers, (uint)KeyInterop.VirtualKeyFromKey(key));
        var problem = !shortcut.IsUsable ? "Use Ctrl, Alt or Win together with a letter, number, F-key, arrow or navigation key."
            : shortcut.ToString() == _value ? null
            : Check?.Invoke(shortcut) ?? (IsTaken(shortcut) ? $"{shortcut} is already used by Windows or another program." : null);
        Problem?.Invoke(problem);
        if (problem is not null) return; // keep listening for a better one
        Finish();
        if (shortcut.ToString() != _value) Changed?.Invoke(shortcut.ToString());
    }

    private void Finish() { _recording = false; Show(); }

    private bool IsTaken(Shortcut s)
    {
        if (PresentationSource.FromVisual(this) is not HwndSource source) return false;
        const int probe = 0x7001;
        if (!RegisterHotKey(source.Handle, probe, s.Modifiers, s.Key)) return true;
        UnregisterHotKey(source.Handle, probe);
        return false;
    }

    [DllImport("user32")]
    private static extern bool RegisterHotKey(nint hwnd, int id, uint modifiers, uint key);
    [DllImport("user32")]
    private static extern bool UnregisterHotKey(nint hwnd, int id);
}
