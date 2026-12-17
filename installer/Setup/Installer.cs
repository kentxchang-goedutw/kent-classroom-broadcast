using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.ServiceProcess;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace ClassroomBroadcast.Setup;

/// <summary>依建置參數 Role 決定是教師端或學生端的安裝檔。</summary>
static class Product
{
#if TEACHER
    public static readonly bool IsTeacher = true;
    public const string Role = "教師端", Folder = "Teacher", MainExe = "TeacherConsole.exe", RegName = "ClassroomBroadcastTeacher";
#else
    public static readonly bool IsTeacher = false;
    public const string Role = "學生端", Folder = "Student", MainExe = "StudentService.exe", RegName = "ClassroomBroadcastStudent";
#endif
    public const string Title = "電腦教室廣播管理系統";
    public static string DisplayName => $"{Title}（{Role}）";
    public static string Root => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "ClassroomBroadcast");
    public static string InstallDir => Path.Combine(Root, Folder);
    public static string Version => Assembly.GetExecutingAssembly().GetName().Version.ToString(3);
    public static bool HasPayload => Assembly.GetExecutingAssembly().GetManifestResourceInfo("payload.zip") != null;
}

sealed class StudentOptions
{
    public string PcName = "", Room = "ROOM1", Teacher = "", Key = "";

    static string ConfigPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "ClassroomBroadcast", "student.json");

    /// <summary>升級安裝時沿用原本的設定。</summary>
    public static StudentOptions LoadExisting()
    {
        var o = new StudentOptions();
        try
        {
            if (!File.Exists(ConfigPath)) return o;
            var json = File.ReadAllText(ConfigPath);
            o.PcName = Field(json, "pcName") ?? "";
            o.Room = Field(json, "roomCode") ?? "ROOM1";
            o.Teacher = Field(json, "teacherHost") ?? "";
            o.Key = Field(json, "pairingKey") ?? "";
        }
        catch { }
        return o;
    }

    static string Field(string json, string name)
    {
        var m = Regex.Match(json, "\"" + name + "\"\\s*:\\s*\"((?:[^\"\\\\]|\\\\.)*)\"");
        return m.Success ? Regex.Unescape(m.Groups[1].Value) : null;
    }
}

static class Installer
{
    const string ServiceName = "ClassroomBroadcastStudent";
    const string StudentRule = "ClassroomBroadcast Student Discovery", TeacherRule = "ClassroomBroadcast Teacher";
    static string ShortcutName => "電腦教室廣播（教師端）.lnk";

    // ===== 安裝 =====

    public static void Install(StudentOptions opt, Action<string> progress)
    {
        var dir = Product.InstallDir;
        progress("停止舊版程式…");
        if (Product.IsTeacher) Kill("TeacherConsole");
        else { StopService(); Kill("StudentAgent"); Kill("StudentService"); }

        progress("複製程式檔案…");
        Extract(dir);
        var exe = Path.Combine(dir, Product.MainExe);

        if (Product.IsTeacher)
        {
            progress("設定防火牆…");
            Firewall(TeacherRule, $"protocol=TCP localport=47800,47801,47803 program=\"{exe}\"");
            progress("建立捷徑…");
            foreach (var d in ShortcutDirs())
            {
                dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
                dynamic lnk = shell.CreateShortcut(Path.Combine(d, ShortcutName));
                lnk.TargetPath = exe; lnk.WorkingDirectory = dir; lnk.Description = Product.DisplayName;
                lnk.Save();
            }
        }
        else
        {
            progress("寫入設定…");
            var args = new StringBuilder("config");
            args.Append(" --room ").Append(Quote(opt.Room.Length > 0 ? opt.Room : "ROOM1"));
            args.Append(" --teacher ").Append(Quote(opt.Teacher.Length > 0 ? opt.Teacher : "auto"));
            args.Append(" --key ").Append(Quote(opt.Key.Length > 0 ? opt.Key : "-"));
            args.Append(" --name ").Append(Quote(opt.PcName.Length > 0 ? opt.PcName : " "));
            Run(exe, args.ToString(), true);

            progress("建立 Windows 服務…");
            var bin = $"binPath= \"\\\"{exe}\\\"\" start= auto DisplayName= \"電腦教室廣播（學生端）\"";
            Run(Sc, (ServiceExists() ? "config " : "create ") + ServiceName + " " + bin, true);
            Run(Sc, $"description {ServiceName} \"電腦教室廣播管理系統學生端服務。Made by 阿剛老師\"");
            Run(Sc, $"failure {ServiceName} reset= 60 actions= restart/2000/restart/2000/restart/5000");

            progress("設定防火牆…");
            Firewall(StudentRule, $"protocol=UDP localport=47802 program=\"{exe}\"");

            progress("啟動學生端服務…");
            using var sc = new ServiceController(ServiceName);
            sc.Start();
            sc.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(30));
        }

