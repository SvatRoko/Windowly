using System.Buffers.Binary;
using System.Runtime.InteropServices;

namespace Windowly.Core;

/// <summary>An app running in the background, as it shows itself beside the clock.</summary>
public sealed class TrayIcon
{
    public uint Window, Id, Callback, Version;
    public Guid Guid;
    public string Tip = "";
    public bool IsHidden;

    /// <summary>The icon as the app gave it, and the copy that is kept, because apps often remove theirs at once.</summary>
    public nint Given, Kept;

    public bool IsVisible => !IsHidden && Kept != 0;

    /// <summary>What to post to the app for something the mouse did at a place on the screen.</summary>
    public (nuint WParam, nint LParam) Tell(uint what, int x, int y) => Version >= 4
        ? ((nuint)((uint)(ushort)x | (uint)(ushort)y << 16), (nint)(what & 0xFFFF | Id << 16))
        : (Id, (nint)what);
}

public enum TrayChange { None, Changed, Removed }

/// <summary>
/// The list of background apps, built from the messages apps send to the taskbar. Their form is
/// that of Shell_NotifyIcon, with every handle in 32 bits.
/// </summary>
public sealed class Tray
{
    public const int Signature = 0x34753423;
    private const int Head = 8, ShortTip = 64, LongTip = 128;
    private const uint HasCallback = 1, HasIcon = 2, HasTip = 4, HasState = 8, HasGuid = 0x20;

    // Windows' own symbols for sound, network and battery. The status bar has its own.
    private static readonly Guid[] Shown = [new("7820AE73-23E3-4229-82C1-E41CB67D5B9C"), new("7820AE74-23E3-4229-82C1-E41CB67D5B9C"), new("7820AE75-23E3-4229-82C1-E41CB67D5B9C")];

    private readonly List<TrayIcon> _icons = [];
    public IReadOnlyList<TrayIcon> Icons => _icons;

    /// <summary>Takes in one message. A new icon is in <see cref="TrayIcon.Given"/>, still to be copied.</summary>
    public TrayChange Read(ReadOnlySpan<byte> data, out TrayIcon? icon)
    {
        icon = null;
        if (data.Length < Head + 24 || Number(data, 0) != Signature) return TrayChange.None;
        var message = Number(data, 4);
        data = data[Head..];
        var flags = Number(data, 12);
        uint window = Number(data, 4), id = Number(data, 8);
        var guid = (flags & HasGuid) != 0 && data.Length >= 952 ? new Guid(data.Slice(936, 16)) : default;
        if (Shown.Contains(guid)) return TrayChange.None;
        icon = _icons.Find(i => guid != default ? i.Guid == guid : i.Window == window && i.Id == id);

        switch (message)
        {
            case 2: // delete
                if (icon is null) return TrayChange.None;
                _icons.Remove(icon);
                return TrayChange.Removed;
            case 4: // set version
                if (icon is not null && data.Length >= 804) icon.Version = Number(data, 800);
                return TrayChange.None;
            case 0 or 1: // add, change. An icon that was missed before is welcome too.
                if (icon is null) _icons.Add(icon = new() { Guid = guid });
                (icon.Window, icon.Id) = (window, id);
                if ((flags & HasCallback) != 0) icon.Callback = Number(data, 16);
                if ((flags & HasIcon) != 0) icon.Given = (int)Number(data, 20);
                if ((flags & HasTip) != 0)
                {
                    var tip = MemoryMarshal.Cast<byte, char>(data[24..Math.Min(data.Length, 24 + 2 * (data.Length >= 280 ? LongTip : ShortTip))]);
                    var end = tip.IndexOf('\0');
                    icon.Tip = new(end < 0 ? tip : tip[..end]);
                }
                if ((flags & HasState) != 0 && data.Length >= 288 && (Number(data, 284) & 1) != 0) icon.IsHidden = (Number(data, 280) & 1) != 0;
                return TrayChange.Changed;
            default: return TrayChange.None;
        }
    }

    /// <summary>Forgets apps that closed without saying so.</summary>
    public IReadOnlyList<TrayIcon> Clean(Func<uint, bool> exists)
    {
        var gone = _icons.Where(i => !exists(i.Window)).ToArray();
        _icons.RemoveAll(gone.Contains);
        return gone;
    }

    private static uint Number(ReadOnlySpan<byte> data, int at) => BinaryPrimitives.ReadUInt32LittleEndian(data[at..]);
}
