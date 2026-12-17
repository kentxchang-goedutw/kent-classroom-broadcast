using System.Net;
using System.Net.Sockets;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ClassroomBroadcast.Media;
using ClassroomBroadcast.Shared;

namespace ClassroomBroadcast.Teacher;

/// <summary>
/// 教室控制中心：管理學生連線狀態、執行所有教師操作。介面（MainWindow）只呼叫這裡的方法。
/// </summary>
public sealed class Classroom
{
    public TeacherSettings Settings { get; }
    public StudentList Students { get; } = [];
    public Server Server { get; }
    public HttpHost Http { get; } = new();
    public Broadcaster Broadcaster { get; }
    readonly Dispatcher _ui;
    readonly CancellationTokenSource _cts = new();

    // 目前的課堂狀態（學生重新連線時補送）
    BroadcastStartData? _broadcast;
    HashSet<string>? _broadcastTargets;   // null = 全班
    string? _demoMachine;
    LockData? _lockData;
    MonitorStartData? _monitorWall;
    string? _focusMachine;
    string? _controlMachine;
    NetRestrictData _net = new(false, []);
    bool _usb;

    public bool MonitorOn => _monitorWall != null;
    public bool Broadcasting => _broadcast != null;
    public bool NetRestricted => _net.Enabled;
    public bool UsbBlocked => _usb;
    public bool AppsBlocked { get; private set; }
    public bool SitesBlocked { get; private set; }

    public event Action<StudentSession, byte[]>? Screenshot;
    public event Action<byte[]>? DemoFrame;
    public event Action<byte[]>? ControlFrame;
    public event Action? StateChanged;
    public event Action<string>? Status;

    public Classroom(Dispatcher ui)
    {
        _ui = ui;
        Settings = TeacherSettings.Load();
        Settings.Save();
        Server = new Server(() => Settings);
        Broadcaster = new Broadcaster(() => Viewers());
        Server.Connected += (h, ip, c) => _ui.InvokeAsync(() => OnConnected(h, ip, c));
        Server.Disconnected += (m, c) => _ui.InvokeAsync(() => OnDisconnected(m, c));
        Server.FrameReceived += OnFrame;
        Http.PrepareUpload = PrepareUpload;
        Http.FindHomework = (t, id) => Homework is { } hw && hw.Id == id && (t == IpadToken || Students.ToArray().Any(x => x.UploadToken == t)) ? hw : null;
        Http.UploadCompleted = (t, a, seat, student, name) => _ui.InvokeAsync(() => OnUploaded(t, a, seat, student, name));
        LoadSeats();
    }

    public async Task Start()
    {
        _ = Server.Run(_cts.Token);
        try { await Http.Start(Server.Certificate); }
        catch (Exception ex) { Log.Error("HTTPS 伺服器無法啟動", ex); Status?.Invoke("檔案伺服器無法啟動：" + ex.Message); }
    }

    public void Shutdown()
    {
        Broadcaster.Stop();
        _cts.Cancel();
        SaveSeats();
        Settings.Save();
    }

    // ===== 座位圖 =====
    void LoadSeats()
    {
        Students.Clear();
        foreach (var p in Settings.SeatMap)
            Students.Add(new StudentSession { Machine = p.Machine, X = p.X, Y = p.Y, Group = p.Group, Mac = p.Mac ?? "", PcName = p.PcName });
    }

    public void SaveSeats()
    {
        Settings.SeatMap = Students.Select(s => new SeatPos { Machine = s.Machine, X = s.X, Y = s.Y, Group = s.Group, Mac = s.Mac, PcName = s.PcName }).ToList();
        Settings.Save();
    }

    void PlaceNew(StudentSession s)
    {
        double tw = Settings.TileWidth + 16, th = Settings.TileWidth * 0.8 + 16;
        for (int i = 0; ; i++)
        {
            double x = 20 + (i % 8) * tw, y = 70 + (i / 8) * th;
            if (!Students.Any(o => o != s && Math.Abs(o.X - x) < tw / 2 && Math.Abs(o.Y - y) < th / 2)) { s.X = x; s.Y = y; return; }
        }
    }

