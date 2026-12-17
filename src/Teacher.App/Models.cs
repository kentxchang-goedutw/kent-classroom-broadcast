using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Media;
using ClassroomBroadcast.Shared;

namespace ClassroomBroadcast.Teacher;

public sealed class SeatPos { public string Machine { get; set; } = ""; public double X { get; set; } public double Y { get; set; } public string? Group { get; set; } public string? Mac { get; set; } public string? PcName { get; set; } }

/// <summary>教師端設定（存於 %AppData%\ClassroomBroadcast\teacher.json）。</summary>
public sealed class TeacherSettings
{
    public string RoomCode { get; set; } = "ROOM1";
    /// <summary>選用；空白表示不使用配對金鑰（只要教室代碼相同即可連線）。</summary>
    public string PairingKey { get; set; } = "";
    /// <summary>學生端改電腦名稱用的密碼（只存雜湊）。</summary>
    public string NamePasswordSalt { get; set; } = "";
    public string NamePasswordHash { get; set; } = "";
    public string TeacherName { get; set; } = "老師";
    public string HomeworkRoot { get; set; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "作業收集");
    public string BackupPath { get; set; } = "";
    public int Fps { get; set; } = 10;
    public bool BroadcastAudio { get; set; }
    public bool BroadcastMic { get; set; }
    public int MonitorIntervalSec { get; set; } = 3;
    public int ThumbWidth { get; set; } = 320;
    public double TileWidth { get; set; } = 170;
    public string LockText { get; set; } = "請注意老師";
    public string? LockImagePath { get; set; }
    public List<string> SavedUrls { get; set; } = [];
    public List<string> SavedPrograms { get; set; } = [];
    public List<string> BlockedApps { get; set; } = [];
    /// <summary>已經自動加入過的預設黑名單程式（每個只加一次，老師刪掉後不再加回）。</summary>
    public List<string> AddedDefaults { get; set; } = [];
    /// <summary>1.1.2～1.2.1 版的紀錄方式，只用來轉換舊設定。</summary>
    public bool TaskmgrAdded { get; set; }

    /// <summary>預設禁止的程式：學生可能用來關閉或移除學生端的工具。</summary>
    static readonly string[] DefaultBlockedApps =
    [
        "Taskmgr.exe", "SystemSettings.exe", "control.exe",          // 工作管理員、設定、控制台
        "Uninstall.exe", "cb-uninstall-*.exe",                       // 學生端的移除程式（執行時會複製成後者）
        "cmd.exe", "powershell.exe", "powershell_ise.exe", "pwsh.exe", "WindowsTerminal.exe", // 命令列
        "mmc.exe", "msconfig.exe", "regedit.exe",                    // 服務、系統設定、登錄編輯程式
    ];
    public List<string> AllowHosts { get; set; } = [];
    public List<string> BlockedHosts { get; set; } = [];
    public string MarqueeColor { get; set; } = "#E0457B";
    public double MarqueeSize { get; set; } = 72;
    public int MarqueeRepeat { get; set; } = 3;
    public MarqueePosition MarqueePosition { get; set; } = MarqueePosition.Middle;
    /// <summary>座位圖。</summary>
    public List<SeatPos> SeatMap { get; set; } = [];

    public static string Dir => DataDir.Override ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ClassroomBroadcast");
    public static string FilePath => Path.Combine(Dir, "teacher.json");
    public static TeacherSettings Load()
    {
        var s = JsonFile.Load<TeacherSettings>(FilePath);
        if (s.TaskmgrAdded && s.AddedDefaults.Count == 0) s.AddedDefaults.Add("Taskmgr.exe");
        foreach (var app in DefaultBlockedApps.Except(s.AddedDefaults).ToList())
        {
            var name = Path.GetFileNameWithoutExtension(app);
            if (!s.BlockedApps.Any(a => Path.GetFileNameWithoutExtension(a).Equals(name, StringComparison.OrdinalIgnoreCase))) s.BlockedApps.Add(app);
            s.AddedDefaults.Add(app);
        }
        return s;
    }
    public void Save() => JsonFile.Save(FilePath, this);
}

