using System.Buffers.Binary;
using System.Text;

namespace Windowly.Core.Tests;

public class TrayTests
{
    private static byte[] Message(uint message, uint flags, uint window = 7, uint id = 1, string tip = "", uint icon = 0, uint state = 0, uint version = 0, Guid guid = default)
    {
        var data = new byte[964];
        void Put(int at, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(at), value);
        Put(0, Tray.Signature); Put(4, message); Put(8, 956);
        Put(8 + 4, window); Put(8 + 8, id); Put(8 + 12, flags); Put(8 + 16, 0x8001); Put(8 + 20, icon);
        Encoding.Unicode.GetBytes(tip).CopyTo(data, 8 + 24);
        Put(8 + 280, state); Put(8 + 284, 1); Put(8 + 800, version);
        guid.ToByteArray().CopyTo(data, 8 + 936);
        return data;
    }

    [Fact]
    public void An_app_comes_changes_and_goes()
    {
        var tray = new Tray();
        Assert.Equal(TrayChange.Changed, tray.Read(Message(0, 7, tip: "Mail", icon: 5), out var icon));
        Assert.Equal(("Mail", (nint)5, 0x8001u), (icon!.Tip, icon.Given, icon.Callback));
        tray.Read(Message(1, 4, tip: "Mail, 3 new"), out _);
        Assert.Equal("Mail, 3 new", Assert.Single(tray.Icons).Tip);
        Assert.Equal(5, tray.Icons[0].Given);
        Assert.Equal(TrayChange.Removed, tray.Read(Message(2, 0), out _));
        Assert.Empty(tray.Icons);
    }

    [Fact]
    public void Adding_twice_shows_one_icon()
    {
        var (tray, id) = (new Tray(), Guid.NewGuid());
        tray.Read(Message(0, 7), out _);
        tray.Read(Message(0, 7), out _);
        tray.Read(Message(0, 0x27, window: 8, guid: id), out _);
        tray.Read(Message(0, 0x27, window: 9, guid: id), out _); // the app started again
        Assert.Equal([7u, 9u], tray.Icons.Select(i => i.Window));
        Assert.Single(tray.Clean(w => w == 9));
        Assert.Single(tray.Icons);
    }

    [Fact]
    public void Hidden_icons_and_the_status_bars_own_symbols_are_left_out()
    {
        var tray = new Tray();
        tray.Read(Message(0, 0xF, state: 1), out var icon);
        icon!.Kept = 1;
        Assert.False(icon.IsVisible);
        tray.Read(Message(1, 8, state: 0), out _);
        Assert.True(icon.IsVisible);
        tray.Read(Message(0, 0x27, window: 3, guid: new("7820AE73-23E3-4229-82C1-E41CB67D5B9C")), out _);
        Assert.Single(tray.Icons);
    }

    [Fact]
    public void Apps_are_told_about_clicks_in_the_form_they_asked_for()
    {
        var tray = new Tray();
        tray.Read(Message(0, 7, id: 9), out var icon);
        Assert.Equal(((nuint)9, (nint)0x202), icon!.Tell(0x202, 100, 200));
        tray.Read(Message(4, 0, id: 9, version: 4), out _);
        Assert.Equal(((nuint)(100 | 200 << 16), (nint)(0x202 | 9 << 16)), icon.Tell(0x202, 100, 200));
    }

    [Fact]
    public void Nonsense_is_ignored()
    {
        var tray = new Tray();
        Assert.Equal(TrayChange.None, tray.Read([1, 2, 3], out _));
        Assert.Equal(TrayChange.None, tray.Read(new byte[964], out _));
        Assert.Empty(tray.Icons);
    }
}