    public void ArrangeGrid(int columns)
    {
        double tw = Settings.TileWidth + 16, th = Settings.TileWidth * 0.8 + 16;
        var ordered = Students.OrderBy(s => s.DisplayPc, StringComparer.CurrentCultureIgnoreCase).ToList();
        for (int i = 0; i < ordered.Count; i++) { ordered[i].X = 20 + (i % columns) * tw; ordered[i].Y = 70 + (i / columns) * th; }
        SaveSeats();
    }

    public void RemoveSeat(StudentSession s)
    {
        if (s.Online) return;
        Students.Remove(s);
        SaveSeats();
    }

    // ===== 連線事件 =====
    void OnConnected(HelloData h, string ip, FramedConnection conn)
    {
        var s = Students.Find(h.Machine);
        if (s == null)
        {
            s = new StudentSession { Machine = h.Machine, X = -1 };
            Students.Add(s);
            PlaceNew(s);
            SaveSeats();
        }
        var old = s.Conn;
        s.Conn = conn;
        old?.Close();
        s.Ip = ip; s.Mac = h.Mac; s.Version = h.Version; s.Online = true; s.LastSeen = DateTime.UtcNow;
        if (s.PcName != h.PcName) { s.PcName = h.PcName; SaveSeats(); }
        s.NeedKey = true;
        conn.MediaDropped += () => s.NeedKey = true;
        conn.Send(Msg.Create(T.Welcome, new WelcomeData(Ports.Http, s.UploadToken)));
        conn.Send(Msg.Create(T.NamePassword, new NamePasswordData(Settings.NamePasswordSalt, Settings.NamePasswordHash)));
        if (Homework != null) conn.Send(Msg.Create(T.Homework, Homework));
        if (s.Locked && _lockData != null) conn.Send(Msg.Create(T.Lock, _lockData));
        if (_broadcast != null && IsBroadcastTarget(s))
        {
            s.Viewing = true;
            conn.Send(Msg.Create(T.BroadcastStart, _broadcast));
            RequestKey();
        }
        if (_monitorWall != null) conn.Send(Msg.Create(T.MonitorStart, s.Machine == _focusMachine ? FocusMonitor : _monitorWall));
        if (_net.Enabled) conn.Send(Msg.Create(T.NetRestrict, _net));
        conn.Send(Msg.Create(T.SiteBlock, SiteBlock)); // 未啟用時送空清單，讓學生端清掉上次留下的封鎖
        if (AppsBlocked) conn.Send(Msg.Create(T.AppBlock, new AppBlockData(Settings.BlockedApps)));
        if (_usb) conn.Send(Msg.Create(T.UsbBlock, new UsbBlockData(true)));
        RefreshSubmitted();
        StateChanged?.Invoke();
    }

    void OnDisconnected(string machine, FramedConnection conn)
    {
        var s = Students.Find(machine);
        if (s == null || s.Conn != conn) return;
        s.Conn = null; s.Online = false; s.LoggedOnUser = false; s.Viewing = false;
        if (machine == _demoMachine) StopBroadcast();
        if (machine == _controlMachine) _controlMachine = null;
        StateChanged?.Invoke();
    }

    void OnFrame(string machine, FramedConnection conn, Frame f)
    {
        switch (f.Kind)
        {
            case FrameKind.DemoVideo:
                if (machine == _controlMachine) ControlFrame?.Invoke(f.Payload);
                if (machine != _demoMachine) return;
                if (Broadcaster.Distribute(Viewers(), f.Payload)) RequestDemoKey();
                DemoFrame?.Invoke(f.Payload);
                return;
            case FrameKind.Screenshot:
                var img = Decode(f.Payload);
                _ui.InvokeAsync(() =>
                {
                    var s = Students.Find(machine);
                    if (s == null || img == null) return;
                    s.Thumb = img;
                    Screenshot?.Invoke(s, f.Payload);
                });
                return;
            case FrameKind.Json:
                var m = f.AsMsg();
                if (m.Type == T.KeyFrameRequest)
                {
                    var v = Students.Find(machine);
                    if (v != null) v.NeedKey = true;
                    RequestKey();
                    return;
                }
                _ui.InvokeAsync(() => HandleMsg(machine, m));
                return;
        }
    }

    static BitmapImage? Decode(byte[] jpeg)
    {
        try
        {
            var b = new BitmapImage();
            b.BeginInit(); b.StreamSource = new MemoryStream(jpeg); b.CacheOption = BitmapCacheOption.OnLoad; b.EndInit();
            b.Freeze();
            return b;
        }
        catch { return null; }
    }

