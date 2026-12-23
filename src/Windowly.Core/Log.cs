namespace Windowly.Core;

/// <summary>A small local log for problems only. Starts over once it passes 256 KB.</summary>
public static class Log
{
    public static void Write(string message)
    {
        try
        {
            Directory.CreateDirectory(AppPaths.DataDir);
            var file = new FileInfo(AppPaths.LogFile);
            var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {message}{Environment.NewLine}";
            if (file.Exists && file.Length > 256 * 1024) File.WriteAllText(file.FullName, line);
            else File.AppendAllText(file.FullName, line);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Logging must never take the app down.
        }
    }
}
