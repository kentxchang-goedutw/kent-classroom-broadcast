using System.Diagnostics;
using System.Net;
using System.Runtime.InteropServices;
using ClassroomBroadcast.Shared;
using Microsoft.Win32;

namespace ClassroomBroadcast.Service;

/// <summary>需要系統權限的限制功能：網路限制（Windows 防火牆）、程式黑名單、USB 隨身碟、電源。</summary>
sealed class Restrictions
{
    const string RulePrefix = "ClassroomBroadcast-";
    static string StatePath => Path.Combine(StudentConfig.Dir, "restrictions.json");

    sealed class State { public bool Network { get; set; } public List<string> Rules { get; set; } = []; public bool Usb { get; set; } }

    State _state = JsonFile.Load<State>(StatePath);
    HashSet<string> _blocked = new(StringComparer.OrdinalIgnoreCase);

    // ===== 網路限制 =====
    public void SetNetwork(NetRestrictData d, string teacherIp)
    {
        RestoreNetwork();
        if (!d.Enabled) return;
        var rules = new List<string>();
        void Allow(string name, string args)
        {
            Netsh($"advfirewall firewall add rule name=\"{RulePrefix}{name}\" dir=out action=allow {args}");
            rules.Add(RulePrefix + name);
        }
        Allow("Teacher", $"remoteip={teacherIp}");
        Allow("LocalSubnet", "remoteip=LocalSubnet");
        Allow("DNS-UDP", "protocol=UDP remoteport=53");
        Allow("DNS-TCP", "protocol=TCP remoteport=53");
        Allow("DHCP", "protocol=UDP remoteport=67-68");
        int i = 0;
        foreach (var host in d.AllowHosts.Where(h => !string.IsNullOrWhiteSpace(h)))
        {
            try
            {
                var h = Uri.TryCreate(host, UriKind.Absolute, out var u) ? u.Host : host.Trim();
                var ips = Dns.GetHostAddresses(h).Where(a => a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork).Select(a => a.ToString()).ToList();
                if (ips.Count > 0) Allow($"Allow{i++}", "remoteip=" + string.Join(",", ips));
            }
            catch (Exception ex) { Log.Error("無法解析白名單網址 " + host, ex); }
        }
        _state.Network = true; _state.Rules = rules; Save();
        Netsh("advfirewall set allprofiles state on");
        Netsh("advfirewall set allprofiles firewallpolicy blockinbound,blockoutbound");
        Log.Info("已啟用網路限制");
    }

    void RestoreNetwork()
    {
        if (!_state.Network && _state.Rules.Count == 0) return;
        Netsh("advfirewall set allprofiles firewallpolicy blockinbound,allowoutbound");
        foreach (var r in _state.Rules) Netsh($"advfirewall firewall delete rule name=\"{r}\"");
        _state.Network = false; _state.Rules = []; Save();
        Log.Info("已解除網路限制");
    }

    static void Netsh(string args)
    {
        using var p = Process.Start(new ProcessStartInfo("netsh.exe", args) { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true });
        p!.StandardOutput.ReadToEnd();
        p.WaitForExit(15000);
    }

    // ===== 程式黑名單 =====
    public void SetBlockedApps(List<string> names) =>
        _blocked = new HashSet<string>(names.Select(n => Path.GetFileNameWithoutExtension(n.Trim())).Where(n => n.Length > 0), StringComparer.OrdinalIgnoreCase);

    public void EnforceApps()
    {
        if (_blocked.Count == 0) return;
        foreach (var p in Process.GetProcesses())
        {
            try
            {
                if (p.SessionId != 0 && _blocked.Contains(p.ProcessName))
                {
                    p.Kill(true);
                    Log.Info("已關閉禁止的程式 " + p.ProcessName);
                }
            }
            catch { }
            finally { p.Dispose(); }
        }
    }

    // ===== USB 隨身碟 =====
    public void SetUsb(bool blocked)
    {
        using var k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\USBSTOR", true);
        k?.SetValue("Start", blocked ? 4 : 3, RegistryValueKind.DWord);
        _state.Usb = blocked; Save();
        if (blocked)
        {
            // 已插入的隨身碟：停用其磁碟機
            foreach (var d in DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Removable))
                try { Process.Start(new ProcessStartInfo("mountvol.exe", $"{d.Name.TrimEnd('\\')} /p") { CreateNoWindow = true, UseShellExecute = false })?.WaitForExit(5000); } catch { }
        }
    }

    public void RestoreAll()
    {
        try { RestoreNetwork(); } catch (Exception ex) { Log.Error("解除網路限制失敗", ex); }
        _blocked.Clear();
        if (_state.Usb) try { SetUsb(false); } catch (Exception ex) { Log.Error("解除 USB 限制失敗", ex); }
    }

    void Save() { try { JsonFile.Save(StatePath, _state); } catch { } }

    // ===== 電源 =====
    public static void Power(PowerAction a, uint session)
    {
        switch (a)
        {
            case PowerAction.Shutdown: Process.Start(new ProcessStartInfo("shutdown.exe", "/s /f /t 3") { CreateNoWindow = true }); break;
            case PowerAction.Restart: Process.Start(new ProcessStartInfo("shutdown.exe", "/r /f /t 3") { CreateNoWindow = true }); break;
            case PowerAction.Logoff: WTSLogoffSession(IntPtr.Zero, session, false); break;
        }
    }

    [DllImport("wtsapi32.dll")] static extern bool WTSLogoffSession(IntPtr server, uint session, bool wait);
}