    void HandleMsg(string machine, Msg m)
    {
        var s = Students.Find(machine);
        if (s == null) return;
        s.LastSeen = DateTime.UtcNow;
        switch (m.Type)
        {
            case T.Heartbeat:
                var h = m.Get<HeartbeatData>();
                s.LoggedOnUser = h.LoggedOnUser; s.Foreground = h.ForegroundTitle;
                break;
            case T.DownloadProgress:
                var d = m.Get<DownloadProgressData>();
                s.Note = d.Error != null ? $"❌ 下載失敗：{d.Error}" : d.Done ? "✅ 檔案已收到" : $"下載中 {d.Percent}%";
                DownloadUpdated?.Invoke();
                break;
            case T.LockRestored:
                s.Note = "⚠️ 曾試圖關閉鎖定，已自動恢復";
                ClassLog.Add($"{s.Title} 試圖關閉鎖定程式，已自動恢復鎖定");
                Status?.Invoke($"⚠️ {s.Title} 試圖關閉鎖定程式，已自動恢復");
                break;
            case T.PcName:
                var pn = StudentConfig.CleanPcName(m.Get<PcNameData>().Name);
                if (pn != null && pn != s.PcName)
                {
                    ClassLog.Add($"{s.DisplayPc} 在學生端改名為「{pn}」");
                    s.PcName = pn; SaveSeats();
                }
                break;
            case T.Result:
                var r = m.Get<ResultData>();
                if (!r.Ok) Status?.Invoke($"{s.Title}：{r.Of} 失敗（{r.Error}）");
                break;
        }
    }

    public event Action? DownloadUpdated;

    // ===== 對象 =====
    public List<StudentSession> Targets()
    {
        var sel = Students.Where(s => s.Selected).ToList();
        return (sel.Count > 0 ? sel : Students.ToList()).Where(s => s.Online).ToList();
    }

    public string TargetLabel()
    {
        int sel = Students.Count(s => s.Selected);
        return sel > 0 ? $"選取的 {sel} 台" : "全班";
    }

    void SendTo(IEnumerable<StudentSession> list, Msg m) { foreach (var s in list) s.Send(m); }

    IEnumerable<StudentSession> Viewers() => Students.ToArray().Where(s => s.Viewing && s.Conn != null && s.Machine != _demoMachine);

    bool IsBroadcastTarget(StudentSession s) => s.Machine != _demoMachine && (_broadcastTargets == null || _broadcastTargets.Contains(s.Machine));

    void RequestKey() { if (_demoMachine != null) RequestDemoKey(); else Broadcaster.ForceKey(); }

    DateTime _lastDemoKey;
    void RequestDemoKey()
    {
        if ((DateTime.UtcNow - _lastDemoKey).TotalMilliseconds < 500) return;
        _lastDemoKey = DateTime.UtcNow;
        Students.ToArray().FirstOrDefault(s => s.Machine == _demoMachine)?.Send(Msg.Create(T.KeyFrameRequest));
    }

    // ===== 廣播 =====
    public void StartBroadcast(BroadcastMode mode, MonitorInfo monitor, IntPtr window, string windowTitle)
    {
        StopBroadcast();
        var targets = Targets();
        _broadcastTargets = Students.Any(s => s.Selected) ? targets.Select(s => s.Machine).ToHashSet() : null;
        _broadcast = new BroadcastStartData(mode, monitor.Bounds.Width, monitor.Bounds.Height, Settings.Fps, Settings.BroadcastAudio || Settings.BroadcastMic,
            window != IntPtr.Zero ? $"老師廣播：{windowTitle}" : "老師廣播中");
        foreach (var s in targets) { s.Viewing = true; s.NeedKey = true; s.Send(Msg.Create(T.BroadcastStart, _broadcast)); }
        Broadcaster.Start(monitor, window, Settings.Fps, Settings.BroadcastAudio, Settings.BroadcastMic);
        ClassLog.Add($"開始廣播（{(mode == BroadcastMode.FullScreen ? "全螢幕" : "視窗")}，{TargetLabel()}，每秒 {Settings.Fps} 張）");
        StateChanged?.Invoke();
    }