        progress("登錄到「應用程式與功能」…");
        Register(dir);
    }

    static void Extract(string dir)
    {
        if (Directory.Exists(dir)) Retry(() => Directory.Delete(dir, true));
        Directory.CreateDirectory(dir);
        var root = Path.GetFullPath(dir).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("payload.zip");
        using var zip = new ZipArchive(s, ZipArchiveMode.Read);
        foreach (var e in zip.Entries)
        {
            var path = Path.GetFullPath(Path.Combine(dir, e.FullName));
            if (!path.StartsWith(root, StringComparison.OrdinalIgnoreCase)) continue;
            if (e.FullName.EndsWith("/") || e.FullName.EndsWith("\\")) { Directory.CreateDirectory(path); continue; }
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            e.ExtractToFile(path, true);
        }
    }

    static void Register(string dir)
    {
        long kb = 0;
        foreach (var f in new DirectoryInfo(dir).GetFiles("*", SearchOption.AllDirectories)) kb += f.Length / 1024;
        using var bas = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using var k = bas.CreateSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\" + Product.RegName);
        k.SetValue("DisplayName", Product.DisplayName);
        k.SetValue("DisplayVersion", Product.Version);
        k.SetValue("Publisher", "阿剛老師");
        k.SetValue("URLInfoAbout", "https://kentxchang.blogspot.tw");
        k.SetValue("InstallLocation", dir);
        k.SetValue("DisplayIcon", Path.Combine(dir, Product.MainExe));
        k.SetValue("UninstallString", "\"" + Path.Combine(dir, "Uninstall.exe") + "\"");
        k.SetValue("NoModify", 1, RegistryValueKind.DWord);
        k.SetValue("NoRepair", 1, RegistryValueKind.DWord);
        k.SetValue("EstimatedSize", (int)kb, RegistryValueKind.DWord);
    }

    // ===== 移除 =====

    public static void Uninstall(string dir)
    {
        if (Product.IsTeacher)
        {
            Kill("TeacherConsole");
            Firewall(TeacherRule, null);
            foreach (var d in ShortcutDirs()) TryDelete(Path.Combine(d, ShortcutName));
        }
        else
        {
            StopService(); // 服務停止時會自動解除網路/USB 限制
            if (ServiceExists()) Run(Sc, "delete " + ServiceName);
            Kill("StudentAgent"); Kill("StudentService");
            Firewall(StudentRule, null);
            var data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "ClassroomBroadcast");
            if (Directory.Exists(data)) Retry(() => Directory.Delete(data, true));
        }
        if (Directory.Exists(dir)) Retry(() => Directory.Delete(dir, true));
        if (Directory.Exists(Product.Root) && Directory.GetFileSystemEntries(Product.Root).Length == 0) Directory.Delete(Product.Root);
        using var bas = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        bas.DeleteSubKeyTree(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\" + Product.RegName, false);
    }

    // ===== 工具 =====

    static string Sc => Path.Combine(Environment.SystemDirectory, "sc.exe");
    static string Netsh => Path.Combine(Environment.SystemDirectory, "netsh.exe");

    static string[] ShortcutDirs() =>
    [
        Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory),
        Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms),
    ];

    static bool ServiceExists()
    {
        foreach (var s in ServiceController.GetServices()) if (s.ServiceName == ServiceName) return true;
        return false;
    }

    static void StopService()
    {
        if (!ServiceExists()) return;
        using var sc = new ServiceController(ServiceName);
        if (sc.Status == ServiceControllerStatus.Stopped) return;
        try { sc.Stop(); sc.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(20)); } catch { }
    }

    /// <summary>先刪除同名規則再新增（rule 為 null 時只刪除）。</summary>
    static void Firewall(string name, string rule)
    {
        Run(Netsh, $"advfirewall firewall delete rule name=\"{name}\"");
        if (rule != null) Run(Netsh, $"advfirewall firewall add rule name=\"{name}\" dir=in action=allow profile=any {rule}", true);
    }

    static void Kill(string name)
    {
        foreach (var p in Process.GetProcessesByName(name))
            try { p.Kill(); p.WaitForExit(5000); } catch { }
    }

    static string Quote(string s) => "\"" + s.Replace("\"", "") + "\"";

    static void TryDelete(string f) { try { File.Delete(f); } catch { } }

    /// <summary>檔案可能還被剛結束的程式占用，稍等重試。</summary>
    static void Retry(Action a)
    {
        for (int i = 0; ; i++)
        {
            try { a(); return; }
            catch (Exception) when (i < 10) { System.Threading.Thread.Sleep(500); }
        }
    }

    static void Run(string exe, string args, bool check = false)
    {
        using var p = Process.Start(new ProcessStartInfo(exe, args)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.Default, StandardErrorEncoding = Encoding.Default,
        });
        var err = p.StandardError.ReadToEndAsync();
        var output = p.StandardOutput.ReadToEnd() + err.Result;
        p.WaitForExit();
        if (check && p.ExitCode != 0) throw new Exception($"{Path.GetFileName(exe)} {args.Split(' ')[0]} 失敗：{output.Trim()}");
    }
}
