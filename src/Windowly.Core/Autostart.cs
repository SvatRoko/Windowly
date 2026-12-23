using Microsoft.Win32;

namespace Windowly.Core;

/// <summary>Starts the agent at sign-in through the current user's Run key. Needs no administrator rights.</summary>
public sealed class Autostart(
    string runKey = @"Software\Microsoft\Windows\CurrentVersion\Run",
    string approvedKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run")
{
    private const string ValueName = "Windowly";

    public string? RegisteredCommand
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(runKey);
            return key?.GetValue(ValueName) as string;
        }
    }

    /// <summary>True when the entry was switched off in Task Manager or Windows Settings, which overrides ours.</summary>
    public bool IsBlockedByWindows
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(approvedKey);
            return key?.GetValue(ValueName) is byte[] { Length: > 0 } state && (state[0] & 1) == 1;
        }
    }

    public void Apply(bool enabled, string agentPath)
    {
        var command = $"\"{agentPath}\"";
        if (enabled)
        {
            if (RegisteredCommand == command) return;
            using var key = Registry.CurrentUser.CreateSubKey(runKey);
            key.SetValue(ValueName, command);
        }
        else
        {
            using var key = Registry.CurrentUser.OpenSubKey(runKey, writable: true);
            key?.DeleteValue(ValueName, throwOnMissingValue: false);
        }
    }
}
