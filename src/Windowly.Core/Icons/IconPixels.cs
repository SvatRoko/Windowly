using System.Buffers.Binary;
using System.IO.Compression;

namespace Windowly.Core.Icons;

/// <summary>A small picture to calculate with: red, green, blue (0 to 255) and alpha (0 to 1) per pixel, colors not premultiplied.</summary>
public sealed class IconPixels(int width, int height)
{
    public int Width => width;
    public int Height => height;
    public float[] Data { get; } = new float[width * height * 4];

    public Span<float> this[int x, int y] => Data.AsSpan((y * width + x) * 4, 4);

    /// <summary>From Windows' premultiplied blue, green, red, alpha bytes.</summary>
    public static IconPixels FromWindows(int width, int height, ReadOnlySpan<byte> bgra)
    {
        var p = new IconPixels(width, height);
        var opaque = true; // old icons leave alpha empty
        for (var i = 3; i < bgra.Length && opaque; i += 4) opaque = bgra[i] == 0;
        for (var i = 0; i < p.Data.Length; i += 4)
        {
            var a = opaque ? 1 : bgra[i + 3] / 255f;
            if (a == 0) continue;
            for (var c = 0; c < 3; c++) p.Data[i + c] = Math.Min(255, bgra[i + 2 - c] / a);
            p.Data[i + 3] = a;
        }
        return p;
    }

    /// <summary>To blue, green, red, alpha bytes, not premultiplied, as icon files hold them.</summary>
    public byte[] ToBgra()
    {
        var bytes = new byte[Data.Length];
        for (var i = 0; i < Data.Length; i += 4)
        {
            for (var c = 0; c < 3; c++) bytes[i + 2 - c] = Byte(Data[i + c]);
            bytes[i + 3] = Byte(Data[i + 3] * 255);
        }
        return bytes;
    }

    private static byte Byte(float v) => (byte)Math.Clamp(MathF.Round(v), 0, 255);

    public IconPixels Crop(int x, int y, int w, int h)
    {
        var o = new IconPixels(w, h);
        for (var row = Math.Max(0, -y); row < h && y + row < height; row++)
            for (var column = Math.Max(0, -x); column < w && x + column < width; column++)
                this[x + column, y + row].CopyTo(o[column, row]);
        return o;
    }

    /// <summary>The part that isn't see-through, or null when all of it is.</summary>
    public IconPixels? Trimmed(float threshold = .1f, int inset = 0)
    {
        int x0 = width, y0 = height, x1 = -1, y1 = -1;
        for (var y = inset; y < height - inset; y++)
            for (var x = inset; x < width - inset; x++)
                if (Data[(y * width + x) * 4 + 3] > threshold)
                    (x0, y0, x1, y1) = (Math.Min(x0, x), Math.Min(y0, y), Math.Max(x1, x), Math.Max(y1, y));
        return x1 < 0 ? null : Crop(x0, y0, x1 - x0 + 1, y1 - y0 + 1);
    }

    /// <summary>Resizes with a Lanczos filter, which keeps small icons crisp.</summary>
    public IconPixels Resized(int w, int h)
    {
        if (w == width && h == height) return this;
        var wide = new float[w * height * 4];
        var weights = Weights(width, w);
        for (var y = 0; y < height; y++)
            for (var x = 0; x < w; x++)
            {
                float r = 0, g = 0, b = 0, a = 0;
                var (first, k) = weights[x];
                for (var j = 0; j < k.Length; j++)
                {
                    var i = (y * width + first + j) * 4;
                    var f = k[j] * Data[i + 3]; // see-through pixels must not add their color
                    r += Data[i] * f; g += Data[i + 1] * f; b += Data[i + 2] * f; a += f;
                }
                var o = (y * w + x) * 4;
                (wide[o], wide[o + 1], wide[o + 2], wide[o + 3]) = (r, g, b, a);
            }
        var result = new IconPixels(w, h);
        weights = Weights(height, h);
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
            {
                float r = 0, g = 0, b = 0, a = 0;
                var (first, k) = weights[y];
                for (var j = 0; j < k.Length; j++)
                {
                    var i = ((first + j) * w + x) * 4;
                    r += wide[i] * k[j]; g += wide[i + 1] * k[j]; b += wide[i + 2] * k[j]; a += wide[i + 3] * k[j];
                }
                if (a <= .002f) continue;
                var o = result[x, y];
                (o[0], o[1], o[2], o[3]) = (Math.Clamp(r / a, 0, 255), Math.Clamp(g / a, 0, 255), Math.Clamp(b / a, 0, 255), Math.Min(1, a));
            }
        return result;
    }

