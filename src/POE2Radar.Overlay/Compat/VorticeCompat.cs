#if LINUX
// A tiny Skia-backed stand-in for the slice of Vortice.Direct2D1 / DirectWrite the renderer uses, so
// OverlayRenderer / TerrainBitmap / FogBitmap compile unchanged on Linux. Namespaces and member names mirror
// Vortice on purpose; this is NOT a general D2D implementation. Semantics follow Direct2D where the renderer
// depends on them (Rect = x,y,width,height; row-vector Matrix3x2; premultiplied BGRA bitmaps; centered strokes).
#pragma warning disable CS8981 // lowercase-ish type names mirror Vortice
using System.Numerics;
using SkiaSharp;

namespace Vortice
{
    public readonly record struct RawRectF(float Left, float Top, float Right, float Bottom);
    public readonly record struct RawRect(int Left, int Top, int Right, int Bottom);
}

namespace Vortice.Mathematics
{
    public readonly record struct Color4(float R, float G, float B, float A);
    public readonly record struct SizeI(int Width, int Height);

    /// <summary>x, y, WIDTH, HEIGHT (same as Vortice.Mathematics.Rect — not left/top/right/bottom).</summary>
    public readonly record struct Rect(float X, float Y, float Width, float Height)
    {
        public float Left => X;
        public float Top => Y;
        public float Right => X + Width;
        public float Bottom => Y + Height;
        public static implicit operator RawRectF(Rect r) => new(r.X, r.Y, r.X + r.Width, r.Y + r.Height);
    }
}

namespace Vortice.DXGI { public enum Format { Unknown = 0, B8G8R8A8_UNorm = 87 } }

namespace Vortice.DCommon
{
    public enum AlphaMode { Unknown, Premultiplied, Straight, Ignore }
    public readonly record struct PixelFormat(Vortice.DXGI.Format Format, AlphaMode AlphaMode);
}

namespace Vortice.DirectWrite
{
    public enum FontWeight { Normal = 400, SemiBold = 600, Bold = 700 }
    public enum FontStyle { Normal, Oblique, Italic }
    public enum FontStretch { Normal = 5 }
    public enum TextAlignment { Leading, Trailing, Center }
    public enum ParagraphAlignment { Near, Far, Center }

    public sealed class IDWriteTextFormat : IDisposable
    {
        public SKFont Font { get; }
        /// <summary>Baseline offset from the top of the layout box, as a fraction of the font size.</summary>
        public float Ascent { get; }
        public TextAlignment TextAlignment { get; set; }
        public ParagraphAlignment ParagraphAlignment { get; set; }
        internal IDWriteTextFormat(SKFont f) { Font = f; Ascent = -f.Metrics.Ascent; }
        public void Dispose() => Font.Dispose();
    }

    public sealed class IDWriteFactory : IDisposable
    {
        private static readonly string[] Preferred =
            ["Consolas", "DejaVu Sans Mono", "JetBrains Mono", "JetBrainsMono Nerd Font Mono", "Noto Sans Mono", "Liberation Mono"];

        public IDWriteTextFormat CreateTextFormat(string family, object? collection, FontWeight w, FontStyle st, FontStretch sr, float size, string locale)
        {
            // Pick the first installed monospace; then rescale so the glyph advance matches Consolas' 0.55 em, which
            // the renderer's hard-coded panel/column widths were tuned against.
            SKTypeface? tf = null;
            foreach (var name in new[] { family }.Concat(Preferred))
            {
                var t = SKTypeface.FromFamilyName(name, (SKFontStyleWeight)(int)w, SKFontStyleWidth.Normal, SKFontStyleSlant.Upright);
                if (t != null && t.FamilyName.Equals(name, StringComparison.OrdinalIgnoreCase)) { tf = t; break; }
                t?.Dispose();
            }
            tf ??= SKTypeface.FromFamilyName("monospace") ?? SKTypeface.Default;
            using var probe = new SKFont(tf, size);
            var adv = probe.MeasureText("M");
            var fit = adv > 0 ? size * (0.55f * size) / adv : size;
            var font = new SKFont(tf, fit) { Edging = SKFontEdging.Antialias, Subpixel = true };
            return new IDWriteTextFormat(font);
        }
        public void Dispose() { }
    }
}

namespace Vortice.Direct2D1
{
    using Vortice.DCommon;
    using Vortice.DirectWrite;
    using Vortice.Mathematics;

    public enum BitmapInterpolationMode { NearestNeighbor, Linear }
    [Flags] public enum DrawTextOptions { None = 0, NoSnap = 1, Clip = 2 }
    public enum TextAntialiasMode { Default, Cleartype, Grayscale, Aliased }
    public enum FigureBegin { Filled, Hollow }
    public enum FigureEnd { Open, Closed }

