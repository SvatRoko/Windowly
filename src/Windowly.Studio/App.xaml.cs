using System.Runtime.InteropServices;
using System.Windows;
using Windowly.Core;

namespace Windowly.Studio;

public partial class App : Application
{
    private Mutex? _mutex;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += (_, args) => Log.Write($"Studio error: {args.Exception}");
        if (e.Args is ["--note", var id, .. var rest])
        {
            _mutex = new Mutex(false, AppPaths.StudioMutex + ".Note." + id, out var isOnly);
            if (!isOnly) { Shutdown(); return; } // it is already open
            new NoteWindow(id, rest is [var x, var y] && int.TryParse(x, out var left) && int.TryParse(y, out var top) ? new Point(left, top) : null).Show();
            return;
        }
        _mutex = new Mutex(false, AppPaths.StudioMutex, out var isFirst);
        if (!isFirst)
        {
            var existing = FindWindow(null, StudioWindow.WindowTitle);
            if (existing != 0)
            {
                if (IsIconic(existing)) ShowWindow(existing, 9 /* SW_RESTORE */);
                SetForegroundWindow(existing);
            }
            Shutdown();
            return;
        }

        var window = new StudioWindow();
        if (e.Args.Contains("--widgets")) window.ShowWidgets();
        if (e.Args.Contains("--dock")) window.ShowDock();
        window.Show();
    }

    [DllImport("user32", CharSet = CharSet.Unicode)]
    private static extern nint FindWindow(string? className, string title);
    [DllImport("user32")]
    private static extern bool SetForegroundWindow(nint hwnd);
    [DllImport("user32")]
    private static extern bool ShowWindow(nint hwnd, int command);
    [DllImport("user32")]
    private static extern bool IsIconic(nint hwnd);
}
