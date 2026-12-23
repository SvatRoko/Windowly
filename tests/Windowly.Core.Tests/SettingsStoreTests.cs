using Windowly.Core;

namespace Windowly.Core.Tests;

public sealed class SettingsStoreTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("windowly-tests-").FullName;
    private string FilePath => Path.Combine(_dir, "settings.json");
    private SettingsStore Store => new(FilePath);

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Fact]
    public void Missing_file_gives_defaults()
    {
        Assert.True(Store.TryLoad(out var s));
        Assert.Equal(new Settings().ToJson(), s.ToJson());
    }

    [Fact]
    public void Saved_settings_load_back()
    {
        var saved = new Settings { StartAtSignIn = false, Theme = new() { Accent = "#30D158", CornerRadius = 8 },
            Windows = new() { Rules = [new() { App = "chrome.exe", Preset = "Island", Locked = true }] } };
        Store.Save(saved);
        Assert.True(Store.TryLoad(out var loaded));
        Assert.Equal(saved.ToJson(), loaded.ToJson());
    }

    [Fact]
    public void Hand_edited_file_with_comments_bom_and_bad_values_is_repaired()
    {
        File.WriteAllText(FilePath,
            """{ /* mine */ "theme": { "accent": "blue-ish", "cornerRadius": 900, "fontFamily": null, }, }""",
            new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        Assert.True(Store.TryLoad(out var s));
        Assert.True(s.StartAtSignIn);
        Assert.Equal(ThemeSettings.DefaultAccent, s.Theme.Accent);
        Assert.Equal(ThemeSettings.MaxCornerRadius, s.Theme.CornerRadius);
        Assert.Equal(ThemeSettings.DefaultFont, s.Theme.FontFamily);
    }

    [Fact]
    public void Shortcuts_are_written_readably()
    {
        Store.Save(new Settings());
        Assert.Contains("\"Ctrl+Alt+Shift+B\"", File.ReadAllText(FilePath));
    }

    [Fact]
    public void Null_theme_is_repaired()
    {
        File.WriteAllText(FilePath, """{ "theme": null }""");
        Assert.True(Store.TryLoad(out var s));
        Assert.Equal(new ThemeSettings(), s.Theme);
    }

    [Fact]
    public void Unreadable_file_is_reported_and_backed_up_before_overwriting()
    {
        File.WriteAllText(FilePath, "{ oops");
        Assert.False(Store.TryLoad(out _));
        Store.Save(new Settings());
        Assert.Equal("{ oops", File.ReadAllText(Store.BrokenCopyPath));
        Assert.True(Store.TryLoad(out _));
    }

    [Fact]
    public void Update_keeps_changes_made_elsewhere()
    {
        Store.Save(new Settings { StartAtSignIn = false });
        Store.Update(s => s with { Theme = s.Theme with { CornerRadius = 4 } });
        Store.TryLoad(out var loaded);
        Assert.False(loaded.StartAtSignIn);
        Assert.Equal(4, loaded.Theme.CornerRadius);
    }
}
