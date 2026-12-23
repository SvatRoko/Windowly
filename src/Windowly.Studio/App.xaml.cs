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

        DispatcherUnhandledException += (_, args) => Log.Write($"Studio error: {args.Exception}");
        new StudioWindow().Show();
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
