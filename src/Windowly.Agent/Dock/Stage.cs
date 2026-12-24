using System.Numerics;
using System.Runtime.InteropServices;
using TerraFX.Interop.DirectX;
using TerraFX.Interop.Windows;
using Windows.Foundation;
using Windows.Graphics.DirectX;
using Windows.UI.Composition;
using Windows.UI.Composition.Desktop;
using Windowly.Agent.Widgets;
using WinRT;
using static TerraFX.Interop.Windows.Windows;

namespace Windowly.Agent.Dock;

/// <summary>
/// Windows' own animation engine, as the dock uses it. Things are told where to go once, and
/// Windows moves them there smoothly without waking this program.
/// </summary>
internal sealed unsafe partial class Stage : IDisposable
{
    private static nint _queue; // one per thread, for as long as the program runs

    private readonly Graphics _graphics = Graphics.Share();
    private readonly CompositionGraphicsDevice _device;

    public Compositor Compositor { get; }

    public Stage()
    {
        if (_queue == 0)
        {
            var options = new QueueOptions { Size = sizeof(QueueOptions), Thread = 2 /* this one */, Apartment = 0 };
            Graphics.Check(CreateDispatcherQueueController(options, out _queue));
        }
        Compositor = new Compositor();
        var interop = Ask(Compositor, new("25297D5C-3AD4-4C9C-B5CF-E36A38512330"));
        nint device;
        var result = (HRESULT)((delegate* unmanaged<nint, nint, nint*, int>)(*(void***)interop)[5])(interop, (nint)_graphics.Device, &device);
        Marshal.Release(interop);
        Graphics.Check(result);
        _device = CompositionGraphicsDevice.FromAbi(device);
        Marshal.Release(device);
    }

    /// <summary>Lets a window show visuals. They fill the whole window and what isn't drawn stays see-through.</summary>
    public DesktopWindowTarget Attach(HWND window, Visual root)
    {
        var interop = Ask(Compositor, new("29E691FA-4567-4DCA-B319-D0F207EB6807"));
        nint made;
        var result = (HRESULT)((delegate* unmanaged<nint, nint, int, nint*, int>)(*(void***)interop)[3])(interop, (nint)window, 0, &made);
        Marshal.Release(interop);
        Graphics.Check(result);
        var target = DesktopWindowTarget.FromAbi(made);
        Marshal.Release(made);
        target.Root = root;
        return target;
    }

    /// <summary>
    /// The wallpaper, heavily blurred, as Windows uses it behind its own windows. Null when Windows
    /// can't, or when the user turned transparency off.
    /// </summary>
    public CompositionBrush? Glass()
    {
        uint on = 1, size = 4;
        fixed (char* key = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", name = "EnableTransparency")
            RegGetValueW(HKEY.HKEY_CURRENT_USER, key, name, RRF.RRF_RT_REG_DWORD, null, &on, &size);
        if (on == 0) return null;
        nint interop, brush;
        var id = new Guid("0D8FB190-F122-5B8D-9FDD-543B0D8EB7F3");
        if (Marshal.QueryInterface(((IWinRTObject)Compositor).NativeObject.ThisPtr, id, out interop) < 0) return null;
        var result = ((delegate* unmanaged<nint, nint*, int>)(*(void***)interop)[6])(interop, &brush);
        Marshal.Release(interop);
        if (result < 0) return null;
        var glass = CompositionBackdropBrush.FromAbi(brush);
        Marshal.Release(brush);
        return glass;
    }

    /// <summary>Draws a picture of so many pixels. Coordinates inside are in units of 1/96 inch.</summary>
    public CompositionSurfaceBrush Draw(int width, int height, float scale, Action<Graphics.Canvas> draw)
    {
        var surface = _device.CreateDrawingSurface(new Windows.Foundation.Size(width, height), DirectXPixelFormat.B8G8R8A8UIntNormalized, DirectXAlphaMode.Premultiplied);
        var interop = Ask(surface, new("FD04E6E3-FE0C-4C3C-AB19-A07601A576EE"));
        try
        {
            using ComPtr<ID2D1DeviceContext> context = default;
            POINT offset;
            Graphics.Check((HRESULT)((delegate* unmanaged<nint, RECT*, Guid*, void**, POINT*, int>)(*(void***)interop)[3])(interop, null, __uuidof<ID2D1DeviceContext>(), (void**)context.GetAddressOf(), &offset));
            var c = context.Get();
            c->SetTextAntialiasMode(D2D1_TEXT_ANTIALIAS_MODE.D2D1_TEXT_ANTIALIAS_MODE_GRAYSCALE);
            var clear = default(DXGI_RGBA);
            c->Clear(&clear);
            var transform = new D2D_MATRIX_3X2_F();
            transform.Anonymous.Anonymous1.m11 = transform.Anonymous.Anonymous1.m22 = scale;
            transform.Anonymous.Anonymous1.dx = offset.x;
            transform.Anonymous.Anonymous1.dy = offset.y;
            c->SetTransform(&transform);
            try { draw(_graphics.On(c)); }
            finally { Graphics.Check((HRESULT)((delegate* unmanaged<nint, int>)(*(void***)interop)[4])(interop)); }
        }
        finally { Marshal.Release(interop); }
        var brush = Compositor.CreateSurfaceBrush(surface);
        brush.Stretch = CompositionStretch.Fill;
        return brush;
    }

    /// <summary>False when the user turned animations off in Windows.</summary>
    public static bool Animates
    {
        get
        {
            BOOL on = true;
            SystemParametersInfoW(SPI.SPI_GETCLIENTAREAANIMATION, 0, &on, 0);
            return on;
        }
    }

    /// <summary>From now on, changes to these properties glide instead of jump.</summary>
    public ImplicitAnimationCollection Glide(int milliseconds, params ReadOnlySpan<string> properties)
    {
        var all = Compositor.CreateImplicitAnimationCollection();
        var soften = Compositor.CreateCubicBezierEasingFunction(new(.2f, .7f), new(.3f, 1));
        foreach (var property in properties)
        {
            KeyFrameAnimation move = property is "Size" ? Compositor.CreateVector2KeyFrameAnimation() : property is "Opacity" ? Compositor.CreateScalarKeyFrameAnimation() : Compositor.CreateVector3KeyFrameAnimation();
            move.InsertExpressionKeyFrame(1, "this.FinalValue", soften);
            move.Duration = TimeSpan.FromMilliseconds(Animates ? milliseconds : 1);
            move.Target = property;
            all[property] = move;
        }
        return all;
    }

    public (float Width, float Height) Measure(string text, float size, int weight) => _graphics.On(null).Measure(text, size, weight);

    public void Dispose()
    {
        _device.Dispose();
        Compositor.Dispose();
        _graphics.Dispose();
    }

    private static nint Ask(object thing, Guid id)
    {
        Graphics.Check(Marshal.QueryInterface(((IWinRTObject)thing).NativeObject.ThisPtr, id, out var result));
        return result;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct QueueOptions { public int Size, Thread, Apartment; }

    [LibraryImport("CoreMessaging")]
    private static partial int CreateDispatcherQueueController(QueueOptions options, out nint controller);
}
