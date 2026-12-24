using System.Runtime.InteropServices;
using System.Text;

namespace Windowly.Core;

/// <summary>Encrypts text so that only this Windows account on this PC can read it back.</summary>
public static unsafe partial class Secret
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Blob { public uint Size; public byte* Data; }

    private const uint NoPrompts = 1;

    public static string Protect(string text) => Convert.ToBase64String(Run(Encoding.UTF8.GetBytes(text), true) ?? throw new InvalidOperationException("Windows could not encrypt the text."));

    /// <summary>Null when the text is damaged or was encrypted by another account.</summary>
    public static string? Reveal(string protectedText)
    {
        try { return Run(Convert.FromBase64String(protectedText), false) is { } bytes ? Encoding.UTF8.GetString(bytes) : null; }
        catch (FormatException) { return null; }
    }

    private static byte[]? Run(byte[] input, bool protect)
    {
        if (input.Length == 0) return protect ? [] : null;
        fixed (byte* data = input)
        {
            Blob from = new() { Size = (uint)input.Length, Data = data }, to = default;
            var done = protect ? CryptProtectData(&from, null, 0, 0, 0, NoPrompts, &to) : CryptUnprotectData(&from, 0, 0, 0, 0, NoPrompts, &to);
            if (done == 0) return null;
            var output = new ReadOnlySpan<byte>(to.Data, (int)to.Size).ToArray();
            LocalFree((nint)to.Data);
            return output;
        }
    }

    [LibraryImport("crypt32", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int CryptProtectData(Blob* input, string? description, nint entropy, nint reserved, nint prompt, uint flags, Blob* output);
    [LibraryImport("crypt32")]
    private static partial int CryptUnprotectData(Blob* input, nint description, nint entropy, nint reserved, nint prompt, uint flags, Blob* output);
    [LibraryImport("kernel32")]
    private static partial nint LocalFree(nint memory);
}
