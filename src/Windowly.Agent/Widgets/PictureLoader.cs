using TerraFX.Interop.Windows;
using Windowly.Core;
using static TerraFX.Interop.Windows.Windows;

namespace Windowly.Agent.Widgets;

/// <summary>Reads pictures with Windows' own decoders. Safe to call from any thread.</summary>
internal static unsafe class PictureLoader
{
    /// <summary>Loads a file already cut and scaled to the exact pixels a widget needs.</summary>
    public static (Picture Picture, DateTime? Taken) FromFile(string path, int width, int height)
    {
        using var factory = Factory();
        using ComPtr<IWICBitmapDecoder> decoder = default;
        fixed (char* name = path)
            Graphics.Check(factory.Get()->CreateDecoderFromFilename(name, null, 0x80000000 /* read */, WICDecodeOptions.WICDecodeMetadataCacheOnDemand, decoder.GetAddressOf()));
        using ComPtr<IWICBitmapFrameDecode> frame = default;
        Graphics.Check(decoder.Get()->GetFrame(0, frame.GetAddressOf()));

        // These formats are already turned upright by their decoders.
        var upright = Path.GetExtension(path).ToLowerInvariant() is ".heic" or ".heif" or ".avif";
        var (orientation, taken) = Metadata(frame.Get());
        return (Read(factory.Get(), frame.Get(), upright ? 1 : orientation, width, height), taken);
    }

    /// <summary>Loads a picture from memory, no larger than the given size, without cutting it.</summary>
    public static Picture FromBytes(byte[] bytes, int max)
    {
        using var factory = Factory();
        using ComPtr<IWICStream> stream = default;
        Graphics.Check(factory.Get()->CreateStream(stream.GetAddressOf()));
        fixed (byte* data = bytes)
        {
            Graphics.Check(stream.Get()->InitializeFromMemory(data, (uint)bytes.Length));
            using ComPtr<IWICBitmapDecoder> decoder = default;
            Graphics.Check(factory.Get()->CreateDecoderFromStream((IStream*)stream.Get(), null, WICDecodeOptions.WICDecodeMetadataCacheOnDemand, decoder.GetAddressOf()));
            using ComPtr<IWICBitmapFrameDecode> frame = default;
            Graphics.Check(decoder.Get()->GetFrame(0, frame.GetAddressOf()));
            uint w, h;
            Graphics.Check(frame.Get()->GetSize(&w, &h));
            var scale = Math.Min(1, max / (double)Math.Max(w, h));
            return Read(factory.Get(), frame.Get(), 1, Math.Max(1, (int)Math.Round(w * scale)), Math.Max(1, (int)Math.Round(h * scale)));
        }
    }

    private static ComPtr<IWICImagingFactory> Factory()
    {
        ComPtr<IWICImagingFactory> factory = default;
        var id = CLSID.CLSID_WICImagingFactory;
        Graphics.Check(CoCreateInstance(&id, null, (uint)CLSCTX.CLSCTX_INPROC_SERVER, __uuidof<IWICImagingFactory>(), (void**)factory.GetAddressOf()));
        return factory;
    }

