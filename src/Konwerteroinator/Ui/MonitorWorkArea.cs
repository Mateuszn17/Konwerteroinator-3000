using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace Konwerteroinator.Ui;

/// <summary>
/// Obszar roboczy (bez paska zadań) monitora, na którym leży okno. WPF podaje
/// gotowo tylko monitor główny (SystemParameters.WorkArea), a okno może się
/// otworzyć na innym - np. mniejszym - monitorze.
/// </summary>
internal static class MonitorWorkArea
{
    /// <summary>Obszar roboczy monitora z oknem, w jednostkach WPF (niezależnych od DPI).</summary>
    public static Rect Of(Window window)
    {
        IntPtr hwnd = new WindowInteropHelper(window).Handle;
        IntPtr monitor = MonitorFromWindow(hwnd, MonitorDefaultToNearest);

        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfo(monitor, ref info)) return SystemParameters.WorkArea;

        // Windows podaje piksele - przeliczenie na jednostki WPF według DPI okna
        DpiScale dpi = VisualTreeHelper.GetDpi(window);
        NativeRect r = info.Work;
        return new Rect(r.Left / dpi.DpiScaleX, r.Top / dpi.DpiScaleY,
                        (r.Right - r.Left) / dpi.DpiScaleX, (r.Bottom - r.Top) / dpi.DpiScaleY);
    }

    // ---------------------------------------------------------------------
    //  Win32 (user32.dll)
    // ---------------------------------------------------------------------

    private const uint MonitorDefaultToNearest = 2;

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int Size;
        public NativeRect Monitor;
        public NativeRect Work;
        public uint Flags;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
}
