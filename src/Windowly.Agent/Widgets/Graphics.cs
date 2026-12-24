using System.Runtime.CompilerServices;
using TerraFX.Interop.DirectX;
using TerraFX.Interop.Windows;
using Windowly.Core;
using static TerraFX.Interop.DirectX.DirectX;
using static TerraFX.Interop.Windows.Windows;

namespace Windowly.Agent.Widgets;

/// <summary>
/// The drawing devices shared by all widgets. Pictures are drawn once with Direct2D and handed to
/// Windows' compositor, which shows and animates them without waking this program.
/// </summary>
internal sealed unsafe class Graphics : IDisposable
{
    // Segoe UI Variable's ascent and descent, as a share of the font size.
    private const float Ascent = 1.079f, LineHeight = 1.33f;

    private ComPtr<ID2D1Device> _d2d;
    private ComPtr<IDXGIDevice3> _memory;
    private ComPtr<IDWriteFactory> _write;
    private ComPtr<IDCompositionDesktopDevice> _composition;

    public IDCompositionDesktopDevice* Composition => _composition.Get();
    public ID2D1Device* Device => _d2d.Get();

    private static Graphics? _shared;
    private int _users;

    /// <summary>The devices are costly, so widgets and dock use the same. Dispose gives them back.</summary>
    public static Graphics Share()
    {
        _shared ??= new Graphics();
        _shared._users++;
        return _shared;
    }

    /// <summary>After a failure the next user gets new devices.</summary>
    public static void Forget() => _shared = null;

    private Graphics()
    {
        // The software device: widgets redraw rarely, and it avoids loading a full graphics driver.
        using ComPtr<ID3D11Device> d3d = default;
        Check(D3D11CreateDevice(null, D3D_DRIVER_TYPE.D3D_DRIVER_TYPE_WARP, HMODULE.NULL,
            (uint)D3D11_CREATE_DEVICE_FLAG.D3D11_CREATE_DEVICE_BGRA_SUPPORT, null, 0, D3D11.D3D11_SDK_VERSION, d3d.GetAddressOf(), null, null));
        using ComPtr<IDXGIDevice> dxgi = default;
        Check(d3d.As(&dxgi));
        fixed (IDXGIDevice3** p = _memory) Check(d3d.Get()->QueryInterface(__uuidof<IDXGIDevice3>(), (void**)p));
        fixed (ID2D1Device** p = _d2d) Check(D2D1CreateDevice(dxgi.Get(), null, p));
        fixed (IDCompositionDesktopDevice** p = _composition)
            Check(DCompositionCreateDevice2((IUnknown*)_d2d.Get(), __uuidof<IDCompositionDesktopDevice>(), (void**)p));
        fixed (IDWriteFactory** p = _write)
            Check(DWriteCreateFactory(DWRITE_FACTORY_TYPE.DWRITE_FACTORY_TYPE_SHARED, __uuidof<IDWriteFactory>(), (IUnknown**)p));
    }

    public static void Check(HRESULT result, [CallerArgumentExpression(nameof(result))] string call = "")
    {
        if (result.FAILED) throw new InvalidOperationException($"{call} failed: 0x{(int)result:X8}");
    }

    /// <summary>Adds a child in front of its siblings: "not above a sibling" with none named means above them all.</summary>
    public static void AddOnTop(IDCompositionVisual2* parent, IDCompositionVisual2* child) =>
        Check(parent->AddVisual((IDCompositionVisual*)child, false, null));

    public void Commit() => Check(Composition->Commit());

