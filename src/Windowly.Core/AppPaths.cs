namespace Windowly.Core;

/// <summary>Where Windowly keeps its files, and the names its two programs use to find each other.</summary>
public static class AppPaths
{
    /// <summary>Set this to use a separate data folder for testing. Sign-in startup is then left alone.</summary>
    public const string DataDirVariable = "WINDOWLY_DATA_DIR";

    public const string AgentMutex = @"Local\Windowly.Agent";
    public const string StudioMutex = @"Local\Windowly.Studio";

    public static bool IsIsolated => !string.IsNullOrEmpty(Environment.GetEnvironmentVariable(DataDirVariable));

    public static string DataDir =>
        IsIsolated
            ? Path.GetFullPath(Environment.GetEnvironmentVariable(DataDirVariable)!)
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Windowly");

    public static string SettingsFile => Path.Combine(DataDir, "settings.json");
    public static string LogFile => Path.Combine(DataDir, "windowly.log");
}
