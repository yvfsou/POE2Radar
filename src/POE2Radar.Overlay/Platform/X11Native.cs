#if LINUX
using System.Runtime.InteropServices;

namespace POE2Radar.Overlay;

/// <summary>Minimal libX11 / Xext / XTest / XRandR bindings (64-bit Linux). PoE2 under Proton is an XWayland
/// client, so plain Xlib sees the game window and can host our ARGB overlay.</summary>
internal static unsafe partial class X11
{
    private const string LibX11 = "libX11.so.6";
    private const string LibXext = "libXext.so.6";
    private const string LibXtst = "libXtst.so.6";
    private const string LibXrandr = "libXrandr.so.2";

    /// <summary>Xlib is not thread-safe across our render/world/API threads; every call goes through this lock.</summary>
    public static readonly object Lock = new();

    [StructLayout(LayoutKind.Sequential)]
    public struct XWindowAttributes
    {
        public int x, y, width, height, border_width, depth;
        public nint visual;
        public nuint root;
        public int @class, bit_gravity, win_gravity, backing_store;
        public nuint backing_planes, backing_pixel;
        public int save_under;
        public nuint colormap;
        public int map_installed, map_state;
        public nint all_event_masks, your_event_mask, do_not_propagate_mask;
        public int override_redirect;
        public nint screen;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct XSetWindowAttributes
    {
        public nuint background_pixmap, background_pixel, border_pixmap, border_pixel;
        public int bit_gravity, win_gravity, backing_store;
        public nuint backing_planes, backing_pixel;
        public int save_under;
        public nint event_mask, do_not_propagate_mask;
        public int override_redirect;
        public nuint colormap, cursor;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct XVisualInfo
    {
        public nint visual;
        public nuint visualid;
        public int screen, depth, @class;
        public nuint red_mask, green_mask, blue_mask;
        public int colormap_size, bits_per_rgb;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct XShmSegmentInfo
    {
        public nuint shmseg;
        public int shmid;
        public nint shmaddr;
        public int readOnly;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct XRectangle { public short x, y; public ushort width, height; }

    public const int AllocNone = 0, InputOutput = 1, TrueColor = 4, ZPixmap = 2;
    public const nuint CWBackPixmap = 1, CWBackPixel = 2, CWBorderPixel = 8, CWOverrideRedirect = 0x200, CWEventMask = 0x800, CWColormap = 0x2000;
    public const long ButtonPressMask = 1 << 2, ExposureMask = 1 << 15;
    public const int ButtonPress = 4, IsViewable = 2;
    public const int ShapeInput = 2, ShapeSet = 0, Unsorted = 0;

    [LibraryImport(LibX11)] public static partial int XInitThreads();
    [LibraryImport(LibX11, StringMarshalling = StringMarshalling.Utf8)] public static partial nint XOpenDisplay(string? name);
    [LibraryImport(LibX11)] public static partial int XCloseDisplay(nint dpy);
    [LibraryImport(LibX11)] public static partial int XDefaultScreen(nint dpy);
    [LibraryImport(LibX11)] public static partial nuint XRootWindow(nint dpy, int screen);
    [LibraryImport(LibX11)] public static partial int XFlush(nint dpy);
    [LibraryImport(LibX11)] public static partial int XSync(nint dpy, int discard);
    [LibraryImport(LibX11)] public static partial int XFree(nint data);
    [LibraryImport(LibX11)] public static partial int XPending(nint dpy);
    [LibraryImport(LibX11)] public static partial int XNextEvent(nint dpy, byte* ev);
    [LibraryImport(LibX11)] public static partial int XMatchVisualInfo(nint dpy, int screen, int depth, int cls, XVisualInfo* info);
    [LibraryImport(LibX11)] public static partial nuint XCreateColormap(nint dpy, nuint w, nint visual, int alloc);
    [LibraryImport(LibX11)] public static partial nuint XCreateWindow(nint dpy, nuint parent, int x, int y, uint w, uint h, uint border, int depth, uint cls, nint visual, nuint mask, XSetWindowAttributes* attrs);
    [LibraryImport(LibX11)] public static partial int XDestroyWindow(nint dpy, nuint w);
    [LibraryImport(LibX11)] public static partial int XMapRaised(nint dpy, nuint w);
    [LibraryImport(LibX11)] public static partial int XRaiseWindow(nint dpy, nuint w);
    [LibraryImport(LibX11)] public static partial int XMoveResizeWindow(nint dpy, nuint w, int x, int y, uint width, uint height);
    [LibraryImport(LibX11)] public static partial nint XCreateGC(nint dpy, nuint d, nuint mask, nint values);
    [LibraryImport(LibX11)] public static partial int XFreeGC(nint dpy, nint gc);
    [LibraryImport(LibX11)] public static partial int XGetWindowAttributes(nint dpy, nuint w, XWindowAttributes* attrs);
    [LibraryImport(LibX11)] public static partial int XQueryTree(nint dpy, nuint w, nuint* root, nuint* parent, nuint** children, uint* n);
    [LibraryImport(LibX11)] public static partial int XTranslateCoordinates(nint dpy, nuint src, nuint dst, int x, int y, int* ox, int* oy, nuint* child);
    [LibraryImport(LibX11)] public static partial int XQueryPointer(nint dpy, nuint w, nuint* root, nuint* child, int* rx, int* ry, int* wx, int* wy, uint* mask);
    [LibraryImport(LibX11)] public static partial int XGetInputFocus(nint dpy, nuint* focus, int* revert);
    [LibraryImport(LibX11, StringMarshalling = StringMarshalling.Utf8)] public static partial nuint XInternAtom(nint dpy, string name, int onlyIfExists);
    [LibraryImport(LibX11)] public static partial int XGetWindowProperty(nint dpy, nuint w, nuint prop, nint off, nint len, int del, nuint reqType, nuint* actType, int* actFormat, nuint* nitems, nuint* bytesAfter, byte** data);
    [LibraryImport(LibX11)] public static partial int XQueryKeymap(nint dpy, byte* keys32);
    [LibraryImport(LibX11)] public static partial byte XKeysymToKeycode(nint dpy, nuint keysym);
    [LibraryImport(LibX11)] public static partial int XFetchName(nint dpy, nuint w, byte** name);

    // MIT-SHM
    [LibraryImport(LibXext)] public static partial int XShmQueryExtension(nint dpy);
    [LibraryImport(LibXext)] public static partial nint XShmCreateImage(nint dpy, nint visual, uint depth, int format, nint data, XShmSegmentInfo* info, uint w, uint h);
    [LibraryImport(LibXext)] public static partial int XShmAttach(nint dpy, XShmSegmentInfo* info);
    [LibraryImport(LibXext)] public static partial int XShmDetach(nint dpy, XShmSegmentInfo* info);
    [LibraryImport(LibXext)] public static partial int XShmPutImage(nint dpy, nuint d, nint gc, nint image, int sx, int sy, int dx, int dy, uint w, uint h, int sendEvent);
    [LibraryImport(LibXext)] public static partial void XShapeCombineRectangles(nint dpy, nuint dest, int destKind, int xOff, int yOff, XRectangle* rects, int n, int op, int ordering);

    // XTest
    [LibraryImport(LibXtst)] public static partial int XTestFakeKeyEvent(nint dpy, uint keycode, int isPress, nuint delay);

    // XRandR
    [LibraryImport(LibXrandr)] public static partial nint XRRGetScreenInfo(nint dpy, nuint root);
    [LibraryImport(LibXrandr)] public static partial short XRRConfigCurrentRate(nint config);
    [LibraryImport(LibXrandr)] public static partial void XRRFreeScreenConfigInfo(nint config);

    // SysV shared memory (libc)
    [LibraryImport("libc", SetLastError = true)] public static partial int shmget(int key, nuint size, int flags);
    [LibraryImport("libc", SetLastError = true)] public static partial nint shmat(int id, nint addr, int flags);
    [LibraryImport("libc", SetLastError = true)] public static partial int shmdt(nint addr);
    [LibraryImport("libc", SetLastError = true)] public static partial int shmctl(int id, int cmd, nint buf);

    /// <summary>XImage field offsets we touch (64-bit): data @16, bytes_per_line @44.</summary>
    public static void SetImageData(nint ximage, nint data) => *(nint*)(ximage + 16) = data;
    public static int ImageBytesPerLine(nint ximage) => *(int*)(ximage + 44);
}
#endif
