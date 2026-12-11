using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace ClassroomBroadcast.Media;

/// <summary>
/// 螢幕擷取：優先使用 DXGI Desktop Duplication（Windows 內建，內顯也可用），
/// 失敗時（例如虛擬機、UAC 安全桌面）自動改用 GDI 截圖。並把滑鼠游標畫進畫面。
/// 輸出固定為 outW × outH 的 BGRA 點陣圖（來源大小不同時以 HALFTONE 縮放）。
/// </summary>
public sealed class ScreenCapture : IDisposable
{
    readonly MonitorInfo _monitor;
    readonly Dib _full;      // 整個螢幕（含游標）
    readonly Dib _out;       // 輸出大小
    readonly byte[] _clean;  // DXGI 最近一次乾淨畫面（不含游標）
    bool _hasClean;
    DesktopDup? _dup;
    DateTime _dupRetry = DateTime.MinValue;

    public IntPtr Window { get; set; }
    public Dib Output => _out;
    public bool UsingDxgi => _dup != null;

    public ScreenCapture(MonitorInfo monitor, int outW, int outH)
    {
        _monitor = monitor;
        _full = new Dib(monitor.Bounds.Width, monitor.Bounds.Height);
        _out = new Dib(outW, outH);
        _clean = new byte[_full.Stride * _full.Height];
    }

    /// <summary>擷取一張畫面到 Output。</summary>
    public unsafe void Capture()
    {
        var m = _monitor.Bounds;
        bool ok = false;
        if (_dup == null && DateTime.UtcNow > _dupRetry)
        {
            try { _dup = new DesktopDup(_monitor.Device); }
            catch { _dupRetry = DateTime.UtcNow.AddSeconds(5); }
        }
        if (_dup != null)
        {
            try
            {
                fixed (byte* p = _clean)
                {
                    if (_dup.TryCopy((IntPtr)p, _full.Stride, _full.Width, _full.Height)) _hasClean = true;
                    if (_hasClean)
                    {
                        Buffer.MemoryCopy(p, (void*)_full.Bits, _clean.Length, _clean.Length);
                        ok = true;
                    }
                }
            }
            catch
            {
                _dup.Dispose(); _dup = null; _hasClean = false;
                _dupRetry = DateTime.UtcNow.AddSeconds(2);
            }
        }
        if (!ok)
        {
            var screen = Native.GetDC(IntPtr.Zero);
            Native.BitBlt(_full.Dc, 0, 0, m.Width, m.Height, screen, m.Left, m.Top, Native.SRCCOPY | Native.CAPTUREBLT);
            Native.ReleaseDC(IntPtr.Zero, screen);
        }
        DrawCursor(_full.Dc, m.Left, m.Top);

        // 來源範圍：整個螢幕，或指定視窗
        int sx = 0, sy = 0, sw = m.Width, sh = m.Height;
        if (Window != IntPtr.Zero && Native.IsWindow(Window) && !Native.IsIconic(Window))
        {
            var r = Native.WindowBounds(Window);
            sx = Math.Clamp(r.Left - m.Left, 0, m.Width - 1);
            sy = Math.Clamp(r.Top - m.Top, 0, m.Height - 1);
            sw = Math.Clamp(r.Right - m.Left, sx + 1, m.Width) - sx;
            sh = Math.Clamp(r.Bottom - m.Top, sy + 1, m.Height) - sy;
        }
        if (sx == 0 && sy == 0 && sw == _out.Width && sh == _out.Height)
            Native.BitBlt(_out.Dc, 0, 0, sw, sh, _full.Dc, 0, 0, Native.SRCCOPY);
        else
        {
            Native.SetStretchBltMode(_out.Dc, Native.HALFTONE);
            Native.SetBrushOrgEx(_out.Dc, 0, 0, IntPtr.Zero);
            Native.StretchBlt(_out.Dc, 0, 0, _out.Width, _out.Height, _full.Dc, sx, sy, sw, sh, Native.SRCCOPY);
        }
        Native.GdiFlush();
    }

    static void DrawCursor(IntPtr dc, int offX, int offY)
    {
        var ci = new Native.CURSORINFO { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<Native.CURSORINFO>() };
        if (!Native.GetCursorInfo(ref ci) || (ci.flags & Native.CURSOR_SHOWING) == 0) return;
        if (!Native.GetIconInfo(ci.hCursor, out var ii)) return;
        Native.DrawIconEx(dc, ci.ptScreenPos.X - offX - ii.xHotspot, ci.ptScreenPos.Y - offY - ii.yHotspot, ci.hCursor, 0, 0, 0, IntPtr.Zero, Native.DI_NORMAL);
        if (ii.hbmMask != IntPtr.Zero) Native.DeleteObject(ii.hbmMask);
        if (ii.hbmColor != IntPtr.Zero) Native.DeleteObject(ii.hbmColor);
    }