/// <summary>一台學生電腦（座位圖上的一格）。</summary>
public sealed class StudentSession : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    void Set<TV>(ref TV field, TV v, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<TV>.Default.Equals(field, v)) return;
        field = v;
        PropertyChanged?.Invoke(this, new(name));
        if (name is not (nameof(Title) or nameof(StateBrush) or nameof(Badges) or nameof(Tip) or nameof(DisplayPc) or nameof(StudentLabel)))
        {
            PropertyChanged?.Invoke(this, new(nameof(Title)));
            PropertyChanged?.Invoke(this, new(nameof(StateBrush)));
            PropertyChanged?.Invoke(this, new(nameof(Badges)));
            PropertyChanged?.Invoke(this, new(nameof(Tip)));
            PropertyChanged?.Invoke(this, new(nameof(DisplayPc)));
            PropertyChanged?.Invoke(this, new(nameof(StudentLabel)));
        }
    }

    public string Machine { get; init; } = "";
    public string Ip { get => _ip; set => Set(ref _ip, value); } string _ip = "";
    public string Mac { get => _mac; set => Set(ref _mac, value); } string _mac = "";
    /// <summary>學生端程式版本（1.2.1 以前的學生端一律回報 1.0）。</summary>
    public string Version { get => _ver; set => Set(ref _ver, value); } string _ver = "";
    /// <summary>最近一次在這台電腦交作業的學生（交作業時輸入）。</summary>
    public string? Seat { get => _seat; set => Set(ref _seat, value); } string? _seat;
    public string? Name { get => _name; set => Set(ref _name, value); } string? _name;
    /// <summary>自訂電腦名稱（學生端設定檔中的名稱）。</summary>
    public string? PcName { get => _pcName; set => Set(ref _pcName, value); } string? _pcName;
    public bool Online { get => _online; set => Set(ref _online, value); } bool _online;
    public bool LoggedOnUser { get => _logged; set => Set(ref _logged, value); } bool _logged;
    public bool Locked { get => _locked; set => Set(ref _locked, value); } bool _locked;
    public bool Submitted { get => _sub; set => Set(ref _sub, value); } bool _sub;
    public bool Selected { get => _sel; set => Set(ref _sel, value); } bool _sel;
    public string? Foreground { get => _fg; set => Set(ref _fg, value); } string? _fg;
    public string? Note { get => _note; set => Set(ref _note, value); } string? _note;
    public string? Group { get => _group; set => Set(ref _group, value); } string? _group;
    public ImageSource? Thumb { get => _thumb; set => Set(ref _thumb, value); } ImageSource? _thumb;
    public double X { get => _x; set => Set(ref _x, value); } double _x;
    public double Y { get => _y; set => Set(ref _y, value); } double _y;

    public string DisplayPc => PcName is { Length: > 0 } p ? p : Machine;
    public string StudentLabel => Seat != null ? $"{Seat} 號 {Name}" : "";
    public string Title => Seat != null ? $"{DisplayPc}（{Seat} {Name}）" : DisplayPc;
    public string Badges => (Online ? "" : "離線 ") + (Online && !LoggedOnUser ? "未登入桌面 " : "") + (Locked ? "🔒" : "") + (Submitted ? "✔" : "");
    public string Tip => $"電腦：{DisplayPc}{(DisplayPc != Machine ? $"（{Machine}）" : "")}\nIP：{Ip}\n{(Online ? $"學生端版本：{(Version == "1.0" ? "1.2.1 或更舊" : Version)}{(Version != AppVersion.Text ? "（和教師端不同，請更新）" : "")}\n" : "")}{(Foreground is { Length: > 0 } f ? "目前視窗：" + f + "\n" : "")}{Note}";

    public Brush StateBrush => Brush(!Online ? "Gray" : Locked ? "Pink" : Submitted ? "Lavender" : "Mint");
    static Brush Brush(string key) => (Brush)System.Windows.Application.Current.Resources[key];

    // ===== 連線狀態（非介面） =====
    internal FramedConnection? Conn;
    internal string UploadToken = Auth.NewToken();
    /// <summary>此學生正在接收廣播，且需要從下一個關鍵幀開始。</summary>
    internal volatile bool NeedKey = true;
    internal volatile bool Viewing;
    internal DateTime LastSeen;

    public void Send(Msg m) => Conn?.Send(m);
}

public sealed class StudentList : ObservableCollection<StudentSession>
{
    public StudentSession? Find(string machine) => this.FirstOrDefault(s => s.Machine.Equals(machine, StringComparison.OrdinalIgnoreCase));
}
