using Microsoft.Win32;
using Windowly.Core;

namespace Windowly.Core.Tests;

public class ThemeTests
{
    [Theory]
    [InlineData("#0a84ff", true)]
    [InlineData("0a84ff", false)]
    [InlineData("#12345", false)]
    [InlineData("#GG0000", false)]
    [InlineData(null, false)]
    public void Parses_only_full_hex_colors(string? text, bool valid) => Assert.Equal(valid, Rgb.TryParse(text, out _));

    [Fact]
    public void Text_stays_readable_on_every_accent()
    {
        foreach (var (name, color) in Theme.Accents)
        {
            var theme = Theme.From(new ThemeSettings { Accent = color.ToString() });
            double a = theme.OnAccent.Luminance, b = color.Luminance;
            var contrast = (Math.Max(a, b) + 0.05) / (Math.Min(a, b) + 0.05);
            Assert.True(contrast >= 3, $"{name}: {contrast:F2}");
        }
    }
}

/// <summary>Uses a throwaway registry key, never the real startup list.</summary>
public sealed class AutostartTests : IDisposable
{
    private readonly string _root = $@"Software\WindowlyTests-{Guid.NewGuid():N}";
    private Autostart Subject => new($@"{_root}\Run", $@"{_root}\Approved");

    public void Dispose() => Registry.CurrentUser.DeleteSubKeyTree(_root, throwOnMissingSubKey: false);

    [Fact]
    public void Turns_on_moves_and_turns_off()
    {
        Subject.Apply(true, @"C:\A folder\Windowly.exe");
        Assert.Equal(@"""C:\A folder\Windowly.exe""", Subject.RegisteredCommand);
        Subject.Apply(true, @"D:\Windowly.exe");
        Assert.Equal(@"""D:\Windowly.exe""", Subject.RegisteredCommand);
        Subject.Apply(false, @"D:\Windowly.exe");
        Assert.Null(Subject.RegisteredCommand);
        Subject.Apply(false, @"D:\Windowly.exe");
    }

    [Theory]
    [InlineData(2, false)]
    [InlineData(3, true)]
    public void Sees_when_windows_has_switched_it_off(byte state, bool blocked)
    {
        using (var key = Registry.CurrentUser.CreateSubKey($@"{_root}\Approved"))
            key.SetValue("Windowly", new byte[] { state, 0, 0, 0 });
        Assert.Equal(blocked, Subject.IsBlockedByWindows);
    }
}
