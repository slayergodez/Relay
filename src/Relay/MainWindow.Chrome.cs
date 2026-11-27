using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace Relay;

public partial class MainWindow
{
    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var source = (HwndSource)PresentationSource.FromVisual(this)!;
        source.AddHook(ConstrainMaximizedWindow);
        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000))
        {
            const int CornerPreference = 33;
            int round = 2;
            _ = DwmSetWindowAttribute(source.Handle, CornerPreference, ref round, sizeof(int));
        }
    }

    private static IntPtr ConstrainMaximizedWindow(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int GetMinMaxInfo = 0x0024;
        const uint NearestMonitor = 2;
        if (message != GetMinMaxInfo) return IntPtr.Zero;

        var monitor = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfoW(MonitorFromWindow(hwnd, NearestMonitor), ref monitor)) return IntPtr.Zero;

        // Both rectangles are in device pixels on the window's monitor.
        var limits = Marshal.PtrToStructure<MinMaxInfo>(lParam);
        limits.MaxPosition = new Point
        {
            X = monitor.Work.Left - monitor.Bounds.Left,
            Y = monitor.Work.Top - monitor.Bounds.Top
        };
        limits.MaxSize = new Point
        {
            X = monitor.Work.Right - monitor.Work.Left,
            Y = monitor.Work.Bottom - monitor.Work.Top
        };
        Marshal.StructureToPtr(limits, lParam, false);
        return IntPtr.Zero;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Point { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo { public int Size; public Rect Bounds, Work; public uint Flags; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MinMaxInfo { public Point Reserved, MaxSize, MaxPosition, MinTrackSize, MaxTrackSize; }

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfoW(IntPtr monitor, ref MonitorInfo info);

    [DllImport("dwmapi.dll", ExactSpelling = true)]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
}
