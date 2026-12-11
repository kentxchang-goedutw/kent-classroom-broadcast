using System.Runtime.InteropServices;

namespace ClassroomBroadcast.Media;

/// <summary>Win32 GDI / User32 呼叫。</summary>
public static unsafe class Native
{
    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; public int Width => Right - Left; public int Height => Bottom - Top; }
    [StructLayout(LayoutKind.Sequential)] public struct POINT { public int X, Y; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct MONITORINFOEX { public int cbSize; public RECT rcMonitor, rcWork; public uint dwFlags; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string szDevice; }

    [StructLayout(LayoutKind.Sequential)]
    public struct BITMAPINFOHEADER { public int biSize, biWidth, biHeight; public short biPlanes, biBitCount; public int biCompression, biSizeImage, biXPelsPerMeter, biYPelsPerMeter, biClrUsed, biClrImportant; }

    [StructLayout(LayoutKind.Sequential)] public struct CURSORINFO { public int cbSize, flags; public IntPtr hCursor; public POINT ptScreenPos; }
    [StructLayout(LayoutKind.Sequential)] public struct ICONINFO { public bool fIcon; public int xHotspot, yHotspot; public IntPtr hbmMask, hbmColor; }

    public delegate bool MonitorEnumProc(IntPtr hMonitor, IntPtr hdc, ref RECT rect, IntPtr data);
    public delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll")] public static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr clip, MonitorEnumProc proc, IntPtr data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFOEX info);
    [DllImport("user32.dll")] public static extern IntPtr GetDC(IntPtr hWnd);
    [DllImport("user32.dll")] public static extern int ReleaseDC(IntPtr hWnd, IntPtr hdc);
    [DllImport("user32.dll")] public static extern bool GetCursorInfo(ref CURSORINFO info);
    [DllImport("user32.dll")] public static extern bool GetIconInfo(IntPtr hIcon, out ICONINFO info);
    [DllImport("user32.dll")] public static extern bool DrawIconEx(IntPtr hdc, int x, int y, IntPtr hIcon, int w, int h, int step, IntPtr brush, int flags);
    [DllImport("user32.dll")] public static extern bool EnumWindows(EnumWindowsProc proc, IntPtr lParam);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr hWnd);
    [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr hWnd);
    [DllImport("user32.dll")] public static extern bool IsWindow(IntPtr hWnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetWindowText(IntPtr hWnd, char[] buf, int max);
    [DllImport("user32.dll")] public static extern int GetWindowTextLength(IntPtr hWnd);
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] public static extern IntPtr GetWindow(IntPtr hWnd, uint cmd);
    [DllImport("user32.dll")] public static extern int GetWindowLong(IntPtr hWnd, int index);
    [DllImport("dwmapi.dll")] public static extern int DwmGetWindowAttribute(IntPtr hwnd, int attr, out RECT rect, int size);
    [DllImport("dwmapi.dll")] public static extern int DwmGetWindowAttribute(IntPtr hwnd, int attr, out int value, int size);

    [DllImport("gdi32.dll")] public static extern IntPtr CreateCompatibleDC(IntPtr hdc);
    [DllImport("gdi32.dll")] public static extern bool DeleteDC(IntPtr hdc);
    [DllImport("gdi32.dll")] public static extern IntPtr SelectObject(IntPtr hdc, IntPtr obj);
    [DllImport("gdi32.dll")] public static extern bool DeleteObject(IntPtr obj);
    [DllImport("gdi32.dll")] public static extern IntPtr CreateDIBSection(IntPtr hdc, ref BITMAPINFOHEADER bmi, uint usage, out IntPtr bits, IntPtr section, uint offset);
    [DllImport("gdi32.dll")] public static extern bool BitBlt(IntPtr dst, int x, int y, int w, int h, IntPtr src, int sx, int sy, int rop);
    [DllImport("gdi32.dll")] public static extern bool StretchBlt(IntPtr dst, int x, int y, int w, int h, IntPtr src, int sx, int sy, int sw, int sh, int rop);
    [DllImport("gdi32.dll")] public static extern int SetStretchBltMode(IntPtr hdc, int mode);
    [DllImport("gdi32.dll")] public static extern bool SetBrushOrgEx(IntPtr hdc, int x, int y, IntPtr old);
    [DllImport("gdi32.dll")] public static extern bool GdiFlush();

    public const int SRCCOPY = 0x00CC0020, CAPTUREBLT = 0x40000000, HALFTONE = 4, DI_NORMAL = 3, CURSOR_SHOWING = 1;

    /// <summary>取得所有螢幕（名稱、範圍）。</summary>
    public static List<MonitorInfo> Monitors()
    {
        var list = new List<MonitorInfo>();
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr h, IntPtr _, ref RECT __, IntPtr ___) =>
        {
            var mi = new MONITORINFOEX { cbSize = Marshal.SizeOf<MONITORINFOEX>() };
            if (GetMonitorInfo(h, ref mi)) list.Add(new MonitorInfo(mi.szDevice, mi.rcMonitor, (mi.dwFlags & 1) != 0));
            return true;
        }, IntPtr.Zero);
        list.Sort((a, b) => b.Primary.CompareTo(a.Primary));
        return list;
    }

    public static string WindowTitle(IntPtr hWnd)
    {
        int n = GetWindowTextLength(hWnd);
        if (n <= 0) return "";
        var buf = new char[n + 1];
        return new string(buf, 0, GetWindowText(hWnd, buf, buf.Length));
    }

    /// <summary>列出可廣播的頂層視窗。</summary>
    public static List<(IntPtr Handle, string Title)> TopWindows(IntPtr exclude)
    {
        var list = new List<(IntPtr, string)>();
        EnumWindows((h, _) =>
        {
            if (h != exclude && IsWindowVisible(h) && GetWindow(h, 4) == IntPtr.Zero && (GetWindowLong(h, -20) & 0x80) == 0)
            {
                DwmGetWindowAttribute(h, 14, out int cloaked, 4);
                var t = WindowTitle(h);
                if (cloaked == 0 && t.Length > 0) list.Add((h, t));
            }
            return true;
        }, IntPtr.Zero);
        return list;
    }

    public static RECT WindowBounds(IntPtr hWnd)
    {
        DwmGetWindowAttribute(hWnd, 9, out RECT r, Marshal.SizeOf<RECT>());
        return r;
    }
}