    /// <summary>Draws a picture of the given size. Coordinates inside are in widget units.</summary>
    public void Draw(IDCompositionVisual2* visual, float width, float height, float scale, Action<Canvas> draw)
    {
        uint w = (uint)MathF.Ceiling(width * scale), h = (uint)MathF.Ceiling(height * scale);
        using ComPtr<IDCompositionSurface> surface = default;
        Check(Composition->CreateSurface(w, h, DXGI_FORMAT.DXGI_FORMAT_B8G8R8A8_UNORM, DXGI_ALPHA_MODE.DXGI_ALPHA_MODE_PREMULTIPLIED, surface.GetAddressOf()));
        using ComPtr<ID2D1DeviceContext> context = default;
        POINT offset;
        Check(surface.Get()->BeginDraw(null, __uuidof<ID2D1DeviceContext>(), (void**)context.GetAddressOf(), &offset));
        var c = context.Get();
        c->SetTextAntialiasMode(D2D1_TEXT_ANTIALIAS_MODE.D2D1_TEXT_ANTIALIAS_MODE_GRAYSCALE);
        var transparent = default(DXGI_RGBA);
        c->Clear(&transparent);
        var transform = new D2D_MATRIX_3X2_F();
        transform.Anonymous.Anonymous1.m11 = transform.Anonymous.Anonymous1.m22 = scale;
        transform.Anonymous.Anonymous1.dx = offset.x;
        transform.Anonymous.Anonymous1.dy = offset.y;
        c->SetTransform(&transform);
        try { draw(On(c)); }
        finally { Check(surface.Get()->EndDraw()); }
        Check(visual->SetContent((IUnknown*)surface.Get()));
    }

    public Canvas On(ID2D1DeviceContext* context)
    {
        WasUsed = true;
        return new(context, _write.Get());
    }

    /// <summary>True when something was drawn since the last <see cref="Rest"/> or since this was last set.</summary>
    public static bool WasUsed { get; set; }

