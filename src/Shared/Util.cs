using System.Net.NetworkInformation;
using System.Text;
using System.Text.Json;

namespace ClassroomBroadcast.Shared;

public static class Log
{
    static readonly object Gate = new();
    public static string? FilePath { get; set; }

    public static void Info(string msg) => Write("INFO", msg);
    public static void Error(string msg, Exception? ex = null) => Write("ERROR", ex == null ? msg : $"{msg}: {ex}");

    static void Write(string level, string msg)
    {
        var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} [{level}] {msg}";
        System.Diagnostics.Debug.WriteLine(line);
        if (FilePath == null) return;
        lock (Gate)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
                var fi = new FileInfo(FilePath);
                if (fi.Exists && fi.Length > 5 * 1024 * 1024) fi.MoveTo(FilePath + ".old", true);
                File.AppendAllText(FilePath, line + Environment.NewLine, Encoding.UTF8);
            }
            catch { }
        }
    }
}

public static class JsonFile
{
    static readonly JsonSerializerOptions Opt = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    public static TData Load<TData>(string path) where TData : new()
    {
        try { if (File.Exists(path)) return JsonSerializer.Deserialize<TData>(File.ReadAllText(path), Opt) ?? new(); }
        catch (Exception ex) { Log.Error($"讀取設定檔失敗 {path}", ex); }
        return new();
    }

    public static void Save<TData>(string path, TData data)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(data, Opt));
        File.Move(tmp, path, true);
    }
}

public static class SafeName
{
    static readonly char[] Invalid = Path.GetInvalidFileNameChars();

    /// <summary>把任意字串變成安全的檔名：去除路徑、非法字元與 ".."，防止路徑穿越。</summary>
    public static string File(string? name, string fallback = "file")
    {
        name = Path.GetFileName((name ?? "").Replace('\\', '/').Split('/').Last());
        var sb = new StringBuilder();
        foreach (var c in name) sb.Append(Invalid.Contains(c) || char.IsControl(c) ? '_' : c);
        var s = sb.ToString().Trim().Trim('.');
        if (s.Length == 0) s = fallback;
        if (s.Length > 120) s = s[..80] + s[^40..];
        var stem = Path.GetFileNameWithoutExtension(s).ToUpperInvariant();
        if (stem is "CON" or "PRN" or "AUX" or "NUL" || (stem.Length == 4 && (stem.StartsWith("COM") || stem.StartsWith("LPT")) && char.IsDigit(stem[3])))
            s = "_" + s;
        return s;
    }

    /// <summary>確認 path 位於 root 底下。</summary>
    public static bool IsUnder(string root, string path)
    {
        var r = Path.GetFullPath(root).TrimEnd('\\') + "\\";
        return Path.GetFullPath(path).StartsWith(r, StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsWebUrl(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) && (u.Scheme == Uri.UriSchemeHttp || u.Scheme == Uri.UriSchemeHttps);

    /// <summary>
    /// 把網址或網域整理成純網域（去掉 http://、www.、*.、路徑與埠），中文網域轉成 ASCII；不是合法網域時回傳 null。
    /// 結果只含英數、連字號與點，可安全放進系統指令。
    /// </summary>
    public static string? Domain(string? text)
    {
        var s = (text ?? "").Trim();
        int i = s.IndexOf("://", StringComparison.Ordinal);
        if (i >= 0) s = s[(i + 3)..];
        s = s.Split('/', '?', '#', ':')[0].Trim('.');
        if (s.StartsWith("*.")) s = s[2..];
        try { s = new System.Globalization.IdnMapping().GetAscii(s).ToLowerInvariant(); }
        catch (ArgumentException) { return null; }
        if (s.StartsWith("www.")) s = s[4..];
        if (s.Length > 253 || System.Net.IPAddress.TryParse(s, out _)) return null;
        return System.Text.RegularExpressions.Regex.IsMatch(s, @"\A([a-z0-9]([a-z0-9-]*[a-z0-9])?\.)+[a-z0-9-]*[a-z][a-z0-9-]*\z") ? s : null;
    }

    static readonly string[] Executable = [".exe", ".bat", ".cmd", ".com", ".ps1", ".vbs", ".vbe", ".js", ".jse", ".wsf", ".wsh", ".msi", ".msp", ".scr", ".pif", ".lnk", ".reg", ".hta", ".cpl", ".jar"];
    public static bool IsExecutable(string fileName) => Executable.Contains(Path.GetExtension(fileName).ToLowerInvariant());
}

public static class Machine
{
    public static string Mac()
    {
        foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            if (ni.OperationalStatus == OperationalStatus.Up && ni.NetworkInterfaceType is NetworkInterfaceType.Ethernet or NetworkInterfaceType.Wireless80211 or NetworkInterfaceType.GigabitEthernet)
            {
                var m = ni.GetPhysicalAddress().ToString();
                if (m.Length == 12) return m;
            }
        return "";
    }
}

/// <summary>程式版本（教師端與學生端共用 Directory.Build.props 的同一個版本號）。</summary>
public static class AppVersion
{
    public static readonly string Text = typeof(AppVersion).Assembly.GetName().Version!.ToString(3);
}

/// <summary>測試或可攜式使用時，可用環境變數 ClassroomBroadcast_DataDir 指定資料夾。</summary>
public static class DataDir
{
    public static string? Override => Environment.GetEnvironmentVariable("ClassroomBroadcast_DataDir") is { Length: > 0 } d ? d : null;
}

/// <summary>學生端設定（存於 ProgramData，只有系統管理員/SYSTEM 可寫入、讀取）。</summary>
public sealed class StudentConfig
{
    public const int MaxPcName = 30;
    public static string? CleanPcName(string? name)
    {
        var n = (name ?? "").Trim();
        return n.Length is > 0 and <= MaxPcName && !n.Any(char.IsControl) ? n : null;
    }

    public string RoomCode { get; set; } = "ROOM1";
    /// <summary>選用；空白表示不使用配對金鑰（教師端也要空白）。</summary>
    public string PairingKey { get; set; } = "";
    /// <summary>自訂電腦名稱（空白則顯示 Windows 電腦名稱）。</summary>
    public string PcName { get; set; } = "";
    /// <summary>老師設定的改名密碼（只存雜湊）。</summary>
    public string NamePasswordSalt { get; set; } = "";
    public string NamePasswordHash { get; set; } = "";
    /// <summary>空白表示自動探索教師機。</summary>
    public string TeacherHost { get; set; } = "";
    public int ControlPort { get; set; } = Ports.Control;
    /// <summary>斷線超過此秒數自動解除鎖定與網路限制。</summary>
    public int UnlockAfterDisconnectSeconds { get; set; } = 60;

    public static string Dir => DataDir.Override ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "ClassroomBroadcast");
    public static string FilePath => Path.Combine(Dir, "student.json");
}
