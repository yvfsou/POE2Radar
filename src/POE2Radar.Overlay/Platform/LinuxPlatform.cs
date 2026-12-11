#if LINUX
using System.Runtime.InteropServices;

namespace POE2Radar.Overlay;

/// <summary>X11/XWayland implementation of <see cref="IPlatform"/>. Wine sets _NET_WM_PID on the game's windows,
/// which is how the game window is found. Key polling uses XQueryKeymap and synthetic taps use XTest — both only
/// see/affect the game while an XWayland client (the game) has focus, which is exactly when the overlay is active.</summary>
internal sealed unsafe class LinuxPlatform : IPlatform
{
    private readonly nint _dpy;
    private readonly nuint _root;
    private readonly nuint _atomPid, _atomActive;
    private readonly byte[] _keys = new byte[32];
    private nuint _ownWindow; // our overlay, never reported as the game

    public static LinuxPlatform? Instance { get; private set; }
    public nint Display => _dpy;
    public nuint Root => _root;

    public LinuxPlatform()
    {
        lock (X11.Lock)
        {
            X11.XInitThreads();
            _dpy = X11.XOpenDisplay(null);
            if (_dpy == 0)
                throw new InvalidOperationException("Cannot open X display (is DISPLAY set? PoE2 under Proton runs via XWayland).");
            _root = X11.XRootWindow(_dpy, X11.XDefaultScreen(_dpy));
            _atomPid = X11.XInternAtom(_dpy, "_NET_WM_PID", 0);
            _atomActive = X11.XInternAtom(_dpy, "_NET_ACTIVE_WINDOW", 0);
        }
        Instance = this;
    }

    public void SetOwnWindow(nuint w) => _ownWindow = w;

    private uint GetCardinal(nuint win, nuint atom)
    {
        nuint actType; int fmt; nuint n, after; byte* data = null;
        if (X11.XGetWindowProperty(_dpy, win, atom, 0, 1, 0, 0 /*AnyPropertyType*/, &actType, &fmt, &n, &after, &data) != 0 || data == null)
            return 0;
        try { return n > 0 && fmt == 32 ? (uint)*(nuint*)data : 0; }
        finally { X11.XFree((nint)data); }
    }

    public nint FindGameWindow(int pid)
    {
        lock (X11.Lock)
        {
            nuint best = 0; long bestArea = 0;
            Walk(_root, 0);
            return (nint)best;

            void Walk(nuint w, int depth)
            {
                nuint r, p; nuint* kids = null; uint n;
                if (X11.XQueryTree(_dpy, w, &r, &p, &kids, &n) == 0) return;
                try
                {
                    for (var i = 0; i < n; i++)
                    {
                        var c = kids[i];
                        if (c == _ownWindow) continue;
                        X11.XWindowAttributes a;
                        if (X11.XGetWindowAttributes(_dpy, c, &a) != 0 && a.map_state == X11.IsViewable
                            && GetCardinal(c, _atomPid) == (uint)pid)
                        {
                            var area = (long)a.width * a.height;
                            if (area > bestArea) { bestArea = area; best = c; }
                        }
                        if (depth < 1) Walk(c, depth + 1);
                    }
                }
                finally { if (kids != null) X11.XFree((nint)kids); }
            }
        }
    }

    public nint GetForegroundWindow()
    {
        lock (X11.Lock)
        {
            // Prefer the WM's idea of the active window; fall back to the X input focus (climbing to a top-level).
            nuint actType; int fmt; nuint n, after; byte* data = null;
            if (X11.XGetWindowProperty(_dpy, _root, _atomActive, 0, 1, 0, 0, &actType, &fmt, &n, &after, &data) == 0 && data != null)
            {
                try { if (n > 0 && fmt == 32 && *(nuint*)data != 0) return (nint)(*(nuint*)data); }
                finally { X11.XFree((nint)data); }
            }
            nuint f; int rev;
            X11.XGetInputFocus(_dpy, &f, &rev);
            while (f > 1)
            {
                nuint r, p; nuint* kids = null; uint k;
                if (X11.XQueryTree(_dpy, f, &r, &p, &kids, &k) == 0) break;
                if (kids != null) X11.XFree((nint)kids);
                if (p == r || p == 0) break;
                f = p;
            }
            return f > 1 ? (nint)f : 0;
        }
    }