    private static (int First, float[] Weights)[] Weights(int from, int to)
    {
        double scale = (double)from / to, reach = 3 * Math.Max(1, scale), filter = Math.Max(1, scale);
        var all = new (int, float[])[to];
        for (var i = 0; i < to; i++)
        {
            var center = (i + .5) * scale;
            int first = Math.Max(0, (int)Math.Ceiling(center - reach - .5)), last = Math.Min(from - 1, (int)Math.Floor(center + reach - .5));
            var k = new double[last - first + 1];
            for (var j = 0; j < k.Length; j++)
            {
                var x = (first + j + .5 - center) / filter;
                k[j] = Math.Abs(x) < 1e-9 ? 1 : Math.Abs(x) >= 3 ? 0 : 3 * Math.Sin(Math.PI * x) * Math.Sin(Math.PI * x / 3) / (Math.PI * Math.PI * x * x);
            }
            var sum = k.Sum();
            all[i] = (first, Array.ConvertAll(k, v => (float)(v / sum)));
        }
        return all;
    }
}

/// <summary>Writes Windows icon files with every size Windows asks for.</summary>
public static class IconFile
{
    public static readonly int[] Sizes = [256, 96, 64, 48, 40, 32, 24, 20, 16];

    public static byte[] Write(IconPixels icon)
    {
        var images = Sizes.Select(size => Png(icon.Resized(size, size))).ToArray();
        var file = new MemoryStream();
        Span<byte> head = stackalloc byte[16];
        head.Clear();
        head[2] = 1; // an icon, not a cursor
        head[4] = (byte)Sizes.Length;
        file.Write(head[..6]);
        var offset = 6 + 16 * Sizes.Length;
        for (var i = 0; i < Sizes.Length; i++)
        {
            head.Clear();
            head[0] = head[1] = (byte)Sizes[i]; // 256 is written as 0
            head[4] = 1;
            head[6] = 32;
            BinaryPrimitives.WriteInt32LittleEndian(head[8..], images[i].Length);
            BinaryPrimitives.WriteInt32LittleEndian(head[12..], offset);
            file.Write(head);
            offset += images[i].Length;
        }
        foreach (var image in images) file.Write(image);
        return file.ToArray();
    }

    public static byte[] Png(IconPixels p)
    {
        var bgra = p.ToBgra();
        var rows = new MemoryStream();
        using (var zip = new ZLibStream(rows, CompressionLevel.Optimal, leaveOpen: true))
        {
            var row = new byte[1 + p.Width * 4];
            var above = new byte[p.Width * 4];
            var line = new byte[p.Width * 4];
            for (var y = 0; y < p.Height; y++)
            {
                for (var x = 0; x < p.Width; x++)
                {
                    var i = (y * p.Width + x) * 4;
                    (line[x * 4], line[x * 4 + 1], line[x * 4 + 2], line[x * 4 + 3]) = (bgra[i + 2], bgra[i + 1], bgra[i], bgra[i + 3]);
                }
                row[0] = 2; // store the difference to the row above, which suits gradients
                for (var i = 0; i < line.Length; i++) row[i + 1] = (byte)(line[i] - above[i]);
                zip.Write(row);
                (above, line) = (line, above);
            }
        }
        var file = new MemoryStream();
        file.Write([0x89, (byte)'P', (byte)'N', (byte)'G', 13, 10, 26, 10]);
        Span<byte> size = stackalloc byte[13];
        BinaryPrimitives.WriteInt32BigEndian(size, p.Width);
        BinaryPrimitives.WriteInt32BigEndian(size[4..], p.Height);
        (size[8], size[9], size[10], size[11], size[12]) = (8, 6, 0, 0, 0);
        Chunk(file, "IHDR"u8, size);
        Chunk(file, "IDAT"u8, rows.ToArray());
        Chunk(file, "IEND"u8, []);
        return file.ToArray();
    }

    private static void Chunk(MemoryStream file, ReadOnlySpan<byte> name, ReadOnlySpan<byte> data)
    {
        Span<byte> number = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(number, data.Length);
        file.Write(number);
        file.Write(name);
        file.Write(data);
        var crc = Crc(Crc(uint.MaxValue, name), data) ^ uint.MaxValue;
        BinaryPrimitives.WriteUInt32BigEndian(number, crc);
        file.Write(number);
    }

    private static uint Crc(uint crc, ReadOnlySpan<byte> data)
    {
        foreach (var b in data)
        {
            crc ^= b;
            for (var i = 0; i < 8; i++) crc = (crc & 1) != 0 ? crc >> 1 ^ 0xEDB88320 : crc >> 1;
        }
        return crc;
    }
}