    /// <summary>單次截取整個螢幕並縮到指定寬度以內（學生監看截圖用，使用 GDI）。</summary>
    public static Dib Snapshot(MonitorInfo monitor, int maxWidth)
    {
        var m = monitor.Bounds;
        double scale = Math.Min(1.0, (double)maxWidth / m.Width);
        int w = Math.Max(2, (int)(m.Width * scale)), h = Math.Max(2, (int)(m.Height * scale));
        var dib = new Dib(w, h);
        var screen = Native.GetDC(IntPtr.Zero);
        Native.SetStretchBltMode(dib.Dc, Native.HALFTONE);
        Native.SetBrushOrgEx(dib.Dc, 0, 0, IntPtr.Zero);
        Native.StretchBlt(dib.Dc, 0, 0, w, h, screen, m.Left, m.Top, m.Width, m.Height, Native.SRCCOPY | Native.CAPTUREBLT);
        Native.ReleaseDC(IntPtr.Zero, screen);
        Native.GdiFlush();
        return dib;
    }

    public void Dispose()
    {
        _dup?.Dispose();
        _full.Dispose();
        _out.Dispose();
    }

    /// <summary>DXGI Desktop Duplication 包裝。</summary>
    sealed class DesktopDup : IDisposable
    {
        readonly ID3D11Device _device;
        readonly ID3D11DeviceContext _ctx;
        readonly IDXGIOutputDuplication _dup;
        ID3D11Texture2D? _staging;

        public DesktopDup(string deviceName)
        {
            using var factory = DXGI.CreateDXGIFactory1<IDXGIFactory1>();
            for (uint a = 0; factory.EnumAdapters1(a, out var adapter).Success; a++)
            {
                using (adapter)
                {
                    for (uint o = 0; adapter.EnumOutputs(o, out var output).Success; o++)
                    {
                        using (output)
                        {
                            var desc = output.Description;
                            if (!string.Equals(desc.DeviceName, deviceName, StringComparison.OrdinalIgnoreCase)) continue;
                            if (desc.Rotation is not (ModeRotation.Identity or ModeRotation.Unspecified)) throw new NotSupportedException("旋轉螢幕改用 GDI");
                            D3D11.D3D11CreateDevice(adapter, DriverType.Unknown, DeviceCreationFlags.BgraSupport, [FeatureLevel.Level_11_0, FeatureLevel.Level_10_1, FeatureLevel.Level_10_0, FeatureLevel.Level_9_3], out _device!, out _ctx!).CheckError();
                            using var o1 = output.QueryInterface<IDXGIOutput1>();
                            _dup = o1.DuplicateOutput(_device);
                            return;
                        }
                    }
                }
            }
            throw new InvalidOperationException("找不到螢幕 " + deviceName);
        }

        /// <summary>取得新畫面並複製到 dst；畫面沒變化時回傳 false（保留舊內容）。</summary>
        public unsafe bool TryCopy(IntPtr dst, int dstStride, int w, int h)
        {
            var r = _dup.AcquireNextFrame(0, out var info, out var res);
            if (r.Code == Vortice.DXGI.ResultCode.WaitTimeout.Code) return false;
            r.CheckError();
            try
            {
                if (info.LastPresentTime == 0) return false; // 只有游標移動
                using var tex = res.QueryInterface<ID3D11Texture2D>();
                if (_staging == null)
                {
                    var d = tex.Description;
                    d.Usage = ResourceUsage.Staging; d.BindFlags = BindFlags.None; d.CPUAccessFlags = CpuAccessFlags.Read; d.MiscFlags = ResourceOptionFlags.None; d.MipLevels = 1; d.ArraySize = 1;
                    _staging = _device.CreateTexture2D(d);
                }
                _ctx.CopyResource(_staging, tex);
            }
            finally
            {
                res.Dispose();
                _dup.ReleaseFrame();
            }
            var map = _ctx.Map(_staging, 0, MapMode.Read, Vortice.Direct3D11.MapFlags.None);
            try
            {
                int rowBytes = Math.Min(dstStride, w * 4);
                for (int y = 0; y < h; y++)
                    Buffer.MemoryCopy((byte*)map.DataPointer + (long)y * map.RowPitch, (byte*)dst + (long)y * dstStride, rowBytes, rowBytes);
            }
            finally { _ctx.Unmap(_staging, 0); }
            return true;
        }

        public void Dispose()
        {
            _staging?.Dispose();
            _dup?.Dispose();
            _ctx?.Dispose();
            _device?.Dispose();
        }
    }
}