public record MonitorInfo(string Device, Native.RECT Bounds, bool Primary)
{
    public override string ToString() => $"{(Primary ? "主螢幕" : "螢幕")} {Device.Replace(@"\\.\DISPLAY", "")}（{Bounds.Width}×{Bounds.Height}）";
}

/// <summary>32 位元 BGRA 的 GDI 點陣圖（DIB），可直接取得像素指標。</summary>
public sealed class Dib : IDisposable
{
    public IntPtr Dc { get; }
    public IntPtr Bits { get; }
    public int Width { get; }
    public int Height { get; }
    public int Stride => Width * 4;
    readonly IntPtr _bmp, _old;

    public Dib(int w, int h)
    {
        Width = w; Height = h;
        var bmi = new Native.BITMAPINFOHEADER { biSize = 40, biWidth = w, biHeight = -h, biPlanes = 1, biBitCount = 32 };
        Dc = Native.CreateCompatibleDC(IntPtr.Zero);
        _bmp = Native.CreateDIBSection(Dc, ref bmi, 0, out var bits, IntPtr.Zero, 0);
        if (_bmp == IntPtr.Zero) throw new InvalidOperationException("無法建立點陣圖");
        Bits = bits;
        _old = Native.SelectObject(Dc, _bmp);
    }

    public void Dispose()
    {
        Native.SelectObject(Dc, _old);
        Native.DeleteObject(_bmp);
        Native.DeleteDC(Dc);
    }
}
