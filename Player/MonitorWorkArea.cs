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
