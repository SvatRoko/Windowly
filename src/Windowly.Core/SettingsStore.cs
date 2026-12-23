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
            var json = File.ReadAllBytes(path);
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

    public void Save(Settings settings)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);

        // Never silently discard a file someone was editing by hand.
        if (File.Exists(path) && !TryLoad(out _))
            File.Copy(path, BrokenCopyPath, overwrite: true);

        var temp = path + ".tmp";
        File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(settings.Normalized(), SettingsJson.Default.Settings));
        File.Move(temp, path, overwrite: true);
    }

    /// <summary>Applies a change on top of what is on disk now, so the agent and Studio don't undo each other.</summary>
    public Settings Update(Func<Settings, Settings> change)
    {
        TryLoad(out var current);
        var updated = change(current).Normalized();
        Save(updated);
        return updated;
    }
}
