using Windowly.Agent;
using Windowly.Core;

// Windowly.exe          starts the agent, or opens Studio if it is already running
// Windowly.exe --quit   asks a running agent to close
// Windowly.exe --icons  brings the icons in Start in line with the settings, then closes
// Windowly.exe --dock-icons <window> <message> <id|path> ...   makes icons for the dock, then tells it
// Windowly.exe --shared-icons on <user> | off   the same for shortcuts everyone shares; needs an administrator
if (args is ["--icons"]) return IconWork.Run();
if (args is ["--dock-icons", var window, var message, .. var apps]) return IconWork.RunDock(nint.Parse(window), uint.Parse(message), apps);
if (args is ["--shared-icons", .. var how]) return IconWork.RunShared(how);

var running = Native.FindWindow(Agent.WindowClass, null);

if (args.Contains("--quit"))
{
    if (running != 0) Native.PostMessage(running, Native.WM_CLOSE, 0, 0);
    return 0;
}

using var mutex = new Mutex(initiallyOwned: false, AppPaths.AgentMutex, out var isFirst);
if (!isFirst)
{
    if (running != 0)
    {
        Native.GetWindowThreadProcessId(running, out var pid);
        Native.AllowSetForegroundWindow(pid);
        Native.PostMessage(running, Agent.OpenStudioMessage, 0, 0);
    }
    return 0;
}

try
{
    return Agent.Run();
}
catch (Exception e)
{
    Log.Write($"Agent stopped: {e}");
    return 1;
}