    public void StartDemo(StudentSession student, BroadcastMode mode)
    {
        StopBroadcast();
        _demoMachine = student.Machine;
        _broadcastTargets = null;
        _broadcast = new BroadcastStartData(mode, 0, 0, 10, false, $"同學示範：{student.Title}");
        foreach (var s in Students.Where(s => s.Online && s.Machine != student.Machine))
        {
            s.Viewing = true; s.NeedKey = true;
            s.Send(Msg.Create(T.BroadcastStart, _broadcast));
        }
        student.Send(Msg.Create(T.DemoStart));
        ClassLog.Add($"學生示範（{(mode == BroadcastMode.FullScreen ? "全螢幕" : "視窗")}）：{student.Title}");
        StateChanged?.Invoke();
    }

    public void StopBroadcast()
    {
        Broadcaster.Stop();
        if (_demoMachine != null) Students.Find(_demoMachine)?.Send(Msg.Create(T.DemoStop));
        bool was = _broadcast != null;
        foreach (var s in Students.Where(s => s.Viewing)) { s.Viewing = false; s.Send(Msg.Create(T.BroadcastStop)); }
        _broadcast = null; _broadcastTargets = null; _demoMachine = null;
        if (was) ClassLog.Add("停止廣播");
        StateChanged?.Invoke();
    }

    public string? DemoStudent => _demoMachine == null ? null : Students.Find(_demoMachine)?.Title;

    // ===== 鎖定 =====
    public void Lock()
    {
        byte[]? img = null;
        if (Settings.LockImagePath is { Length: > 0 } p && File.Exists(p) && new FileInfo(p).Length < 5 * 1024 * 1024) img = File.ReadAllBytes(p);
        _lockData = new LockData(Settings.LockText, img);
        var t = Targets();
        foreach (var s in t) { s.Locked = true; s.Send(Msg.Create(T.Lock, _lockData)); }
        ClassLog.Add($"鎖定 {TargetLabel()}");
    }

    public void Unlock()
    {
        var t = Targets();
        foreach (var s in t) { s.Locked = false; s.Note = null; s.Send(Msg.Create(T.Unlock)); }
        ClassLog.Add($"解除鎖定 {TargetLabel()}");
    }

    // ===== 監看 =====
    MonitorStartData FocusMonitor => new(1000, 1280, 75);

    public void SetMonitor(bool on)
    {
        _monitorWall = on ? new MonitorStartData(Settings.MonitorIntervalSec * 1000, Settings.ThumbWidth, 60) : null;
        foreach (var s in Students.Where(s => s.Online))
            s.Send(on ? Msg.Create(T.MonitorStart, s.Machine == _focusMachine ? FocusMonitor : _monitorWall) : Msg.Create(T.MonitorStop));
        if (!on) foreach (var s in Students) s.Thumb = null;
        StateChanged?.Invoke();
    }

    /// <summary>放大監看某台：該台改為每秒一張較清楚的截圖。</summary>
    public void Focus(StudentSession? s)
    {
        var prev = _focusMachine == null ? null : Students.Find(_focusMachine);
        _focusMachine = s?.Machine;
        if (prev != null && prev != s) prev.Send(_monitorWall != null ? Msg.Create(T.MonitorStart, _monitorWall) : Msg.Create(T.MonitorStop));
        s?.Send(Msg.Create(T.MonitorStart, FocusMonitor));
    }

    // ===== 遠端操作 =====
    public bool IsControlling(StudentSession s) => _controlMachine == s.Machine;

    /// <summary>開始操作某台電腦；無法操作時回傳原因。</summary>
    public string? StartControl(StudentSession s)
    {
        if (!s.Online) return "這台電腦目前離線。";
        if (!s.LoggedOnUser) return "這台電腦還沒有人登入 Windows，無法操作。";
        if (s.Locked) return "這台電腦目前鎖定中，請先解鎖再操作。";
        if (s.Viewing && _broadcast?.Mode == BroadcastMode.FullScreen) return "這台電腦正在接收全螢幕廣播，請先停止廣播再操作。";
        StopControl();
        _controlMachine = s.Machine;
        StateChanged?.Invoke();
        s.Send(Msg.Create(T.ControlStart));
        ClassLog.Add($"開始遠端操作：{s.Title}");
        return null;
    }

