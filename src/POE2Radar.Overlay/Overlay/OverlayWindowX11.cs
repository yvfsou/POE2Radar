#if LINUX
using System.Runtime.InteropServices;
using SkiaSharp;
using Vortice.Direct2D1;
using Vortice.DirectWrite;
using Vortice.Mathematics;

namespace POE2Radar.Overlay;

/// <summary>
/// Linux overlay: a borderless, override-redirect, 32-bit ARGB X window (XWayland on Wayland sessions) laid exactly
/// over the game window. The input region is emptied (XShape) so every click falls through to PoE; it is only
/// re-enabled while the cursor is over a clickable overlay widget. Skia draws into a MIT-SHM image the X server
/// reads directly (zero-copy), then <see cref="Present"/> blits it with XShmPutImage.
/// </summary>
public sealed unsafe class OverlayWindow : IDisposable
{
    public static readonly Color4 ChromaKey = new(0f, 0f, 0f, 0f);

    private readonly LinuxPlatform _x;
    private nuint _win;
    private nint _gc;
    private X11.XVisualInfo _vi;
    private nint _ximage;
    // Heap-allocated: the XImage keeps a pointer to this struct (obdata), so it must never move.
    private X11.XShmSegmentInfo* _shm = (X11.XShmSegmentInfo*)NativeMemory.AllocZeroed((nuint)sizeof(X11.XShmSegmentInfo));
    private bool _shmAttached;
    private SKSurface? _surface;
    private ID2D1RenderTarget? _rt;
    private readonly IDWriteFactory _dwrite = new();
    private bool _clickThrough = true;

    public Action<int, int>? OnClientClick;

    public int Width { get; private set; }
    public int Height { get; private set; }
    public int OriginX { get; private set; }
    public int OriginY { get; private set; }
    public bool IsValid => _win != 0 && _rt != null;
    public nint Handle => (nint)_win;
    public ID2D1RenderTarget RenderTarget => _rt!;
    public IDWriteFactory DWriteFactory => _dwrite;

    private OverlayWindow(LinuxPlatform x) { _x = x; }

    public static OverlayWindow Create()
    {
        var x = (LinuxPlatform)PlatformServices.Current;
        var w = new OverlayWindow(x);
        w.Initialize();
        return w;
    }

    private void Initialize()
    {
        lock (X11.Lock)
        {
            var dpy = _x.Display;
            if (X11.XShmQueryExtension(dpy) == 0) throw new InvalidOperationException("X server lacks MIT-SHM");
            var vi = new X11.XVisualInfo();
            if (X11.XMatchVisualInfo(dpy, X11.XDefaultScreen(dpy), 32, X11.TrueColor, &vi) == 0)
                throw new InvalidOperationException("No 32-bit ARGB X visual (no compositor?)");
            _vi = vi;
            var cmap = X11.XCreateColormap(dpy, _x.Root, vi.visual, X11.AllocNone);
            var attrs = new X11.XSetWindowAttributes
            {
                background_pixmap = 0, border_pixel = 0, override_redirect = 1, colormap = cmap,
                event_mask = (nint)(X11.ButtonPressMask | X11.ExposureMask),
            };
            _win = X11.XCreateWindow(dpy, _x.Root, 0, 0, 800, 600, 0, 32, X11.InputOutput, vi.visual,
                X11.CWBackPixmap | X11.CWBorderPixel | X11.CWOverrideRedirect | X11.CWEventMask | X11.CWColormap, &attrs);
            if (_win == 0) throw new InvalidOperationException("XCreateWindow failed");
            _x.SetOwnWindow(_win);
            _gc = X11.XCreateGC(dpy, _win, 0, 0);
            ApplyInputShape(passThrough: true);
            Allocate(800, 600);
            X11.XMapRaised(dpy, _win);
            X11.XFlush(dpy);
        }
    }

    private void ApplyInputShape(bool passThrough)
    {
        var dpy = _x.Display;
        if (passThrough)
            X11.XShapeCombineRectangles(dpy, _win, X11.ShapeInput, 0, 0, null, 0, X11.ShapeSet, X11.Unsorted);
        else
        {
            var r = new X11.XRectangle { x = 0, y = 0, width = (ushort)Math.Max(1, Width), height = (ushort)Math.Max(1, Height) };
            X11.XShapeCombineRectangles(dpy, _win, X11.ShapeInput, 0, 0, &r, 1, X11.ShapeSet, X11.Unsorted);
        }
    }

