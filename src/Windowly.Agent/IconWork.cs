using System.Diagnostics;
using System.Security.Principal;
using Windowly.Core;
using Windowly.Core.Icons;

namespace Windowly.Agent;

/// <summary>The short runs of this program that change icons and then close.</summary>
internal static class IconWork
{
    public static int Run()
    {
        using var turn = new Mutex(false, AppPaths.IconsMutex);
        try { if (!turn.WaitOne(TimeSpan.FromMinutes(2))) return 1; }
        catch (AbandonedMutexException) { }
        try
        {
            // Read only now: while this waited, the look may have changed again.
            if (!new SettingsStore(AppPaths.SettingsFile).TryLoad(out var settings)) return 1;
            Shell.Run(() => StartIcons.Apply(settings, StartPlace.Own, StartPlace.Shared));
            return 0;
        }
        catch (Exception e)
        {
            Log.Write($"Icons could not be changed: {e}");
            return 1;
        }
        finally { turn.ReleaseMutex(); }
    }

    public static int RunDock(nint window, uint message, string[] apps)
    {
        try
        {
            if (!new SettingsStore(AppPaths.SettingsFile).TryLoad(out var settings)) return 1;
            var wanted = apps.Select(a => a.Split('|', 2)).Where(a => a.Length == 2).Select(a => new DockApp { Id = a[0], Path = a[1] }).ToArray();
            Shell.Run(() => DockIcons.Make(wanted, settings));
            return 0;
        }
        catch (Exception e)
        {
            Log.Write($"The dock's icons could not be made: {e}");
            return 1;
        }
        finally { Native.PostMessage(window, message, 0, 0); }
    }

    public static int RunShared(string[] how)
    {
        var place = StartPlace.Shared;
        try
        {
            if (how is ["on", var user])
            {
                AllowUser(place, new SecurityIdentifier(user));
                Shell.Run(() => StartIcons.ChangeShared(place));
            }
            else if (how is ["off"]) Shell.Run(() => StartIcons.Restore(place));
            else return 2;
            return 0;
        }
        catch (Exception) { return 1; } // no log: with administrator rights, don't write to the user's folder
    }

    /// <summary>
    /// Creates the icon folder and lets this user replace the files in it. Only a folder that is new
    /// gets that permission; one that exists could have been swapped for a link to somewhere else.
    /// </summary>
    private static void AllowUser(StartPlace place, SecurityIdentifier user)
    {
        if (Directory.Exists(place.Icons)) return;
        Directory.CreateDirectory(place.Icons);
        var icacls = Path.Combine(Environment.SystemDirectory, "icacls.exe");
        using var run = Process.Start(new ProcessStartInfo(icacls, [place.Icons, "/grant", $"*{user.Value}:(OI)(CI)M"]) { CreateNoWindow = true, UseShellExecute = false });
        run?.WaitForExit(10_000);
    }
}
