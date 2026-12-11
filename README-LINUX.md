# POE2Radar on Linux (Wine / Proton)

PoE2 runs as an XWayland client under Proton, so the radar reads its memory from the Linux side and draws an
X11 ARGB overlay on top of it. Tested on KDE Plasma (Wayland session), Steam Proton Experimental.

## Requirements
- .NET 10 SDK, libX11/libXext/libXtst/libXrandr, fontconfig, a compositor (KWin etc.)
- Permission to read the game's memory: same user, and either `kernel.yama.ptrace_scope=0`
  or `sudo setcap cap_sys_ptrace=eip <path to the dotnet/apphost binary>`

## Run
    dotnet run --project src/POE2Radar.Overlay -c Release -- --no-input
Start PoE2 first. `--no-input` disables the auto-flask key sender (XTest). Dashboard: http://localhost:7777

## How it differs from Windows
- Memory: `process_vm_readv` + `/proc/<pid>/maps` (Core/Native/LinuxNative.cs, ProcessHandle.cs).
- Overlay: SkiaSharp into a MIT-SHM X window, click-through via XShape (Overlay/OverlayWindowX11.cs).
  `Compat/VorticeCompat.cs` mimics the Direct2D API subset so the renderer code is shared.
- Hotkeys (F6-F12) are polled with XQueryKeymap, so they work while the game (an X client) has focus.
- No tray icon: quit with F9 or Ctrl+C. Font is the first installed monospace (Consolas is not available).
- The Windows build path is kept (`net10.0-windows`, Vortice) but was not rebuilt/tested here.