    /// <summary>Gives back the memory that is only needed while drawing.</summary>
    public static void Rest()
    {
        if (_shared is not null)
        {
            _shared.Device->ClearResources(0);
            _shared._memory.Get()->Trim();
        }
        GC.Collect(2, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        WasUsed = false;
    }

    public void Dispose()
    {
        if (--_users > 0) return;
        if (_shared == this) _shared = null;
        _composition.Dispose();
        _write.Dispose();
        _d2d.Dispose();
        _memory.Dispose();
    }

    /// <summary>What widgets draw with.</summary>
    public readonly struct Canvas(ID2D1DeviceContext* context, IDWriteFactory* write)
    {
        private readonly ID2D1DeviceContext* _c = context;
        private readonly IDWriteFactory* _write = write;

        private ComPtr<ID2D1SolidColorBrush> Brush(Paint paint)
        {
            var color = Color(paint);
            ComPtr<ID2D1SolidColorBrush> brush = default;
            Check(_c->CreateSolidColorBrush(&color, brush.GetAddressOf()));
            return brush;
        }

        private static DXGI_RGBA Color(Paint p) => new()
        {
            r = p.Color.R / 255f, g = p.Color.G / 255f, b = p.Color.B / 255f, a = (float)p.Opacity,
        };

        /// <summary>The widget's body: a soft two-tone fill with a hairline edge.</summary>
        public void Tile(float width, float height, float radius, WidgetPalette palette)
        {
            // Slightly tilted, like light from the upper left.
            float dx = .1736f, dy = .9848f, half = (width * dx + height * dy) / 2;
            var stops = stackalloc D2D1_GRADIENT_STOP[2];
            stops[0].position = 0;
            stops[1].position = 1;
            var top = Color(palette.Top);
            var bottom = Color(palette.Bottom);
            stops[0].color = top;
            stops[1].color = bottom;
            using ComPtr<ID2D1GradientStopCollection> collection = default;
            Check(((ID2D1RenderTarget*)_c)->CreateGradientStopCollection(stops, 2, D2D1_GAMMA.D2D1_GAMMA_2_2, D2D1_EXTEND_MODE.D2D1_EXTEND_MODE_CLAMP, collection.GetAddressOf()));
            var line = new D2D1_LINEAR_GRADIENT_BRUSH_PROPERTIES
            {
                startPoint = Point(width / 2 - dx * half, height / 2 - dy * half),
                endPoint = Point(width / 2 + dx * half, height / 2 + dy * half),
            };
            using ComPtr<ID2D1LinearGradientBrush> fill = default;
            Check(_c->CreateLinearGradientBrush(&line, null, collection.Get(), fill.GetAddressOf()));
            var body = Rounded(0, 0, width, height, radius);
            _c->FillRoundedRectangle(&body, (ID2D1Brush*)fill.Get());

            Edge(width, height, radius, palette.Edge);
        }

        public void Circle(float x, float y, float radius, Paint paint)
        {
            using var brush = Brush(paint);
            var ellipse = new D2D1_ELLIPSE { point = Point(x, y), radiusX = radius, radiusY = radius };
            _c->FillEllipse(&ellipse, (ID2D1Brush*)brush.Get());
        }

        public void Bar(float x, float y, float width, float height, float radius, Paint paint)
        {
            using var brush = Brush(paint);
            var bar = Rounded(x, y, width, height, radius);
            _c->FillRoundedRectangle(&bar, (ID2D1Brush*)brush.Get());
        }

        /// <summary>Fills a rounded area with a picture, covering it fully and cutting what sticks out.</summary>
        public void Image(Picture picture, float x, float y, float width, float height, float radius)
        {
            using ComPtr<ID2D1Bitmap> bitmap = default;
            var format = new D2D1_BITMAP_PROPERTIES
            {
                pixelFormat = new D2D1_PIXEL_FORMAT { format = DXGI_FORMAT.DXGI_FORMAT_B8G8R8A8_UNORM, alphaMode = D2D1_ALPHA_MODE.D2D1_ALPHA_MODE_PREMULTIPLIED },
                dpiX = 96, dpiY = 96,
            };
            fixed (byte* pixels = picture.Pixels)
                Check(((ID2D1RenderTarget*)_c)->CreateBitmap(new D2D_SIZE_U { width = (uint)picture.Width, height = (uint)picture.Height }, pixels, (uint)picture.Width * 4, &format, bitmap.GetAddressOf()));
            var zoom = MathF.Max(width / picture.Width, height / picture.Height);
            var place = new D2D_MATRIX_3X2_F();
            place.Anonymous.Anonymous1.m11 = place.Anonymous.Anonymous1.m22 = zoom;
            place.Anonymous.Anonymous1.dx = x + (width - picture.Width * zoom) / 2;
            place.Anonymous.Anonymous1.dy = y + (height - picture.Height * zoom) / 2;
            var look = new D2D1_IMAGE_BRUSH_PROPERTIES
            {
                sourceRectangle = new D2D_RECT_F { right = picture.Width, bottom = picture.Height },
                extendModeX = D2D1_EXTEND_MODE.D2D1_EXTEND_MODE_CLAMP, extendModeY = D2D1_EXTEND_MODE.D2D1_EXTEND_MODE_CLAMP,
                interpolationMode = D2D1_INTERPOLATION_MODE.D2D1_INTERPOLATION_MODE_HIGH_QUALITY_CUBIC,
            };
            var opacity = new D2D1_BRUSH_PROPERTIES { opacity = 1, transform = place };
            using ComPtr<ID2D1ImageBrush> brush = default;
            Check(_c->CreateImageBrush((ID2D1Image*)bitmap.Get(), &look, &opacity, brush.GetAddressOf()));
            var area = Rounded(x, y, width, height, radius);
            _c->FillRoundedRectangle(&area, (ID2D1Brush*)brush.Get());
        }

        /// <summary>A shade that grows toward the bottom of a tile, so white text on a photo stays readable.</summary>
        public void Shade(float width, float height, float from, float radius)
        {
            var stops = stackalloc D2D1_GRADIENT_STOP[2];
            stops[0].position = from / height;
            stops[0].color = Color(new(new(10, 14, 20), 0));
            stops[1].position = 1;
            stops[1].color = Color(new(new(10, 14, 20), .72));
            using ComPtr<ID2D1GradientStopCollection> collection = default;
            Check(((ID2D1RenderTarget*)_c)->CreateGradientStopCollection(stops, 2, D2D1_GAMMA.D2D1_GAMMA_2_2, D2D1_EXTEND_MODE.D2D1_EXTEND_MODE_CLAMP, collection.GetAddressOf()));
            var line = new D2D1_LINEAR_GRADIENT_BRUSH_PROPERTIES { startPoint = Point(0, 0), endPoint = Point(0, height) };
            using ComPtr<ID2D1LinearGradientBrush> fill = default;
            Check(_c->CreateLinearGradientBrush(&line, null, collection.Get(), fill.GetAddressOf()));
            var area = Rounded(0, 0, width, height, radius);
            _c->FillRoundedRectangle(&area, (ID2D1Brush*)fill.Get());
        }

        public void Edge(float width, float height, float radius, Paint paint)
        {
            using var brush = Brush(paint);
            var inner = Rounded(.5f, .5f, width - 1, height - 1, radius - .5f);
            _c->DrawRoundedRectangle(&inner, (ID2D1Brush*)brush.Get(), 1, null);
        }

        /// <summary>Draws an icon made of filled shapes on a 24-unit square, with softly rounded corners.</summary>
        public void Icon(ReadOnlySpan<(float X, float Y)[]> shapes, float x, float y, float size, Paint paint)
        {
            // Fill and outline overlap, so a see-through icon is drawn solid and faded as a whole.
            using var brush = Brush(paint with { Opacity = 1 });
            var layer = new D2D1_LAYER_PARAMETERS1
            {
                contentBounds = new D2D_RECT_F { left = x - 2, top = y - 2, right = x + size + 2, bottom = y + size + 2 },
                maskTransform = Identity, opacity = (float)paint.Opacity,
            };
            _c->PushLayer(&layer, null);
            using ComPtr<ID2D1Factory> factory = default;
            ((ID2D1Resource*)_c)->GetFactory(factory.GetAddressOf());
            using ComPtr<ID2D1StrokeStyle> round = default;
            var style = new D2D1_STROKE_STYLE_PROPERTIES { lineJoin = D2D1_LINE_JOIN.D2D1_LINE_JOIN_ROUND, miterLimit = 10 };
            Check(factory.Get()->CreateStrokeStyle(&style, null, 0, round.GetAddressOf()));
            var s = size / 24;
            foreach (var shape in shapes)
            {
                using ComPtr<ID2D1PathGeometry> path = default;
                using ComPtr<ID2D1GeometrySink> sink = default;
                Check(factory.Get()->CreatePathGeometry(path.GetAddressOf()));
                Check(path.Get()->Open(sink.GetAddressOf()));
                sink.Get()->BeginFigure(Point(x + shape[0].X * s, y + shape[0].Y * s), D2D1_FIGURE_BEGIN.D2D1_FIGURE_BEGIN_FILLED);
                foreach (var (px, py) in shape.AsSpan(1)) sink.Get()->AddLine(Point(x + px * s, y + py * s));
                sink.Get()->EndFigure(D2D1_FIGURE_END.D2D1_FIGURE_END_CLOSED);
                Check(sink.Get()->Close());
                _c->FillGeometry((ID2D1Geometry*)path.Get(), (ID2D1Brush*)brush.Get(), null);
                _c->DrawGeometry((ID2D1Geometry*)path.Get(), (ID2D1Brush*)brush.Get(), 1.6f * s, round.Get());
            }
            _c->PopLayer();
        }

        /// <summary>Fills and outlines a path made of M, L, H, A, C and Z, drawn on a 24-unit square unless told otherwise.</summary>
        public void Path(string path, float x, float y, float size, Paint paint, float pen, bool fill = true, float box = 24)
        {
            using var brush = Brush(paint);
            using ComPtr<ID2D1Factory> factory = default;
            ((ID2D1Resource*)_c)->GetFactory(factory.GetAddressOf());
            using ComPtr<ID2D1StrokeStyle> round = default;
            var style = new D2D1_STROKE_STYLE_PROPERTIES
            {
                startCap = D2D1_CAP_STYLE.D2D1_CAP_STYLE_ROUND, endCap = D2D1_CAP_STYLE.D2D1_CAP_STYLE_ROUND,
                lineJoin = D2D1_LINE_JOIN.D2D1_LINE_JOIN_ROUND, miterLimit = 10,
            };
            Check(factory.Get()->CreateStrokeStyle(&style, null, 0, round.GetAddressOf()));
            using ComPtr<ID2D1PathGeometry> geometry = default;
            using ComPtr<ID2D1GeometrySink> sink = default;
            Check(factory.Get()->CreatePathGeometry(geometry.GetAddressOf()));
            Check(geometry.Get()->Open(sink.GetAddressOf()));

            var s = size / box;
            var at = 0;
            var open = false;
            D2D_POINT_2F here = default;
            while (at < path.Length)
            {
                var command = path[at++];
                if (command is 'M' && open) sink.Get()->EndFigure(D2D1_FIGURE_END.D2D1_FIGURE_END_OPEN);
                switch (command)
                {
                    case 'M':
                        here = Next();
                        sink.Get()->BeginFigure(here, D2D1_FIGURE_BEGIN.D2D1_FIGURE_BEGIN_FILLED);
                        open = true;
                        break;
                    case 'L': sink.Get()->AddLine(here = Next()); break;
                    case 'H': sink.Get()->AddLine(here = Point(x + Number() * s, here.y)); break;
                    case 'C':
                        var curve = new D2D1_BEZIER_SEGMENT { point1 = Next(), point2 = Next(), point3 = Next() };
                        sink.Get()->AddBezier(&curve);
                        here = curve.point3;
                        break;
                    case 'A':
                        var arc = new D2D1_ARC_SEGMENT { size = new D2D_SIZE_F { width = Number() * s, height = Number() * s }, rotationAngle = Number() };
                        arc.arcSize = Number() != 0 ? D2D1_ARC_SIZE.D2D1_ARC_SIZE_LARGE : D2D1_ARC_SIZE.D2D1_ARC_SIZE_SMALL;
                        arc.sweepDirection = Number() != 0 ? D2D1_SWEEP_DIRECTION.D2D1_SWEEP_DIRECTION_CLOCKWISE : D2D1_SWEEP_DIRECTION.D2D1_SWEEP_DIRECTION_COUNTER_CLOCKWISE;
                        arc.point = here = Next();
                        sink.Get()->AddArc(&arc);
                        break;
                    case 'Z':
                        sink.Get()->EndFigure(D2D1_FIGURE_END.D2D1_FIGURE_END_CLOSED);
                        open = false;
                        break;
                }
            }
            if (open) sink.Get()->EndFigure(D2D1_FIGURE_END.D2D1_FIGURE_END_OPEN);
            Check(sink.Get()->Close());
            if (fill) _c->FillGeometry((ID2D1Geometry*)geometry.Get(), (ID2D1Brush*)brush.Get(), null);
            _c->DrawGeometry((ID2D1Geometry*)geometry.Get(), (ID2D1Brush*)brush.Get(), pen * s, round.Get());

            D2D_POINT_2F Next() => Point(x + Number() * s, y + Number() * s);

            float Number()
            {
                while (path[at] == ' ') at++;
                var start = at;
                while (at < path.Length && (char.IsAsciiDigit(path[at]) || path[at] is '.' or '-')) at++;
                return float.Parse(path.AsSpan(start, at - start), System.Globalization.CultureInfo.InvariantCulture);
            }
        }

        public void Line(float x1, float y1, float x2, float y2, float width, Paint paint)
        {
            using var brush = Brush(paint);
            _c->DrawLine(Point(x1, y1), Point(x2, y2), (ID2D1Brush*)brush.Get(), width, null);
        }

        /// <summary>Draws one line of text with its line box starting at y. Text wider than maxWidth ends in "…".</summary>
        public void Text(string text, float x, float y, float size, int weight, Paint paint, float lineHeight = 0, float spacing = 0, float maxWidth = 0, bool strike = false)
        {
            using var layout = Layout(text, size, weight, lineHeight == 0 ? size * LineHeight : lineHeight, spacing);
            if (maxWidth > 0)
            {
                using ComPtr<IDWriteInlineObject> dots = default;
                Check(_write->CreateEllipsisTrimmingSign((IDWriteTextFormat*)layout.Get(), dots.GetAddressOf()));
                var trimming = new DWRITE_TRIMMING { granularity = DWRITE_TRIMMING_GRANULARITY.DWRITE_TRIMMING_GRANULARITY_CHARACTER };
                Check(layout.Get()->SetTrimming(&trimming, dots.Get()));
                Check(layout.Get()->SetMaxWidth(maxWidth));
            }
            if (strike) Check(layout.Get()->SetStrikethrough(true, new DWRITE_TEXT_RANGE { length = (uint)text.Length }));
            using var brush = Brush(paint);
            _c->DrawTextLayout(Point(x, y), layout.Get(), (ID2D1Brush*)brush.Get(), D2D1_DRAW_TEXT_OPTIONS.D2D1_DRAW_TEXT_OPTIONS_NONE);
        }

        /// <summary>Centers the visible shape of the text on a point, not its (uneven) type box.</summary>
        public void TextCentered(string text, float x, float y, float size, int weight, Paint paint)
        {
            using var layout = Layout(text, size, weight, size * LineHeight, 0);
            DWRITE_TEXT_METRICS metrics;
            Check(layout.Get()->GetMetrics(&metrics));
            Check(layout.Get()->SetMaxWidth(metrics.widthIncludingTrailingWhitespace));
            Check(layout.Get()->SetMaxHeight(metrics.height));
            DWRITE_OVERHANG_METRICS over;
            Check(layout.Get()->GetOverhangMetrics(&over)); // how far ink reaches past the box, negative inside it
            float left = -over.left, right = metrics.widthIncludingTrailingWhitespace + over.right;
            float top = -over.top, bottom = metrics.height + over.bottom;
            using var brush = Brush(paint);
            _c->DrawTextLayout(Point(x - (left + right) / 2, y - (top + bottom) / 2), layout.Get(), (ID2D1Brush*)brush.Get(), D2D1_DRAW_TEXT_OPTIONS.D2D1_DRAW_TEXT_OPTIONS_NONE);
        }

        /// <summary>
        /// Centers a digit or capital on a point. The height comes from the font rather than the
        /// shape, so a row of numbers shares one baseline.
        /// </summary>
        public void TextMiddle(string text, float x, float y, float size, int weight, Paint paint)
        {
            const float digitHeight = .7f;
            using var layout = Layout(text, size, weight, size * LineHeight, 0);
            DWRITE_TEXT_METRICS metrics;
            Check(layout.Get()->GetMetrics(&metrics));
            Check(layout.Get()->SetMaxWidth(metrics.widthIncludingTrailingWhitespace));
            DWRITE_OVERHANG_METRICS over;
            Check(layout.Get()->GetOverhangMetrics(&over));
            var middle = (metrics.widthIncludingTrailingWhitespace + over.right - over.left) / 2;
            using var brush = Brush(paint);
            _c->DrawTextLayout(Point(x - middle, y + digitHeight * size / 2 - Ascent * size), layout.Get(), (ID2D1Brush*)brush.Get(), D2D1_DRAW_TEXT_OPTIONS.D2D1_DRAW_TEXT_OPTIONS_NONE);
        }

        /// <summary>Like Text, with the visible end of the last letter at x.</summary>
        public void TextRight(string text, float x, float y, float size, int weight, Paint paint, float lineHeight = 0)
        {
            using var layout = Layout(text, size, weight, lineHeight == 0 ? size * LineHeight : lineHeight, 0);
            DWRITE_TEXT_METRICS metrics;
            Check(layout.Get()->GetMetrics(&metrics));
            Check(layout.Get()->SetMaxWidth(metrics.widthIncludingTrailingWhitespace));
            DWRITE_OVERHANG_METRICS over;
            Check(layout.Get()->GetOverhangMetrics(&over));
            using var brush = Brush(paint);
            _c->DrawTextLayout(Point(x - metrics.widthIncludingTrailingWhitespace - over.right, y), layout.Get(), (ID2D1Brush*)brush.Get(), D2D1_DRAW_TEXT_OPTIONS.D2D1_DRAW_TEXT_OPTIONS_NONE);
        }

        /// <summary>Draws wrapped text. What doesn't fit in the lines given is cut with "…".</summary>
        public void Paragraph(string text, float x, float y, float size, int weight, Paint paint, float lineHeight, float width, int maxLines)
        {
            const int most = 64;
            text = text.Length > 4000 ? text[..4000] : text;
            var lines = stackalloc DWRITE_LINE_METRICS[most];
            while (text.Length > 0 && maxLines > 0)
            {
                using var layout = Layout(text, size, weight, lineHeight, 0);
                Check(layout.Get()->SetWordWrapping(DWRITE_WORD_WRAPPING.DWRITE_WORD_WRAPPING_EMERGENCY_BREAK));
                Check(layout.Get()->SetMaxWidth(width));
                uint count;
                layout.Get()->GetLineMetrics(lines, most, &count); // fails when there are more, but still counts them
                if (count > most)
                {
                    text = text[..(text.Length / 2)];
                    continue;
                }
                if (count <= maxLines)
                {
                    using var brush = Brush(paint);
                    _c->DrawTextLayout(Point(x, y), layout.Get(), (ID2D1Brush*)brush.Get(), D2D1_DRAW_TEXT_OPTIONS.D2D1_DRAW_TEXT_OPTIONS_NONE);
                    return;
                }
                // Keep the lines that fit, then give up a little at a time until the dots fit as well.
                uint keep = 0;
                for (var i = 0; i < maxLines; i++) keep += lines[i].length;
                var shorter = text[..Math.Min((int)keep, text.Length)].TrimEnd('…', '.', ',', ' ', '\n', '\r');
                if (shorter.Length + 1 >= text.Length) shorter = shorter[..Math.Max(0, text.Length - 2)].TrimEnd(); // always make progress
                text = shorter + "…";
                if (shorter.Length == 0) return;
            }
        }

        public void Ring(float x, float y, float radius, float width, Paint paint)
        {
            using var brush = Brush(paint);
            var ellipse = new D2D1_ELLIPSE { point = Point(x, y), radiusX = radius, radiusY = radius };
            _c->DrawEllipse(&ellipse, (ID2D1Brush*)brush.Get(), width, null);
        }

        /// <summary>A line through several points with round ends and corners.</summary>
        public void Stroke(ReadOnlySpan<(float X, float Y)> points, float width, Paint paint)
        {
            for (var i = 1; i < points.Length; i++) Line(points[i - 1].X, points[i - 1].Y, points[i].X, points[i].Y, width, paint);
            foreach (var (x, y) in points) Circle(x, y, width / 2, paint);
        }

        public (float Width, float Height) Measure(string text, float size, int weight)
        {
            using var layout = Layout(text, size, weight, size * LineHeight, 0);
            DWRITE_TEXT_METRICS metrics;
            Check(layout.Get()->GetMetrics(&metrics));
            return (metrics.widthIncludingTrailingWhitespace, metrics.height);
        }

        private ComPtr<IDWriteTextLayout> Layout(string text, float size, int weight, float lineHeight, float spacing)
        {
            using ComPtr<IDWriteTextFormat> format = default;
            fixed (char* family = "Segoe UI Variable Display", locale = "en-us", t = text)
            {
                Check(_write->CreateTextFormat(family, null, (DWRITE_FONT_WEIGHT)weight, DWRITE_FONT_STYLE.DWRITE_FONT_STYLE_NORMAL,
                    DWRITE_FONT_STRETCH.DWRITE_FONT_STRETCH_NORMAL, size, locale, format.GetAddressOf()));
                Check(format.Get()->SetWordWrapping(DWRITE_WORD_WRAPPING.DWRITE_WORD_WRAPPING_NO_WRAP));
                Check(format.Get()->SetLineSpacing(DWRITE_LINE_SPACING_METHOD.DWRITE_LINE_SPACING_METHOD_UNIFORM, lineHeight, (lineHeight - LineHeight * size) / 2 + Ascent * size));
                ComPtr<IDWriteTextLayout> layout = default;
                Check(_write->CreateTextLayout(t, (uint)text.Length, format.Get(), 1000, 1000, layout.GetAddressOf()));
                if (spacing != 0)
                {
                    using ComPtr<IDWriteTextLayout1> one = default;
                    if (layout.As(&one).SUCCEEDED)
                        one.Get()->SetCharacterSpacing(0, spacing, 0, new DWRITE_TEXT_RANGE { startPosition = 0, length = (uint)text.Length });
                }
                return layout;
            }
        }

        private static D2D_MATRIX_3X2_F Identity
        {
            get
            {
                var m = new D2D_MATRIX_3X2_F();
                m.Anonymous.Anonymous1.m11 = m.Anonymous.Anonymous1.m22 = 1;
                return m;
            }
        }

        private static D2D_POINT_2F Point(float x, float y) => new() { x = x, y = y };

        private static D2D1_ROUNDED_RECT Rounded(float x, float y, float w, float h, float r) => new()
        {
            rect = new D2D_RECT_F { left = x, top = y, right = x + w, bottom = y + h }, radiusX = r, radiusY = r,
        };
    }
}