    public readonly record struct Ellipse(Vector2 Point, float RadiusX, float RadiusY);
    public struct BezierSegment { public Vector2 Point1, Point2, Point3; }
    public struct QuadraticBezierSegment { public Vector2 Point1, Point2; }
    public readonly record struct BitmapProperties(PixelFormat PixelFormat);

    public sealed class ID2D1SolidColorBrush : IDisposable
    {
        public Color4 Color { get; set; }
        internal ID2D1SolidColorBrush(Color4 c) { Color = c; }
        internal SKColor Sk => new((byte)Math.Clamp((int)MathF.Round(Color.R * 255f), 0, 255), (byte)Math.Clamp((int)MathF.Round(Color.G * 255f), 0, 255),
                                   (byte)Math.Clamp((int)MathF.Round(Color.B * 255f), 0, 255), (byte)Math.Clamp((int)MathF.Round(Color.A * 255f), 0, 255));
        public void Dispose() { }
    }

    public sealed class ID2D1Bitmap : IDisposable
    {
        internal SKImage Image { get; }
        internal ID2D1Bitmap(SKImage i) { Image = i; }
        public void Dispose() => Image.Dispose();
    }

    public sealed class ID2D1GeometrySink : IDisposable
    {
        private readonly SKPath _path;
        internal ID2D1GeometrySink(SKPath p) { _path = p; }
        public void BeginFigure(Vector2 start, FigureBegin b) { _path.MoveTo(start.X, start.Y); }
        public void AddLine(Vector2 p) => _path.LineTo(p.X, p.Y);
        public void AddBezier(BezierSegment s) => _path.CubicTo(s.Point1.X, s.Point1.Y, s.Point2.X, s.Point2.Y, s.Point3.X, s.Point3.Y);
        public void AddQuadraticBezier(QuadraticBezierSegment s) => _path.QuadTo(s.Point1.X, s.Point1.Y, s.Point2.X, s.Point2.Y);
        public void EndFigure(FigureEnd e) { if (e == FigureEnd.Closed) _path.Close(); }
        public void Close() { }
        public void Dispose() { }
    }

    public sealed class ID2D1PathGeometry : IDisposable
    {
        internal SKPath Path { get; } = new() { FillType = SKPathFillType.EvenOdd };
        public ID2D1GeometrySink Open() => new(Path);
        public void Dispose() => Path.Dispose();
    }

    public sealed class ID2D1Factory : IDisposable
    {
        public ID2D1PathGeometry CreatePathGeometry() => new();
        public void Dispose() { }
    }

    /// <summary>Skia canvas dressed as an ID2D1RenderTarget. One instance per overlay surface.</summary>
    public sealed class ID2D1RenderTarget : IDisposable
    {
        private SKCanvas _canvas;
        private Matrix3x2 _xf = Matrix3x2.Identity;
        private readonly SKPaint _paint = new() { IsAntialias = true };
        public ID2D1Factory Factory { get; } = new();
        public TextAntialiasMode TextAntialiasMode { get; set; }

        internal ID2D1RenderTarget(SKCanvas c) { _canvas = c; }
        internal void Rebind(SKCanvas c) { _canvas = c; Transform = Matrix3x2.Identity; }

        public Matrix3x2 Transform
        {
            get => _xf;
            set
            {
                _xf = value;
                _canvas.SetMatrix(new SKMatrix
                {
                    ScaleX = value.M11, SkewY = value.M12, SkewX = value.M21, ScaleY = value.M22,
                    TransX = value.M31, TransY = value.M32, Persp0 = 0, Persp1 = 0, Persp2 = 1,
                });
            }
        }

        public void BeginDraw() { _canvas.ResetMatrix(); _xf = Matrix3x2.Identity; }
        public void EndDraw() { }
        public void Clear(Color4 c) => _canvas.Clear(new ID2D1SolidColorBrush(c).Sk);

        public ID2D1SolidColorBrush CreateSolidColorBrush(Color4 c) => new(c);

