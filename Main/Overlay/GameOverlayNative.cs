using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;

namespace Main.Overlay;

internal sealed record GameFrameBounds(IntPtr Handle, int X, int Y, int Width, int Height, int DpiAwareness = 1);

internal static class GameOverlayNative
{
    internal static GameFrameBounds? ForegroundGame()
    {
        var handle = GetForegroundWindow();
        if (handle == IntPtr.Zero || IsIconic(handle)) return null;
        GetWindowThreadProcessId(handle, out var pid);
        try
        {
            using var process = Process.GetProcessById(pid);
            if (!string.Equals(process.ProcessName, "League of Legends", StringComparison.OrdinalIgnoreCase)) return null;
        }
        catch (ArgumentException)
        {
            return null;
        }
        if (!GetClientRect(handle, out var rect)) return null;
        var point = new NativePoint();
        if (!ClientToScreen(handle, ref point) || rect.Right < 640 || rect.Bottom < 480) return null;
        return new(handle, point.X, point.Y, rect.Right, rect.Bottom, GetAwarenessFromDpiAwarenessContext(GetThreadDpiAwarenessContext()));
    }

    internal sealed class ForegroundWatcher : IDisposable
    {
        public ForegroundWatcher(Action changed)
        {
            _callback = (_, _, _, _, _, _, _) => changed();
            _hook = SetWinEventHook(3, 3, IntPtr.Zero, _callback, 0, 0, 0);
            if (_hook == IntPtr.Zero) throw new InvalidOperationException("无法监控游戏前台状态，已停止覆盖显示。");
        }
        private readonly WinEventCallback _callback;
        private readonly IntPtr _hook;
        public void Dispose() => UnhookWinEvent(_hook);
    }

    internal const int ExtendedStyle = -20;
    internal const long TransparentNoActivate = 0x20 | 0x08000000 | 0x80;
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] internal static extern IntPtr GetWindowLongPtr(IntPtr handle, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] internal static extern IntPtr SetWindowLongPtr(IntPtr handle, int index, IntPtr value);
    [DllImport("user32.dll")] internal static extern bool SetWindowPos(IntPtr handle, IntPtr after, int x, int y, int width, int height, uint flags);
    private delegate void WinEventCallback(IntPtr hook, uint eventId, IntPtr window, int objectId, int childId, uint thread, uint time);
    [StructLayout(LayoutKind.Sequential)] private struct NativeRect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct NativePoint { public int X, Y; }
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr handle);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr handle, out int pid);
    [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr handle, out NativeRect rect);
    [DllImport("user32.dll")] private static extern bool ClientToScreen(IntPtr handle, ref NativePoint point);
    [DllImport("user32.dll")] private static extern IntPtr GetThreadDpiAwarenessContext();
    [DllImport("user32.dll")] private static extern int GetAwarenessFromDpiAwarenessContext(IntPtr context);
    [DllImport("user32.dll")] private static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr module, WinEventCallback callback, uint process, uint thread, uint flags);
    [DllImport("user32.dll")] private static extern bool UnhookWinEvent(IntPtr hook);
}