    private static Picture Read(IWICImagingFactory* factory, IWICBitmapFrameDecode* frame, int orientation, int width, int height)
    {
        uint fw, fh;
        Graphics.Check(frame->GetSize(&fw, &fh));
        var sideways = orientation >= 5;
        var crop = PhotoRotation.Crop(sideways ? fh : fw, sideways ? fw : fh, width, height);
        var scale = width / crop.Width;
        // Rounding up by a hair guarantees the cut below never reaches outside.
        uint sw = (uint)Math.Ceiling(fw * scale - .001), sh = (uint)Math.Ceiling(fh * scale - .001);

        // Scaling first lets the JPEG decoder skip most of the work on large photos.
        using ComPtr<IWICBitmapScaler> scaler = default;
        Graphics.Check(factory->CreateBitmapScaler(scaler.GetAddressOf()));
        Graphics.Check(scaler.Get()->Initialize((IWICBitmapSource*)frame, sw, sh, WICBitmapInterpolationMode.WICBitmapInterpolationModeFant));
        using ComPtr<IWICFormatConverter> converter = default;
        Graphics.Check(factory->CreateFormatConverter(converter.GetAddressOf()));
        var format = GUID.GUID_WICPixelFormat32bppPBGRA;
        Graphics.Check(converter.Get()->Initialize((IWICBitmapSource*)scaler.Get(), &format, WICBitmapDitherType.WICBitmapDitherTypeNone, null, 0, WICBitmapPaletteType.WICBitmapPaletteTypeCustom));
        using ComPtr<IWICBitmap> whole = default; // turning reads out of order, which is slow without a copy
        Graphics.Check(factory->CreateBitmapFromSource((IWICBitmapSource*)converter.Get(), WICBitmapCreateCacheOption.WICBitmapCacheOnLoad, whole.GetAddressOf()));
        using ComPtr<IWICBitmapFlipRotator> turned = default;
        Graphics.Check(factory->CreateBitmapFlipRotator(turned.GetAddressOf()));
        Graphics.Check(turned.Get()->Initialize((IWICBitmapSource*)whole.Get(), orientation switch
        {
            2 => WICBitmapTransformOptions.WICBitmapTransformFlipHorizontal,
            3 => WICBitmapTransformOptions.WICBitmapTransformRotate180,
            4 => WICBitmapTransformOptions.WICBitmapTransformFlipVertical,
            5 => WICBitmapTransformOptions.WICBitmapTransformRotate270 | WICBitmapTransformOptions.WICBitmapTransformFlipHorizontal,
            6 => WICBitmapTransformOptions.WICBitmapTransformRotate90,
            7 => WICBitmapTransformOptions.WICBitmapTransformRotate90 | WICBitmapTransformOptions.WICBitmapTransformFlipHorizontal,
            8 => WICBitmapTransformOptions.WICBitmapTransformRotate270,
            _ => WICBitmapTransformOptions.WICBitmapTransformRotate0,
        }));
        uint tw, th;
        Graphics.Check(turned.Get()->GetSize(&tw, &th));
        var area = new WICRect
        {
            X = Math.Clamp((int)Math.Round(crop.X * scale), 0, (int)tw - width),
            Y = Math.Clamp((int)Math.Round(crop.Y * scale), 0, (int)th - height),
            Width = width, Height = height,
        };
        var pixels = new byte[width * height * 4];
        fixed (byte* p = pixels) Graphics.Check(turned.Get()->CopyPixels(&area, (uint)width * 4, (uint)pixels.Length, p));
        return new(width, height, pixels);
    }

    private static (int Orientation, DateTime? Taken) Metadata(IWICBitmapFrameDecode* frame)
    {
        using ComPtr<IWICMetadataQueryReader> reader = default;
        if (frame->GetMetadataQueryReader(reader.GetAddressOf()).FAILED) return (1, null); // PNG and others may have none
        var orientation = 1;
        DateTime? taken = null;
        PROPVARIANT value = default;
        fixed (char* name = "System.Photo.Orientation")
            if (reader.Get()->GetMetadataByName(name, &value).SUCCEEDED && value.vt == (ushort)VARENUM.VT_UI2) orientation = value.uiVal;
        PropVariantClear(&value);
        fixed (char* name = "System.Photo.DateTaken")
            if (reader.Get()->GetMetadataByName(name, &value).SUCCEEDED && value.vt == (ushort)VARENUM.VT_FILETIME)
            {
                var ticks = (long)value.filetime.dwHighDateTime << 32 | value.filetime.dwLowDateTime;
                if (ticks > 0) taken = DateTime.FromFileTime(ticks);
            }
        PropVariantClear(&value);
        return (orientation is >= 1 and <= 8 ? orientation : 1, taken);
    }
}