        public ID2D1Bitmap CreateBitmap(SizeI size, nint data, uint pitch, BitmapProperties props)
        {
            var info = new SKImageInfo(size.Width, size.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
            return new ID2D1Bitmap(SKImage.FromPixelCopy(info, data, (int)pitch));
        }

        private SKPaint Fill(ID2D1SolidColorBrush b) { _paint.Style = SKPaintStyle.Fill; _paint.Color = b.Sk; _paint.StrokeWidth = 0; return _paint; }
        private SKPaint Stroke(ID2D1SolidColorBrush b, float w) { _paint.Style = SKPaintStyle.Stroke; _paint.Color = b.Sk; _paint.StrokeWidth = w; return _paint; }
        private static SKRect R(RawRectF r) => new(r.Left, r.Top, r.Right, r.Bottom);

        public void FillRectangle(RawRectF r, ID2D1SolidColorBrush b) => _canvas.DrawRect(R(r), Fill(b));
        public void DrawRectangle(RawRectF r, ID2D1SolidColorBrush b, float w = 1f) => _canvas.DrawRect(R(r), Stroke(b, w));
        public void DrawLine(Vector2 a, Vector2 c, ID2D1SolidColorBrush b, float w = 1f) => _canvas.DrawLine(a.X, a.Y, c.X, c.Y, Stroke(b, w));
        public void DrawEllipse(Ellipse e, ID2D1SolidColorBrush b, float w = 1f) => _canvas.DrawOval(e.Point.X, e.Point.Y, e.RadiusX, e.RadiusY, Stroke(b, w));
        public void FillEllipse(Ellipse e, ID2D1SolidColorBrush b) => _canvas.DrawOval(e.Point.X, e.Point.Y, e.RadiusX, e.RadiusY, Fill(b));
        public void FillGeometry(ID2D1PathGeometry g, ID2D1SolidColorBrush b) => _canvas.DrawPath(g.Path, Fill(b));
        public void DrawGeometry(ID2D1PathGeometry g, ID2D1SolidColorBrush b, float w = 1f) => _canvas.DrawPath(g.Path, Stroke(b, w));

        public void DrawText(string text, IDWriteTextFormat tf, Rect layout, ID2D1SolidColorBrush b, DrawTextOptions opt = DrawTextOptions.None)
            => DrawTextImpl(text, tf, layout, b, opt);
        public void DrawText(string text, IDWriteTextFormat tf, RawRectF layout, ID2D1SolidColorBrush b, DrawTextOptions opt = DrawTextOptions.None)
            => DrawTextImpl(text, tf, new Rect(layout.Left, layout.Top, layout.Right - layout.Left, layout.Bottom - layout.Top), b, opt);

        private void DrawTextImpl(string text, IDWriteTextFormat tf, Rect layout, ID2D1SolidColorBrush b, DrawTextOptions opt)
        {
            if (string.IsNullOrEmpty(text)) return;
            var clip = (opt & DrawTextOptions.Clip) != 0;
            if (clip) { _canvas.Save(); _canvas.ClipRect(new SKRect(layout.Left, layout.Top, layout.Right, layout.Bottom)); }
            _paint.Style = SKPaintStyle.Fill; _paint.Color = b.Sk;
            var (x, align) = tf.TextAlignment switch
            {
                TextAlignment.Center => (layout.X + layout.Width * 0.5f, SKTextAlign.Center),
                TextAlignment.Trailing => (layout.Right, SKTextAlign.Right),
                _ => (layout.X, SKTextAlign.Left),
            };
            var slack = layout.Height - (tf.Ascent + tf.Font.Metrics.Descent);
            var y = tf.ParagraphAlignment switch
            {
                ParagraphAlignment.Center => layout.Y + slack * 0.5f + tf.Ascent,
                ParagraphAlignment.Far => layout.Y + slack + tf.Ascent,
                _ => layout.Y + tf.Ascent + 1f,
            };
            _canvas.DrawText(text, x, y, align, tf.Font, _paint);
            if (clip) _canvas.Restore();
        }

        // DrawBitmap(bitmap, opacity, mode, sourceRect): destination is the bitmap's own size at the origin.
        public void DrawBitmap(ID2D1Bitmap bmp, float opacity, BitmapInterpolationMode mode, Rect? source)
            => DrawBitmapImpl(bmp, null, opacity, mode, source);
        // DrawBitmap(bitmap, destRect, opacity, mode, sourceRect)
        public void DrawBitmap(ID2D1Bitmap bmp, Rect? dest, float opacity, BitmapInterpolationMode mode, Rect? source)
            => DrawBitmapImpl(bmp, dest, opacity, mode, source);

        private void DrawBitmapImpl(ID2D1Bitmap bmp, Rect? dest, float opacity, BitmapInterpolationMode mode, Rect? source)
        {
            var img = bmp.Image;
            var src = source is { } s ? new SKRect(s.Left, s.Top, s.Right, s.Bottom) : new SKRect(0, 0, img.Width, img.Height);
            var dst = dest is { } d ? new SKRect(d.Left, d.Top, d.Right, d.Bottom)
                                    : new SKRect(0, 0, src.Width, src.Height);
            using var p = new SKPaint { IsAntialias = true, Color = new SKColor(255, 255, 255, (byte)Math.Clamp((int)(opacity * 255f), 0, 255)) };
            var samp = new SKSamplingOptions(mode == BitmapInterpolationMode.Linear ? SKFilterMode.Linear : SKFilterMode.Nearest);
            _canvas.DrawImage(img, src, dst, samp, p);
        }

        public void Dispose() { _paint.Dispose(); }
    }

    internal static class RenderTargetFactory
    {
        public static ID2D1RenderTarget Create(SKCanvas c) => new(c);
    }
}
#endif
