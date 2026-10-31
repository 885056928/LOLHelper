using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace Main.Views;

/// <summary>由既有阶段监控触发布局检查；不另启定时器、不移动客户端，也不抢走选人焦点。</summary>
internal static class ClientSidePlacement
{
    internal static Rect Calculate(Rect client, Rect workArea, double width, double minHeight)
    {
        var actualWidth = Math.Min(width, workArea.Width);
        var height = Math.Min(Math.Max(client.Height, minHeight), workArea.Height);
        // 屏幕左边没有足够空间时贴工作区左侧；宁可允许部分覆盖，也不把榜单放到屏幕外。
        var left = Math.Clamp(client.Left - actualWidth - 8, workArea.Left, workArea.Right - actualWidth);
        var top = Math.Clamp(client.Top, workArea.Top, workArea.Bottom - height);
        return new Rect(left, top, actualWidth, height);
    }

    internal static bool Follow(Window window, int processId)
    {
        IntPtr client = IntPtr.Zero;
        long largest = 0;
        EnumWindows((handle, _) =>
        {
            GetWindowThreadProcessId(handle, out var owner);
            if (owner != processId || !IsWindowVisible(handle) || !GetWindowRect(handle, out var bounds)) return true;
            var area = (long)(bounds.Right - bounds.Left) * (bounds.Bottom - bounds.Top);
            if (area > largest)
            {
                largest = area;
                client = handle;
            }
            return true;
        }, IntPtr.Zero);
        return FollowHandle(window, client);
    }

    internal static bool FollowHandle(Window window, IntPtr client)
    {
        if (client == IntPtr.Zero || IsIconic(client) || !IsWindowVisible(client)) return false;
        if (!GetWindowRect(client, out var rectangle)) return false;
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfo(MonitorFromWindow(client, 2), ref info)) return false;
        var handle = new WindowInteropHelper(window).EnsureHandle();
        var scale = HwndSource.FromHwnd(handle)?.CompositionTarget?.TransformToDevice.M11 ?? 1;
        var result = Calculate(new Rect(rectangle.Left, rectangle.Top, rectangle.Right - rectangle.Left, rectangle.Bottom - rectangle.Top),
            new Rect(info.Work.Left, info.Work.Top, info.Work.Right - info.Work.Left, info.Work.Bottom - info.Work.Top), window.Width * scale, window.MinHeight * scale);
        // SWP_NOACTIVATE 与 ShowActivated=False 一起避免自动弹出时打断客户端操作。
        SetWindowPos(handle, IntPtr.Zero, (int)result.Left, (int)result.Top, (int)result.Width, (int)result.Height, 0x0010 | 0x0004);
        return true;
    }

    private delegate bool EnumWindowsCallback(IntPtr window, IntPtr parameter);
    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo { public int Size; public NativeRect Monitor, Work; public uint Flags; }
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsCallback callback, IntPtr parameter);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out int processId);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr window);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr window, out NativeRect rectangle);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr window, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Auto)] private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr window, IntPtr insertAfter, int x, int y, int width, int height, uint flags);
}