    public void StopControl()
    {
        if (_controlMachine == null) return;
        var s = Students.Find(_controlMachine);
        _controlMachine = null;
        s?.Send(Msg.Create(T.ControlStop));
        ClassLog.Add($"結束遠端操作：{s?.Title}");
        StateChanged?.Invoke();
    }

    // ===== 派送 =====
    public List<StudentSession> SendFiles(IReadOnlyList<string> files, bool openAfter)
    {
        var t = Targets();
        foreach (var f in files)
        {
            var (id, url) = Http.Publish(f);
            var d = new DownloadData(id, Path.GetFileName(f), new FileInfo(f).Length, url, openAfter);
            foreach (var s in t) { s.Note = "等待下載"; s.Send(Msg.Create(T.Download, d)); }
        }
        ClassLog.Add($"派送檔案給 {TargetLabel()}：{string.Join("、", files.Select(Path.GetFileName))}");
        return t;
    }

    public void SendUrl(string url)
    {
        SendTo(Targets(), Msg.Create(T.OpenUrl, new OpenUrlData(url)));
        ClassLog.Add($"派送網址給 {TargetLabel()}：{url}");
    }

    public void RunProgram(string path, string? args)
    {
        SendTo(Targets(), Msg.Create(T.RunProgram, new RunProgramData(path, args)));
        ClassLog.Add($"遠端執行程式（{TargetLabel()}）：{path} {args}");
    }

    public void ClearFiles()
    {
        SendTo(Targets(), Msg.Create(T.ClearFiles));
        ClassLog.Add($"清除 {TargetLabel()} 的「上課資料」資料夾");
    }

    // ===== 文字 =====
    public void SendMarquee(MarqueeData d)
    {
        SendTo(Targets(), Msg.Create(T.Marquee, d));
        ClassLog.Add($"跑馬燈（{TargetLabel()}）：{d.Text}");
    }

    public void StopMarquee() => SendTo(Students.Where(s => s.Online), Msg.Create(T.MarqueeStop));

    public void SendMessage(string text)
    {
        SendTo(Targets(), Msg.Create(T.Message, new MessageData(Guid.NewGuid().ToString("N"), Settings.TeacherName, DateTime.UtcNow, text)));
        ClassLog.Add($"訊息窗（{TargetLabel()}）：{text}");
    }

    public void SendMessageTo(StudentSession s, string text) =>
        s.Send(Msg.Create(T.Message, new MessageData(Guid.NewGuid().ToString("N"), Settings.TeacherName, DateTime.UtcNow, text)));

    // ===== 收作業 =====
    public HomeworkData? Homework { get; private set; }
    /// <summary>這次收作業已交的電腦 → 檔名清單。</summary>
    readonly Dictionary<string, List<string>> _submitted = [];
    public int SubmittedCount => _submitted.Count;
    /// <summary>教師端顯示的 iPad QR Code 用；不屬於任何一台學生電腦。</summary>
    public string IpadToken { get; private set; } = "";
    readonly HashSet<string> _ipadSubmitted = [];
    /// <summary>掃教師端 QR Code 交作業的人數（依座號姓名）。</summary>
    public int IpadSubmittedCount => _ipadSubmitted.Count;

    public void StartHomework(string title)
    {
        Homework = new HomeworkData(Guid.NewGuid().ToString("N")[..10], title, HttpHost.MaxSendBytes);
        IpadToken = Auth.NewToken();
        _submitted.Clear();
        _ipadSubmitted.Clear();
        SendTo(Students.Where(s => s.Online), Msg.Create(T.Homework, Homework));
        ClassLog.Add($"開始收作業：{title}");
        RefreshSubmitted();
    }

    public void StopHomework()
    {
        if (Homework == null) return;
        ClassLog.Add($"停止收作業：{Homework.Title}（{_submitted.Count} 台已交{(_ipadSubmitted.Count > 0 ? $"，另有 iPad {_ipadSubmitted.Count} 人" : "")}）");
        Homework = null;
        SendTo(Students.Where(s => s.Online), Msg.Create(T.HomeworkStop));
        RefreshSubmitted();
    }

    public string HomeworkFolder(string title) => Path.Combine(Settings.HomeworkRoot, SafeName.File(title, "作業"));

