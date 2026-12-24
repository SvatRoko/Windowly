using System.Runtime.InteropServices;

namespace Windowly.Core;

/// <summary>A download that didn't work. The message never contains the address, which can be secret.</summary>
public sealed class WebException(string message, int status = 0) : Exception(message)
{
    /// <summary>The server's answer, such as 404, or 0 when it couldn't be reached.</summary>
    public int Status => status;
}

/// <summary>Downloads over HTTPS with Windows' own web client, which is far lighter than .NET's.</summary>
public static unsafe partial class Web
{
    private const uint AutomaticProxy = 4, Secure = 0x00800000, StatusAsNumber = 19 | 0x20000000, Decompression = 118;

    public static byte[] Get(string address, int maxBytes = 64 << 20)
    {
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps) throw new WebException("Only https addresses can be used.");
        nint session = 0, connection = 0, request = 0;
        try
        {
            session = Check(WinHttpOpen("Windowly", AutomaticProxy, null, null, 0));
            WinHttpSetTimeouts(session, 15_000, 15_000, 20_000, 30_000);
            connection = Check(WinHttpConnect(session, uri.IdnHost, (ushort)uri.Port, 0));
            request = Check(WinHttpOpenRequest(connection, "GET", uri.PathAndQuery, null, null, 0, Secure));
            uint gzip = 1; // not "deflate", which servers write in two ways and Windows reads only one of
            WinHttpSetOption(request, Decompression, &gzip, sizeof(uint));
            Check(WinHttpSendRequest(request, null, 0, 0, 0, 0, 0));
            Check(WinHttpReceiveResponse(request, 0));
            uint status = 0, size = sizeof(uint);
            Check(WinHttpQueryHeaders(request, StatusAsNumber, 0, &status, &size, 0));
            if (status != 200) throw new WebException($"The server answered {status}.", (int)status);

            var result = new MemoryStream();
            var buffer = new byte[64 << 10];
            fixed (byte* b = buffer)
                while (true)
                {
                    uint read;
                    Check(WinHttpReadData(request, b, (uint)buffer.Length, &read));
                    if (read == 0) return result.ToArray();
                    if (result.Length + read > maxBytes) throw new WebException("The answer is too large.");
                    result.Write(buffer, 0, (int)read);
                }
        }
        finally
        {
            if (request != 0) WinHttpCloseHandle(request);
            if (connection != 0) WinHttpCloseHandle(connection);
            if (session != 0) WinHttpCloseHandle(session);
        }
    }

    private static nint Check(nint result) => result != 0 ? result : throw new WebException($"The server could not be reached ({Marshal.GetLastPInvokeError()}).");

    [LibraryImport("winhttp", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    private static partial nint WinHttpOpen(string agent, uint access, string? proxy, string? bypass, uint flags);
    [LibraryImport("winhttp", SetLastError = true)]
    private static partial int WinHttpSetTimeouts(nint handle, int resolve, int connect, int send, int receive);
    [LibraryImport("winhttp", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    private static partial nint WinHttpConnect(nint session, string server, ushort port, uint reserved);
    [LibraryImport("winhttp", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    private static partial nint WinHttpOpenRequest(nint connection, string verb, string path, string? version, string? referrer, nint accept, uint flags);
    [LibraryImport("winhttp", SetLastError = true)]
    private static partial int WinHttpSetOption(nint handle, uint option, void* value, uint size);
    [LibraryImport("winhttp", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    private static partial int WinHttpSendRequest(nint request, string? headers, uint length, nint optional, uint optionalLength, uint total, nint context);
    [LibraryImport("winhttp", SetLastError = true)]
    private static partial int WinHttpReceiveResponse(nint request, nint reserved);
    [LibraryImport("winhttp", SetLastError = true)]
    private static partial int WinHttpQueryHeaders(nint request, uint level, nint name, void* buffer, uint* size, nint index);
    [LibraryImport("winhttp", SetLastError = true)]
    private static partial int WinHttpReadData(nint request, byte* buffer, uint size, uint* read);
    [LibraryImport("winhttp")]
    private static partial int WinHttpCloseHandle(nint handle);
}
