using System.Runtime.InteropServices;

namespace SecureVideo.Player;

internal static partial class MonitorWorkArea
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Rectangle
    {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInformation
    {
        public uint Size;
        public Rectangle Monitor, Work;
        public uint Flags;
    }

    [LibraryImport("user32.dll")]
    private static partial nint MonitorFromWindow(nint window, uint flags);

    [LibraryImport("user32.dll", EntryPoint = "GetMonitorInfoW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetMonitorInfo(nint monitor, ref MonitorInformation information);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetWindowRect(nint window, out Rectangle rectangle);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetWindowPos(nint window, nint insertAfter, int x, int y, int width, int height, uint flags);

    public static void CenterWindow(nint window)
    {
        if (GetBounds(window, workArea: true) is not { } area || !GetWindowRect(window, out var rect))
            return;

        int width = rect.Right - rect.Left;
        int height = rect.Bottom - rect.Top;
        int x = area.X + Math.Max(0, area.Width - width) / 2;
        int y = area.Y + Math.Max(0, area.Height - height) / 2;
        const uint noSize = 0x0001, noZOrder = 0x0004, noActivate = 0x0010;
        SetWindowPos(window, 0, x, y, 0, 0, noSize | noZOrder | noActivate);
    }

    public static System.Windows.Int32Rect? GetBounds(nint window, bool workArea = false)
    {
        const uint nearestMonitor = 2;
        var monitor = MonitorFromWindow(window, nearestMonitor);
        var info = new MonitorInformation { Size = (uint)Marshal.SizeOf<MonitorInformation>() };
        if (monitor == 0 || !GetMonitorInfo(monitor, ref info)) return null;
        var rect = workArea ? info.Work : info.Monitor;
        var width = rect.Right - rect.Left;
        var height = rect.Bottom - rect.Top;
        return width > 0 && height > 0 ? new(rect.Left, rect.Top, width, height) : null;
    }
}