    public bool GetCursorPos(out ScreenPoint pt)
    {
        lock (X11.Lock)
        {
            nuint r, c; int rx, ry, wx, wy; uint m;
            var ok = X11.XQueryPointer(_dpy, _root, &r, &c, &rx, &ry, &wx, &wy, &m) != 0;
            pt = new ScreenPoint { X = rx, Y = ry };
            return ok;
        }
    }

    public bool IsKeyDown(int vk)
    {
        lock (X11.Lock)
        {
            // Hotkeys are matched on the physical key (keycode); both L/R variants for modifiers.
            fixed (byte* k = _keys) X11.XQueryKeymap(_dpy, k);
            foreach (var sym in KeysymsFor(vk))
            {
                var code = X11.XKeysymToKeycode(_dpy, sym);
                if (code != 0 && (_keys[code >> 3] & (1 << (code & 7))) != 0) return true;
            }
            return false;
        }
    }

    public bool TryTapKey(ushort vk)
    {
        lock (X11.Lock)
        {
            var syms = KeysymsFor(vk);
            if (syms.Length == 0) return false;
            var code = X11.XKeysymToKeycode(_dpy, syms[0]);
            if (code == 0) return false;
            X11.XTestFakeKeyEvent(_dpy, code, 1, 0);
            X11.XTestFakeKeyEvent(_dpy, code, 0, 0);
            X11.XFlush(_dpy);
            return true;
        }
    }

    /// <summary>Windows virtual-key code → X keysyms (the app's key vocabulary is Win32 VKs).</summary>
    private static nuint[] KeysymsFor(int vk)
    {
        if (vk is >= 0x30 and <= 0x39) return [(nuint)vk];                 // '0'-'9'
        if (vk is >= 0x41 and <= 0x5A) return [(nuint)(vk + 0x20)];        // 'A'-'Z' → lowercase keysym
        if (vk is >= 0x70 and <= 0x87) return [(nuint)(0xFFBE + vk - 0x70)]; // F1-F24
        return vk switch
        {
            0x10 => [0xFFE1, 0xFFE2],   // Shift
            0x11 => [0xFFE3, 0xFFE4],   // Ctrl
            0x12 => [0xFFE9, 0xFFEA],   // Alt
            0x20 => [0x20],             // Space
            0x1B => [0xFF1B],           // Esc
            0x09 => [0xFF09],           // Tab
            0x0D => [0xFF0D],           // Enter
            0x08 => [0xFF08],           // Backspace
            0x2E => [0xFFFF],           // Delete
            0x24 => [0xFF50],           // Home
            0x23 => [0xFF57],           // End
            0x21 => [0xFF55],           // PgUp
            0x22 => [0xFF56],           // PgDn
            0x25 => [0xFF51], 0x26 => [0xFF52], 0x27 => [0xFF53], 0x28 => [0xFF54], // arrows
            0xC0 => [0x60],             // ` ~
            0xDB => [0x5B], 0xDD => [0x5D], 0xBC => [0x2C], 0xBE => [0x2E], 0xBF => [0x2F],
            _ => [],
        };
    }

    public int GetMonitorHz(nint gameWindow)
    {
        try
        {
            lock (X11.Lock)
            {
                var cfg = X11.XRRGetScreenInfo(_dpy, _root);
                if (cfg == 0) return 0;
                var rate = X11.XRRConfigCurrentRate(cfg);
                X11.XRRFreeScreenConfigInfo(cfg);
                return rate > 1 ? rate : 0;
            }
        }
        catch { return 0; }
    }

    public void BeginHighResTimer() { /* Linux sleeps are already ~1 ms accurate */ }
    public void EndHighResTimer() { }
}
#endif