    void RefreshSubmitted()
    {
        foreach (var s in Students) s.Submitted = _submitted.ContainsKey(s.Machine);
        StateChanged?.Invoke();
    }

    (string?, string?) PrepareUpload(string token, string homeworkId, string seat, string student, string name, long length, bool ipad)
    {
        if (token != IpadToken && !Students.ToArray().Any(x => x.UploadToken == token)) return (null, "身分驗證失敗，請重新連線");
        var hw = Homework;
        if (hw == null || hw.Id != homeworkId) return (null, "老師已停止收作業");
        seat = seat.Trim(); student = student.Trim();
        if (seat.Length is 0 or > 10 || student.Length is 0 or > 20) return (null, "請輸入座號和姓名");
        if (length < 0 || length > hw.MaxBytes) return (null, $"檔案超過 {hw.MaxBytes / 1024 / 1024} MB");
        var folder = HomeworkFolder(hw.Title);
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, $"{SafeName.File(seat)}_{SafeName.File(student, "")}_{SafeName.File(name)}");
        if (!SafeName.IsUnder(folder, path)) return (null, "檔名不正確");
        if (ipad)
        {
            // iPad 拍的照片常常都叫 image.jpg，同名時加上編號，不當成重交
            var first = path;
            for (int i = 2; File.Exists(path) || File.Exists(path + ".uploading"); i++)
                path = Path.Combine(folder, $"{Path.GetFileNameWithoutExtension(first)} ({i}){Path.GetExtension(first)}");
        }
        else if (File.Exists(path))
        {
            // 同一位學生重交同名檔案：舊檔移到「_舊版」
            var old = Path.Combine(folder, "_舊版");
            Directory.CreateDirectory(old);
            File.Move(path, Path.Combine(old, $"{Path.GetFileNameWithoutExtension(path)}_{File.GetLastWriteTime(path):yyyyMMdd-HHmmss}{Path.GetExtension(path)}"), true);
        }
        return (path, null);
    }

    void OnUploaded(string token, string homeworkId, string seat, string student, string savedName)
    {
        if (Homework?.Id != homeworkId) return;
        if (token == IpadToken)
        {
            _ipadSubmitted.Add($"{seat.Trim()} {student.Trim()}");
            ClassLog.Add($"iPad {seat.Trim()} {student.Trim()} 繳交作業「{Homework.Title}」：{savedName}");
            StateChanged?.Invoke();
            return;
        }
        var s = Students.FirstOrDefault(x => x.UploadToken == token);
        if (s == null) return;
        if (!_submitted.TryGetValue(s.Machine, out var list)) _submitted[s.Machine] = list = [];
        if (!list.Contains(savedName)) list.Add(savedName);
        s.Seat = seat.Trim(); s.Name = student.Trim();
        ClassLog.Add($"{s.Title} 繳交作業「{Homework.Title}」：{savedName}");
        RefreshSubmitted();
    }

    public int BackupHomework()
    {
        if (string.IsNullOrWhiteSpace(Settings.BackupPath)) throw new InvalidOperationException("請先在設定中指定備份位置（例如學校 NAS 的共用資料夾）");
        int n = 0;
        var src = Settings.HomeworkRoot;
        if (!Directory.Exists(src)) return 0;
        foreach (var f in Directory.GetFiles(src, "*", SearchOption.AllDirectories))
        {
            var dst = Path.Combine(Settings.BackupPath, Path.GetRelativePath(src, f));
            if (File.Exists(dst) && File.GetLastWriteTimeUtc(dst) >= File.GetLastWriteTimeUtc(f)) continue;
            Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
            File.Copy(f, dst, true);
            n++;
        }
        ClassLog.Add($"作業備份到 {Settings.BackupPath}：{n} 個檔案");
        return n;
    }

    // ===== 互動 =====
    public void StartTimer(int seconds, string label)
    {
        SendTo(Targets(), Msg.Create(T.Timer, new TimerData(seconds, label)));
        ClassLog.Add($"倒數計時 {seconds / 60} 分 {seconds % 60} 秒：{label}");
    }

    public void StopTimer() => SendTo(Students.Where(s => s.Online), Msg.Create(T.TimerStop));

    // ===== 系統 =====
    public void Power(PowerAction a)
    {
        var t = Targets();
        SendTo(t, Msg.Create(T.Power, new PowerData(a)));
        ClassLog.Add($"{a switch { PowerAction.Shutdown => "關機", PowerAction.Restart => "重新開機", _ => "登出" }}：{TargetLabel()}");
    }

    /// <summary>Wake-on-LAN 開機（學生機需在 BIOS 啟用網路喚醒）。</summary>
    public int WakeOnLan()
    {
        var list = Students.Where(s => s.Selected || !Students.Any(x => x.Selected)).Where(s => !s.Online && s.Mac.Length == 12).ToList();
        using var udp = new UdpClient { EnableBroadcast = true };
        foreach (var s in list)
        {
            var mac = Convert.FromHexString(s.Mac);
            var packet = new byte[102];
            for (int i = 0; i < 6; i++) packet[i] = 0xFF;
            for (int i = 1; i <= 16; i++) Array.Copy(mac, 0, packet, i * 6, 6);
            udp.Send(packet, packet.Length, new IPEndPoint(IPAddress.Broadcast, 9));
        }
        ClassLog.Add($"網路喚醒開機：{list.Count} 台");
        return list.Count;
    }

    public void SetNetRestrict(bool on)
    {
        _net = new NetRestrictData(on, Settings.AllowHosts);
        SendTo(Students.Where(s => s.Online), Msg.Create(T.NetRestrict, _net));
        ClassLog.Add(on ? $"限制上網（白名單：{string.Join("、", Settings.AllowHosts)}）" : "解除上網限制");
        StateChanged?.Invoke();
    }

    SiteBlockData SiteBlock => new(SitesBlocked ? Settings.BlockedHosts : []);

    public void SetSiteBlock(bool on)
    {
        SitesBlocked = on;
        SendTo(Students.Where(s => s.Online), Msg.Create(T.SiteBlock, SiteBlock));
        ClassLog.Add(on ? $"禁止網站：{string.Join("、", Settings.BlockedHosts)}" : "解除網站封鎖");
        StateChanged?.Invoke();
    }

    public void SetAppBlock(bool on)
    {
        AppsBlocked = on;
        SendTo(Students.Where(s => s.Online), Msg.Create(T.AppBlock, new AppBlockData(on ? Settings.BlockedApps : [])));
        ClassLog.Add(on ? $"禁止程式：{string.Join("、", Settings.BlockedApps)}" : "解除程式限制");
        StateChanged?.Invoke();
    }

    /// <summary>自動更新：把新版學生端壓縮檔派送給所有在線的學生端服務。</summary>
    public int PushUpdate(string zipPath)
    {
        var (_, url) = Http.Publish(zipPath);
        var list = Students.Where(s => s.Online).ToList();
        SendTo(list, Msg.Create(T.Update, new UpdateData(url, Path.GetFileNameWithoutExtension(zipPath))));
        ClassLog.Add($"更新學生端程式：{Path.GetFileName(zipPath)}（{list.Count} 台）");
        return list.Count;
    }

    /// <summary>教師端修改某台電腦的名稱（存到該台學生端）。</summary>
    public void SetPcName(StudentSession s, string name)
    {
        ClassLog.Add($"{s.DisplayPc} 改名為「{name}」");
        s.PcName = name;
        s.Send(Msg.Create(T.PcName, new PcNameData(name)));
        SaveSeats();
    }

    /// <summary>設定學生端改電腦名稱的密碼；空白表示停用學生端改名。立即下發給在線的學生端。</summary>
    public void SetNamePassword(string password)
    {
        if (password.Length == 0) { Settings.NamePasswordSalt = ""; Settings.NamePasswordHash = ""; }
        else
        {
            Settings.NamePasswordSalt = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16));
            Settings.NamePasswordHash = Auth.PasswordHash(password, Settings.NamePasswordSalt);
        }
        Settings.Save();
        SendTo(Students.Where(x => x.Online), Msg.Create(T.NamePassword, new NamePasswordData(Settings.NamePasswordSalt, Settings.NamePasswordHash)));
    }

    public void SetUsb(bool blocked)
    {
        _usb = blocked;
        SendTo(Students.Where(s => s.Online), Msg.Create(T.UsbBlock, new UsbBlockData(blocked)));
        ClassLog.Add(blocked ? "停用 USB 隨身碟" : "恢復 USB 隨身碟");
        StateChanged?.Invoke();
    }
}
