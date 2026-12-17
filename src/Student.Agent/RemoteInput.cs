using System.Runtime.InteropServices;
using ClassroomBroadcast.Media;
using ClassroomBroadcast.Shared;

namespace ClassroomBroadcast.Agent;

/// <summary>
/// 遠端操作：把老師送來的滑鼠鍵盤動作輸入到這台電腦。
/// 記住還沒放開的按鍵，結束操作或老師切換視窗時一次放開，避免按鍵卡住。
/// 受 Windows 保護，無法操作以系統管理員身分執行的視窗與 UAC 畫面。
/// </summary>
static class RemoteInput
{
    static readonly HashSet<int> Keys = [], Buttons = [];

    public static void Apply(InputData d)
    {
        switch (d.Kind)
        {
            case InputKind.Move: Move(d); break;
            case InputKind.Button when d.Code is >= 0 and <= 2: Move(d); Button(d.Code, d.Down); break;
            case InputKind.Wheel: Move(d); Mouse(0x0800, data: d.Code); break;
            case InputKind.Key when d.Code is > 0 and < 255: Key(d.Code, d.Down); break;
            case InputKind.ReleaseAll: ReleaseAll(); break;
        }
    }

    public static void ReleaseAll()
    {
        foreach (var b in Buttons.ToList()) Button(b, false);
        foreach (var k in Keys.ToList()) Key(k, false);
    }

    /// <summary>未指定虛擬桌面時，絕對座標 0～65535 對應整個主螢幕（與送出的畫面相同）。</summary>
    static void Move(InputData d)
    {
        var b = Native.Monitors()[0].Bounds;
        static int Abs(double v, int size) => ((int)(Math.Clamp(v, 0, 1) * (size - 1)) * 65536 + size - 1) / size;
        Mouse(0x8001 /*ABSOLUTE | MOVE*/, Abs(d.X, b.Width), Abs(d.Y, b.Height));
    }

    static void Button(int button, bool down)
    {
        if (down) Buttons.Add(button); else Buttons.Remove(button);
        Mouse((button, down) switch
        {
            (0, true) => 0x0002, (0, false) => 0x0004,
            (1, true) => 0x0008, (1, false) => 0x0010,
            (_, true) => 0x0020, (_, false) => 0x0040,
        });
    }

    static void Mouse(uint flags, int x = 0, int y = 0, int data = 0) =>
        Send(new INPUT { type = 0, mi = new MOUSEINPUT { dx = x, dy = y, mouseData = data, dwFlags = flags } });

    static void Key(int vk, bool down)
    {
        if (down) Keys.Add(vk); else Keys.Remove(vk);
        // 延伸鍵：PgUp～Down、PrtSc、Ins、Del、Win、選單鍵、÷、NumLock、右 Ctrl、右 Alt、多媒體鍵
        bool ext = vk is (>= 0x21 and <= 0x28) or (>= 0x2C and <= 0x2E) or (>= 0x5B and <= 0x5D) or 0x6F or 0x90 or 0xA3 or (>= 0xA5 and <= 0xB7);
        uint flags = (down ? 0u : 2u) | (ext ? 1u : 0u);
        Send(new INPUT { type = 1, ki = new KEYBDINPUT { wVk = (ushort)vk, wScan = (ushort)MapVirtualKey((uint)vk, 0), dwFlags = flags } });
    }

    static void Send(INPUT i) => SendInput(1, [i], Marshal.SizeOf<INPUT>());

    [StructLayout(LayoutKind.Sequential)] struct MOUSEINPUT { public int dx, dy, mouseData; public uint dwFlags, time; public IntPtr dwExtraInfo; }
    [StructLayout(LayoutKind.Sequential)] struct KEYBDINPUT { public ushort wVk, wScan; public uint dwFlags, time; public IntPtr dwExtraInfo; }
    [StructLayout(LayoutKind.Explicit)] struct INPUT { [FieldOffset(0)] public uint type; [FieldOffset(8)] public MOUSEINPUT mi; [FieldOffset(8)] public KEYBDINPUT ki; }
    [DllImport("user32.dll", SetLastError = true)] static extern uint SendInput(uint n, INPUT[] inputs, int size);
    [DllImport("user32.dll")] static extern uint MapVirtualKey(uint code, uint type);
}
