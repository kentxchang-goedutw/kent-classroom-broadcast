using System.Runtime.InteropServices;

namespace ClassroomBroadcast.Agent;

/// <summary>
/// 以低階鍵盤/滑鼠攔截（Low-level hook）封鎖學生輸入，含 Alt+Tab、Win 鍵、Alt+F4、Ctrl+Esc。
/// 攔截程序在專屬執行緒上執行，不會被畫面解碼拖慢（避免 Windows 因逾時自動移除攔截）。
/// Ctrl+Alt+Del 由 Windows 保留，無法攔截。
/// </summary>
static class InputBlocker
{
    static readonly HashSet<string> Reasons = [];
    static volatile bool _blocked;
    static Thread? _thread;
    static HookProc? _kb, _ms; // 保留委派參考，避免被回收

    /// <summary>開發測試用：設定環境變數 ClassroomBroadcast_NoInputBlock=1 時不攔截輸入。</summary>
    static readonly bool Disabled = Environment.GetEnvironmentVariable("ClassroomBroadcast_NoInputBlock") == "1";

    public static void Set(string reason, bool on)
    {
        if (Disabled) return;
        lock (Reasons)
        {
            if (on) Reasons.Add(reason); else Reasons.Remove(reason);
            _blocked = Reasons.Count > 0;
            if (_blocked && _thread == null)
            {
                _thread = new Thread(HookThread) { IsBackground = true, Name = "InputBlocker", Priority = ThreadPriority.Highest };
                _thread.Start();
            }
        }
    }

    static void HookThread()
    {
        _kb = (code, w, l) => code >= 0 && _blocked ? 1 : CallNextHookEx(IntPtr.Zero, code, w, l);
        _ms = (code, w, l) => code >= 0 && _blocked ? 1 : CallNextHookEx(IntPtr.Zero, code, w, l);
        var mod = GetModuleHandle(null);
        SetWindowsHookEx(13 /*WH_KEYBOARD_LL*/, _kb, mod, 0);
        SetWindowsHookEx(14 /*WH_MOUSE_LL*/, _ms, mod, 0);
        while (GetMessage(out var msg, IntPtr.Zero, 0, 0) > 0)
        {
            TranslateMessage(ref msg);
            DispatchMessage(ref msg);
        }
    }

    delegate IntPtr HookProc(int code, IntPtr w, IntPtr l);
    [StructLayout(LayoutKind.Sequential)] struct MSG { public IntPtr hwnd; public uint message; public IntPtr wParam, lParam; public uint time; public int x, y; }
    [DllImport("user32.dll")] static extern IntPtr SetWindowsHookEx(int id, HookProc proc, IntPtr mod, uint thread);
    [DllImport("user32.dll")] static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] static extern int GetMessage(out MSG msg, IntPtr hwnd, uint min, uint max);
    [DllImport("user32.dll")] static extern bool TranslateMessage(ref MSG msg);
    [DllImport("user32.dll")] static extern IntPtr DispatchMessage(ref MSG msg);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr GetModuleHandle(string? name);
}

static class WinUtil
{
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr h, int idx);
    [DllImport("user32.dll")] static extern int SetWindowLong(IntPtr h, int idx, int v);

    /// <summary>把視窗移到最上層（不搶焦點）。</summary>
    public static void BringTop(System.Windows.Window w)
    {
        var h = new System.Windows.Interop.WindowInteropHelper(w).Handle;
        if (h != IntPtr.Zero) SetWindowPos(h, new IntPtr(-1), 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010 | 0x0040);
    }

    /// <summary>讓視窗不接收滑鼠（點擊穿透）、不搶焦點、不出現在 Alt+Tab。</summary>
    public static void MakeOverlay(System.Windows.Window w, bool clickThrough)
    {
        var h = new System.Windows.Interop.WindowInteropHelper(w).Handle;
        int ex = GetWindowLong(h, -20) | 0x08000000 /*NOACTIVATE*/ | 0x80 /*TOOLWINDOW*/;
        if (clickThrough) ex |= 0x20 /*TRANSPARENT*/ | 0x80000 /*LAYERED*/;
        SetWindowLong(h, -20, ex);
    }

    /// <summary>以實際像素設定視窗位置大小（避免多螢幕 DPI 換算問題）。</summary>
    public static void PlacePixels(System.Windows.Window w, ClassroomBroadcast.Media.Native.RECT r)
    {
        var h = new System.Windows.Interop.WindowInteropHelper(w).EnsureHandle();
        SetWindowPos(h, new IntPtr(-1), r.Left, r.Top, r.Width, r.Height, 0x0010 | 0x0040);
    }
}
