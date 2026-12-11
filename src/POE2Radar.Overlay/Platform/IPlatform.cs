namespace POE2Radar.Overlay;

public struct ScreenPoint { public int X, Y; }

/// <summary>
/// The OS-specific services RadarApp needs around the game window: finding it, focus, cursor, hotkey polling,
/// synthetic key taps and the monitor refresh rate. Windows uses user32; Linux (PoE2 under Wine/Proton, i.e. an
/// XWayland client) uses X11 + XTest + XRandR.
/// </summary>
internal interface IPlatform
{
    /// <summary>Top-level window handle of the game for <paramref name="pid"/>, or 0.</summary>
    nint FindGameWindow(int pid);
    /// <summary>Handle of the focused top-level window (0 if none / unknown).</summary>
    nint GetForegroundWindow();
    bool GetCursorPos(out ScreenPoint p);
    /// <summary>Polls a key by its Windows virtual-key code (kept as the app-wide key vocabulary).</summary>
    bool IsKeyDown(int vk);
    bool TryTapKey(ushort vk);
    /// <summary>Refresh rate (Hz) of the monitor the game window is on, or 0 if unknown.</summary>
    int GetMonitorHz(nint gameWindow);
    /// <summary>Raise timer resolution for the frame pacer (no-op on Linux).</summary>
    void BeginHighResTimer();
    void EndHighResTimer();
}

internal static class PlatformServices
{
    public static IPlatform Current { get; } =
#if LINUX
        new LinuxPlatform();
#else
        new WindowsPlatform();
#endif
}
