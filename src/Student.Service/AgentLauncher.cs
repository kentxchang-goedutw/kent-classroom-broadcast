using System.Diagnostics;
using System.Runtime.InteropServices;
using ClassroomBroadcast.Shared;

namespace ClassroomBroadcast.Service;

/// <summary>
/// 守護學生端程式：每秒檢查目前登入的使用者桌面上是否有 StudentAgent 在執行，
/// 若被關閉則立即重新啟動（服務模式以 CreateProcessAsUser 在使用者工作階段啟動）。
/// </summary>
sealed class AgentLauncher(bool consoleMode, string? agentPath)
{
    const string AgentName = "StudentAgent";
    Process? _child;

    public uint ActiveSession => WTSGetActiveConsoleSessionId();

    public async Task Run(CancellationToken ct)
    {
        var exe = agentPath ?? Path.Combine(AppContext.BaseDirectory, AgentName + ".exe");
        Log.Info("學生端程式路徑：" + exe);
        while (!ct.IsCancellationRequested)
        {
            try { EnsureRunning(exe); }
            catch (Exception ex) { Log.Error("啟動學生端程式失敗", ex); }
            try { await Task.Delay(1000, ct); } catch { break; }
        }
    }

    void EnsureRunning(string exe)
    {
        if (consoleMode)
        {
            if (_child == null || _child.HasExited)
                _child = Process.Start(new ProcessStartInfo(exe) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(exe) });
            return;
        }
        uint session = WTSGetActiveConsoleSessionId();
        if (session == 0xFFFFFFFF || session == 0) return;
        if (Process.GetProcessesByName(AgentName).Any(p => (uint)p.SessionId == session)) return;
        if (!WTSQueryUserToken(session, out var userToken)) return; // 尚未有人登入
        IntPtr primary = IntPtr.Zero, env = IntPtr.Zero;
        try
        {
            if (!DuplicateTokenEx(userToken, 0x02000000, IntPtr.Zero, 1, 1, out primary)) return;
            CreateEnvironmentBlock(out env, primary, false);
            var si = new STARTUPINFO { cb = Marshal.SizeOf<STARTUPINFO>(), lpDesktop = @"winsta0\default" };
            if (CreateProcessAsUser(primary, exe, $"\"{exe}\"", IntPtr.Zero, IntPtr.Zero, false, 0x00000400 /*UNICODE_ENV*/, env, Path.GetDirectoryName(exe), ref si, out var pi))
            {
                CloseHandle(pi.hProcess); CloseHandle(pi.hThread);
                Log.Info($"已在工作階段 {session} 啟動學生端程式");
            }
            else Log.Error($"CreateProcessAsUser 失敗：{Marshal.GetLastWin32Error()}");
        }
        finally
        {
            if (env != IntPtr.Zero) DestroyEnvironmentBlock(env);
            if (primary != IntPtr.Zero) CloseHandle(primary);
            CloseHandle(userToken);
        }
    }

    public void StopChild() { try { _child?.Kill(); } catch { } }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct STARTUPINFO { public int cb; public string? lpReserved, lpDesktop, lpTitle; public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags; public short wShowWindow, cbReserved2; public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError; }
    [StructLayout(LayoutKind.Sequential)] struct PROCESS_INFORMATION { public IntPtr hProcess, hThread; public int dwProcessId, dwThreadId; }

    [DllImport("kernel32.dll")] static extern uint WTSGetActiveConsoleSessionId();
    [DllImport("wtsapi32.dll", SetLastError = true)] static extern bool WTSQueryUserToken(uint session, out IntPtr token);
    [DllImport("advapi32.dll", SetLastError = true)] static extern bool DuplicateTokenEx(IntPtr token, uint access, IntPtr attrs, int level, int type, out IntPtr newToken);
    [DllImport("userenv.dll", SetLastError = true)] static extern bool CreateEnvironmentBlock(out IntPtr env, IntPtr token, bool inherit);
    [DllImport("userenv.dll")] static extern bool DestroyEnvironmentBlock(IntPtr env);
    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern bool CreateProcessAsUser(IntPtr token, string app, string cmd, IntPtr pa, IntPtr ta, bool inherit, uint flags, IntPtr env, string? dir, ref STARTUPINFO si, out PROCESS_INFORMATION pi);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
}
