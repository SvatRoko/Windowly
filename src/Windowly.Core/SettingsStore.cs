using System.Text.Json;

namespace Windowly.Core;

/// <summary>Reads and writes settings.json. Writes are atomic, so a reader never sees half a file.</summary>
public sealed class SettingsStore(string path)
{
    public string BrokenCopyPath => Path.ChangeExtension(path, ".broken.json");

    /// <summary>
    /// Returns true with the settings, or with defaults when there is no file yet.
    /// Returns false when the file exists but can't be read; the caller decides what to keep.
    /// </summary>
    public bool TryLoad(out Settings settings)
    {
        settings = new Settings();
        try
        {
            var json = Read();
            ReadOnlySpan<byte> span = json;
            if (span.StartsWith("\uFEFF"u8)) span = span[3..]; // Notepad can add a byte order mark
            var loaded = JsonSerializer.Deserialize(span, SettingsJson.Default.Settings);
            if (loaded is null) return false;
            settings = loaded.Normalized();
            return true;
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            return true;
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
            Log.Write($"Could not read {path}: {e.Message}");
            return false;
        }
    }

    /// <summary>Another program, such as a backup or virus scan, may hold the file for a moment.</summary>
    private byte[] Read() => Patiently(() =>
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var bytes = new byte[file.Length];
        file.ReadExactly(bytes);
        return bytes;
    });

    private static T Patiently<T>(Func<T> action)
    {
        for (var attempt = 1; ; attempt++)
        {
            try { return action(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException && e is not (FileNotFoundException or DirectoryNotFoundException) && attempt < 8) { Thread.Sleep(30); }
        }
    }

    public void Save(Settings settings)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);

        // Never silently discard a file someone was editing by hand.
        if (File.Exists(path) && !TryLoad(out _))
            File.Copy(path, BrokenCopyPath, overwrite: true);

        var temp = path + ".tmp";
        File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(settings.Normalized(), SettingsWriter.Json.Settings));
        Patiently(() => { File.Move(temp, path, overwrite: true); return 0; });
    }

    /// <summary>Applies a change on top of what is on disk now, so the agent and Studio don't undo each other.</summary>
    public Settings Update(Func<Settings, Settings> change)
    {
        using var turn = new Mutex(false, AppPaths.SettingsMutex);
        var mine = false;
        try
        {
            try { mine = turn.WaitOne(3000); }
            catch (AbandonedMutexException) { mine = true; } // the other program closed while saving
            if (!TryLoad(out var current) && !IsBroken()) throw new IOException("The settings file is in use by another program.");
            var updated = change(current).Normalized();
            Save(updated);
            return updated;
        }
        finally { if (mine) turn.ReleaseMutex(); }
    }

    /// <summary>True when the file can be read but makes no sense. Only then may it be replaced.</summary>
    private bool IsBroken()
    {
        try { Read(); return true; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }
}