    private void Allocate(int w, int h)
    {
        var dpy = _x.Display;
        FreeBuffers();
        var shm = _shm;
        *shm = default;
        var img = X11.XShmCreateImage(dpy, _vi.visual, 32, X11.ZPixmap, 0, shm, (uint)w, (uint)h);
        if (img == 0) throw new InvalidOperationException("XShmCreateImage failed");
        var stride = X11.ImageBytesPerLine(img);
        shm->shmid = X11.shmget(0 /*IPC_PRIVATE*/, (nuint)((long)stride * h), 0x200 /*IPC_CREAT*/ | 0x1FF);
        if (shm->shmid < 0) throw new InvalidOperationException("shmget failed");
        shm->shmaddr = X11.shmat(shm->shmid, 0, 0);
        shm->readOnly = 0;
        X11.SetImageData(img, shm->shmaddr);
        X11.XShmAttach(dpy, shm);
        X11.XSync(dpy, 0);
        X11.shmctl(shm->shmid, 0 /*IPC_RMID*/, 0); // freed when both sides detach
        _ximage = img; _shmAttached = true;

        var info = new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Premul);
        _surface = SKSurface.Create(info, shm->shmaddr, stride);
        if (_surface == null) throw new InvalidOperationException("SKSurface.Create failed");
        if (_rt == null) _rt = RenderTargetFactory.Create(_surface.Canvas);
        else _rt.Rebind(_surface.Canvas);
        Width = w; Height = h;
    }

    private void FreeBuffers()
    {
        _surface?.Dispose(); _surface = null;
        if (_shmAttached)
        {
            X11.XShmDetach(_x.Display, _shm);
            X11.XSync(_x.Display, 0);
            X11.shmdt(_shm->shmaddr);
            _shmAttached = false;
        }
        if (_ximage != 0) { X11.SetImageData(_ximage, 0); X11.XFree(_ximage); _ximage = 0; }
    }

    public void Present()
    {
        if (_win == 0 || _ximage == 0) return;
        lock (X11.Lock)
        {
            var dpy = _x.Display;
            X11.XShmPutImage(dpy, _win, _gc, _ximage, 0, 0, 0, 0, (uint)Width, (uint)Height, 0);
            X11.XSync(dpy, 0); // the server must finish reading the shared buffer before we draw the next frame
        }
    }

    public bool TrackGameWindow(nint gameWindow)
    {
        if (gameWindow == 0) return false;
        lock (X11.Lock)
        {
            var dpy = _x.Display;
            X11.XWindowAttributes a;
            if (X11.XGetWindowAttributes(dpy, (nuint)gameWindow, &a) == 0) return false;
            int ox, oy; nuint child;
            X11.XTranslateCoordinates(dpy, (nuint)gameWindow, _x.Root, 0, 0, &ox, &oy, &child);
            int w = a.width, h = a.height;
            if (w <= 0 || h <= 0) return false;

            var resized = w != Width || h != Height;
            if (ox != OriginX || oy != OriginY || resized)
            {
                if (resized) { X11.XMoveResizeWindow(dpy, _win, ox, oy, (uint)w, (uint)h); Allocate(w, h); ApplyInputShape(_clickThrough); }
                else X11.XMoveResizeWindow(dpy, _win, ox, oy, (uint)w, (uint)h);
                OriginX = ox; OriginY = oy;
            }
            // Keep above the game (override-redirect windows are not restacked by the WM on their own).
            X11.XRaiseWindow(dpy, _win);
            return true;
        }
    }

    public void SetClickThrough(bool value)
    {
        if (value == _clickThrough || _win == 0) return;
        _clickThrough = value;
        lock (X11.Lock) { ApplyInputShape(value); X11.XFlush(_x.Display); }
    }

    /// <summary>Screen → overlay-client coordinates (the overlay sits at OriginX/OriginY).</summary>
    public (int X, int Y) ScreenToClient(int sx, int sy) => (sx - OriginX, sy - OriginY);

    public bool PumpMessages()
    {
        lock (X11.Lock)
        {
            var dpy = _x.Display;
            byte* ev = stackalloc byte[192];
            while (X11.XPending(dpy) > 0)
            {
                X11.XNextEvent(dpy, ev);
                if (*(int*)ev == X11.ButtonPress && *(uint*)(ev + 84) == 1)
                {
                    var x = *(int*)(ev + 64); var y = *(int*)(ev + 68);
                    OnClientClick?.Invoke(x, y);
                }
            }
        }
        return true;
    }

    public void Dispose()
    {
        lock (X11.Lock)
        {
            FreeBuffers();
            _rt?.Dispose(); _rt = null;
            if (_gc != 0) { X11.XFreeGC(_x.Display, _gc); _gc = 0; }
            if (_win != 0) { X11.XDestroyWindow(_x.Display, _win); _win = 0; X11.XFlush(_x.Display); }
        }
        _dwrite.Dispose();
        NativeMemory.Free(_shm); _shm = null;
    }
}
#endif
