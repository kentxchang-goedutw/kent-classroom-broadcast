using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using ClassroomBroadcast.Media;
using ClassroomBroadcast.Shared;

namespace ClassroomBroadcast.Teacher;

public partial class MainWindow : Window
{
    readonly Classroom _room;
    MonitorInfo _monitor = Native.Monitors()[0];
    readonly DispatcherTimer _refresh = new() { Interval = TimeSpan.FromSeconds(1) };
    DemoWindow? _demoWindow;
    AnnotateWindow? _annotate;

    public MainWindow()
    {
        InitializeComponent();
        Title += $" v{AppVersion.Text}";
        _room = new Classroom(Dispatcher);
        Seats.ItemsSource = _room.Students;
        _room.Status += s => Dispatcher.InvokeAsync(() => SetStatus(s));
        _room.StateChanged += () => Dispatcher.InvokeAsync(UpdatePanel);
        _room.DemoFrame += p => _demoWindow?.Enqueue(p);
        _room.Broadcaster.StatsChanged += () => Dispatcher.InvokeAsync(UpdatePanel);
        _refresh.Tick += (_, _) => UpdatePanel();
        Loaded += async (_, _) =>
        {
            await _room.Start();
            UpdatePanel();
            _refresh.Start();
            SetStatus($"準備就緒。教室代碼 {_room.Settings.RoomCode}，等待學生連線…" +
                (_hotkeyFailed.Count > 0 ? $"（快捷鍵 {string.Join("、", _hotkeyFailed)} 已被其他程式使用）" : ""));
        };
        SourceInitialized += (_, _) => RegisterHotkeys();
        Closing += (_, e) =>
        {
            if (MessageBox.Show(this, "確定要關閉教師端程式嗎？\n廣播會停止；學生的鎖定會在斷線一段時間後自動解除。", "關閉", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            { e.Cancel = true; return; }
            _room.StopBroadcast();
            _room.Shutdown();
        };
    }

    void SetStatus(string s) => StatusText.Text = $"{DateTime.Now:HH:mm:ss}  {s}";

    void UpdatePanel()
    {
        var st = _room.Students;
        CountsText.Text = $"在線 {st.Count(s => s.Online)} / {st.Count} 台" +
            (st.Count(s => s.Online && s.Version != AppVersion.Text) is > 0 and var old ? $"\n⚠ {old} 台學生端版本和教師端（v{AppVersion.Text}）不同，請更新學生端程式" : "");
        int sel = st.Count(s => s.Selected);
        SelectionText.Text = sel > 0 ? $"已選取 {sel} 台：指令只對選取的電腦生效" : "未選取：指令對全班生效";
        var hw = _room.Homework;
        HomeworkText.Text = hw == null ? "（目前沒有收作業）" : $"📥 收作業中：{hw.Title}\n已交 {_room.SubmittedCount} 台，未交 {st.Count(s => s.Online && !s.Submitted)} 台" +
            (_room.IpadSubmittedCount > 0 ? $"\n另有 iPad 已交 {_room.IpadSubmittedCount} 人（未對應座位）" : "");
        var b = _room.Broadcaster;
        BroadcastStatus.Text =
            (_room.DemoStudent != null ? $"示範中：{_room.DemoStudent}　" :
             _room.Broadcasting ? $"📺 廣播中 {b.Resolution} 每秒 {b.CurrentFps}/{b.TargetFps} 張　" : "") +
            (_room.MonitorOn ? "👀 監看中　" : "") + (_room.NetRestricted ? "🌐 限制上網　" : "") + (_room.SitesBlocked ? "⛔ 網站黑名單　" : "") +
            (_room.AppsBlocked ? "🚫 程式限制　" : "") + (_room.UsbBlocked ? "💾 USB 停用" : "");
        UpdateGroups();
    }

    // ===== 快捷鍵（全系統有效：老師正在操作簡報或其他程式時也能用） =====
    readonly List<string> _hotkeyFailed = [];
    List<(Key Key, string Name, Action Run)> _hotkeys = [];

    void RegisterHotkeys()
    {
        _hotkeys =
        [
            (Key.B, "全螢幕廣播", () => StartBroadcast(BroadcastMode.FullScreen, IntPtr.Zero, "")),
            (Key.W, "視窗廣播", () => StartBroadcast(BroadcastMode.Window, IntPtr.Zero, "")),
            (Key.S, "停止廣播／示範", StopBroadcast),
            (Key.L, "鎖定", () => Lock_Click(this, new())),
            (Key.U, "解鎖", () => Unlock_Click(this, new())),
            (Key.M, "開啟／關閉縮圖監看", () => SetMonitor(!_room.MonitorOn)),
            (Key.D, "開啟／結束螢幕註記", ToggleAnnotate),
        ];
        var h = new System.Windows.Interop.WindowInteropHelper(this).Handle;
        System.Windows.Interop.HwndSource.FromHwnd(h)!.AddHook((IntPtr _, int msg, IntPtr w, IntPtr _, ref bool handled) =>
        {
            if (msg == 0x0312 /*WM_HOTKEY*/ && (int)w >= 0 && (int)w < _hotkeys.Count) { handled = true; _hotkeys[(int)w].Run(); }
            return IntPtr.Zero;
        });
        for (int i = 0; i < _hotkeys.Count; i++)
            if (!RegisterHotKey(h, i, 0x4003 /*NOREPEAT | CONTROL | ALT*/, (uint)KeyInterop.VirtualKeyFromKey(_hotkeys[i].Key)))
                _hotkeyFailed.Add(KeyText(_hotkeys[i].Key));
    }

    static string KeyText(Key k) => $"Ctrl+Alt+{k}";

    void ShowHotkeys() => MessageBox.Show(this,
        string.Join("\n", _hotkeys.Select(k => $"{KeyText(k.Key)}　{k.Name}{(_hotkeyFailed.Contains(KeyText(k.Key)) ? "（已被其他程式使用，無效）" : "")}")) +
        "\n\n在其他程式（例如簡報）中也能使用。\n和按鈕相同：有選取電腦時只對選取的電腦生效，否則對全班生效。", "快捷鍵一覽");

    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool RegisterHotKey(IntPtr h, int id, uint modifiers, uint vk);

    // ===== 選取 / 分組 =====
    void SelectAll_Click(object sender, RoutedEventArgs e) { foreach (var s in _room.Students) s.Selected = true; UpdatePanel(); }
    void SelectNone_Click(object sender, RoutedEventArgs e) { foreach (var s in _room.Students) s.Selected = false; UpdatePanel(); }

    string _groupsKey = "";
    void UpdateGroups()
    {
        var groups = _room.Students.Where(s => !string.IsNullOrEmpty(s.Group)).Select(s => s.Group!).Distinct().OrderBy(g => g).ToList();
        var key = string.Join("|", groups);
        if (key == _groupsKey) return;
        _groupsKey = key;
        GroupPanel.Children.Clear();
        if (groups.Count == 0) GroupPanel.Children.Add(Ui.Text("（右鍵點學生可設定分組）", 12, color: "InkSoft"));
        foreach (var g in groups)
        {
            var b = new Button { Content = $"選取 {g}", Background = Ui.B("Blue"), Padding = new Thickness(10, 4, 10, 4), HorizontalAlignment = HorizontalAlignment.Left };
            b.Click += (_, _) =>
            {
                foreach (var s in _room.Students) s.Selected = s.Group == g;
                UpdatePanel();
            };
            GroupPanel.Children.Add(b);
        }
    }

    // ===== 座位圖操作 =====
    Point _dragStart;
    StudentSession? _dragging;
    bool _moved;

    void SeatArea_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource == SeatArea || e.OriginalSource is Canvas) SelectNone_Click(sender, e);
    }

    void Tile_MouseDown(object sender, MouseButtonEventArgs e)
    {
        var s = (StudentSession)((FrameworkElement)sender).DataContext;
        if (e.ClickCount == 2) { OpenMonitor(s); e.Handled = true; return; }
        _dragging = s; _moved = false;
        _dragStart = e.GetPosition(SeatArea);
        ((UIElement)sender).CaptureMouse();
        e.Handled = true;
    }

    void Tile_MouseMove(object sender, MouseEventArgs e)
    {
        if (_dragging == null || EditSeats.IsChecked != true || e.LeftButton != MouseButtonState.Pressed) return;
        var p = e.GetPosition(SeatArea);
        var d = p - _dragStart;
        if (!_moved && Math.Abs(d.X) + Math.Abs(d.Y) < 4) return;
        _moved = true;
        _dragging.X = Math.Max(0, _dragging.X + d.X);
        _dragging.Y = Math.Max(60, _dragging.Y + d.Y);
        _dragStart = p;
    }

    void Tile_MouseUp(object sender, MouseButtonEventArgs e)
    {
        ((UIElement)sender).ReleaseMouseCapture();
        var s = _dragging;
        _dragging = null;
        if (s == null) return;
        if (_moved) { _room.SaveSeats(); return; }
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) s.Selected = !s.Selected;
        else
        {
            bool only = s.Selected && _room.Students.Count(x => x.Selected) == 1;
            foreach (var x in _room.Students) x.Selected = false;
            s.Selected = !only;
        }
        UpdatePanel();
    }

    void EditSeats_Changed(object sender, RoutedEventArgs e) =>
        SetStatus(EditSeats.IsChecked == true ? "編輯座位：拖曳學生方塊到正確位置，完成後再按一次「編輯座位」" : "座位已儲存");

    void Arrange_Click(object sender, RoutedEventArgs e)
    {
        var cols = Dialogs.Ask(this, "自動排列", "每排幾台電腦？", "6");
        if (int.TryParse(cols, out var n) && n > 0) _room.ArrangeGrid(n);
    }

    void Tile_RightClick(object sender, MouseButtonEventArgs e)
    {
        var s = (StudentSession)((FrameworkElement)sender).DataContext;
        var m = new ContextMenu();
        Add(m, "👀 放大監看", () => OpenMonitor(s));
        Add(m, "🖱 遠端操作（用老師的滑鼠鍵盤操作這台電腦）", () => { OpenMonitor(s); _monitorWindow!.StartControl(); }, s.Online);
        Add(m, "🎥 學生示範：全螢幕（同學專心看，無法操作）", () => StartDemo(s, BroadcastMode.FullScreen), s.Online);
        Add(m, "🎥 學生示範：視窗（同學可同時操作）", () => StartDemo(s, BroadcastMode.Window), s.Online);
        Add(m, "💬 傳訊息給這位學生…", () =>
        {
            var t = Dialogs.Ask(this, "傳訊息", $"要傳給 {s.Title} 的訊息：", "", multiline: true);
            if (!string.IsNullOrWhiteSpace(t)) _room.SendMessageTo(s, t);
        }, s.Online);
        m.Items.Add(new Separator());
        Add(m, "🔒 鎖定", () => WithOnly(s, _room.Lock), s.Online);
        Add(m, "🔓 解鎖", () => WithOnly(s, _room.Unlock), s.Online);
        Add(m, "🖥 修改電腦名稱…", () =>
        {
            var n = Dialogs.Ask(this, "修改電腦名稱", $"「{s.Machine}」的新名稱（例如 A01，空白則恢復 Windows 電腦名稱）：", s.PcName ?? "");
            if (n == null) return;
            var clean = n.Trim().Length == 0 ? s.Machine : StudentConfig.CleanPcName(n);
            if (clean == null) { MessageBox.Show(this, $"電腦名稱需為 1～{StudentConfig.MaxPcName} 個字。", "修改電腦名稱"); return; }
            _room.SetPcName(s, clean);
        }, s.Online);
        Add(m, "👥 設定分組…", () =>
        {
            var g = Dialogs.Ask(this, "設定分組", "組別名稱（空白表示不分組）：", s.Group ?? "");
            if (g == null) return;
            var list = s.Selected ? _room.Students.Where(x => x.Selected).ToList() : [s];
            foreach (var x in list) x.Group = g.Trim().Length == 0 ? null : g.Trim();
            _room.SaveSeats(); UpdatePanel();
        });
        m.Items.Add(new Separator());
        Add(m, "⏻ 關機", () => { if (Confirm($"確定要將 {s.Title} 關機？")) WithOnly(s, () => _room.Power(PowerAction.Shutdown)); }, s.Online);
        Add(m, "🗑 從座位圖移除", () => _room.RemoveSeat(s), !s.Online);
        m.IsOpen = true;
        e.Handled = true;
    }

    /// <summary>暫時只選取某一台來執行指令。</summary>
    void WithOnly(StudentSession s, Action a)
    {
        var prev = _room.Students.Where(x => x.Selected).ToList();
        foreach (var x in _room.Students) x.Selected = x == s;
        try { a(); }
        finally { foreach (var x in _room.Students) x.Selected = prev.Contains(x); }
    }

    static MenuItem Add(ItemsControl m, string header, Action a, bool enabled = true)
    {
        var mi = new MenuItem { Header = header, IsEnabled = enabled, FontSize = 14 };
        mi.Click += (_, _) => a();
        m.Items.Add(mi);
        return mi;
    }

    static MenuItem AddCheck(ItemsControl m, string header, bool isChecked, Action<bool> a)
    {
        var mi = new MenuItem { Header = header, IsCheckable = true, IsChecked = isChecked, FontSize = 14 };
        mi.Click += (_, _) => a(mi.IsChecked);
        m.Items.Add(mi);
        return mi;
    }

    void ShowMenu(object sender, Action<ContextMenu> build)
    {
        var m = new ContextMenu { PlacementTarget = (UIElement)sender, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        build(m);
        m.IsOpen = true;
    }

    bool Confirm(string text) => MessageBox.Show(this, text, "確認", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes;

    bool NeedOnline()
    {
        if (_room.Targets().Count > 0) return true;
        SetStatus("目前沒有在線的學生電腦");
        return false;
    }

    // ===== 廣播 =====
    void Broadcast_Click(object sender, RoutedEventArgs e) => ShowMenu(sender, m =>
    {
        Add(m, $"🖥 全螢幕廣播（{_room.TargetLabel()}，學生無法操作）", () => StartBroadcast(BroadcastMode.FullScreen, IntPtr.Zero, "")).InputGestureText = KeyText(Key.B);
        Add(m, $"🪟 視窗廣播（{_room.TargetLabel()}，學生可同時操作）", () => StartBroadcast(BroadcastMode.Window, IntPtr.Zero, "")).InputGestureText = KeyText(Key.W);
        Add(m, "📌 只廣播某個視窗…", () =>
        {
            var w = Dialogs.PickWindow(this);
            if (w != null) StartBroadcast(Dialogs.AskMode(this), w.Value.Handle, w.Value.Title);
        });
        Add(m, "⏹ 停止廣播", StopBroadcast, _room.Broadcasting).InputGestureText = KeyText(Key.S);
        m.Items.Add(new Separator());
        var screens = Add(m, "選擇要廣播的螢幕", () => { });
        foreach (var mon in Native.Monitors())
        {
            var mi = new MenuItem { Header = mon.ToString(), IsCheckable = true, IsChecked = mon.Device == _monitor.Device };
            mi.Click += (_, _) => _monitor = mon;
            screens.Items.Add(mi);
        }
        Add(m, $"每秒張數：{_room.Settings.Fps} 張（調整…）", () =>
        {
            var v = Dialogs.Ask(this, "每秒張數", "廣播每秒張數（1～30，預設 10）：\n張數越高越流暢，但 CPU 與網路負擔越大。", _room.Settings.Fps.ToString());
            if (int.TryParse(v, out var fps)) { _room.Settings.Fps = Math.Clamp(fps, 1, 30); _room.Settings.Save(); }
        });
        AddCheck(m, "🔊 同時廣播電腦聲音", _room.Settings.BroadcastAudio, v => { _room.Settings.BroadcastAudio = v; _room.Settings.Save(); });
        AddCheck(m, "🎤 同時廣播麥克風", _room.Settings.BroadcastMic, v => { _room.Settings.BroadcastMic = v; _room.Settings.Save(); });
        m.Items.Add(new Separator());
        Add(m, "✏ 螢幕註記（在廣播畫面上畫線、圈選）", ToggleAnnotate).InputGestureText = KeyText(Key.D);
    });

    void StartBroadcast(BroadcastMode mode, IntPtr window, string title)
    {
        if (!NeedOnline()) return;
        _room.StartBroadcast(mode, _monitor, window, title);
        SetStatus($"開始廣播給{_room.TargetLabel()}");
    }

    void StopBroadcast() { _room.StopBroadcast(); _demoWindow?.Close(); }

    void StartDemo(StudentSession s, BroadcastMode mode)
    {
        _demoWindow?.Close(); // 關閉時會停止示範，必須在開始新的示範之前
        _room.StartDemo(s, mode);
        _demoWindow = new DemoWindow($"學生示範：{s.Title}", () => { _room.StopBroadcast(); });
        _demoWindow.Closed += (_, _) => _demoWindow = null;
        _demoWindow.Show();
        SetStatus($"正在把 {s.Title} 的畫面廣播給全班");
    }

    void ToggleAnnotate()
    {
        if (_annotate != null) { _annotate.Close(); return; }
        _annotate = new AnnotateWindow(_monitor);
        _annotate.Closed += (_, _) => _annotate = null;
        _annotate.Show();
    }

    // ===== 鎖定 =====
    void Lock_Click(object sender, RoutedEventArgs e)
    {
        if (!NeedOnline()) return;
        _room.Lock();
        SetStatus($"已鎖定{_room.TargetLabel()}");
    }

    void Unlock_Click(object sender, RoutedEventArgs e)
    {
        _room.Unlock();
        SetStatus($"已解除鎖定{_room.TargetLabel()}");
    }

    // ===== 監看 =====
    MonitorWindow? _monitorWindow;
    void Monitor_Click(object sender, RoutedEventArgs e) => ShowMenu(sender, m =>
    {
        AddCheck(m, "👀 開啟縮圖監看（全班）", _room.MonitorOn, SetMonitor).InputGestureText = KeyText(Key.M);
        Add(m, $"更新間隔：每 {_room.Settings.MonitorIntervalSec} 秒（調整…）", () =>
        {
            var v = Dialogs.Ask(this, "監看設定", "縮圖更新間隔（秒，2～10）：", _room.Settings.MonitorIntervalSec.ToString());
            if (int.TryParse(v, out var sec)) { _room.Settings.MonitorIntervalSec = Math.Clamp(sec, 2, 10); _room.Settings.Save(); if (_room.MonitorOn) _room.SetMonitor(true); }
        });
        Add(m, $"縮圖寬度：{_room.Settings.ThumbWidth} 像素（調整…）", () =>
        {
            var v = Dialogs.Ask(this, "監看設定", "縮圖寬度（像素，160～640）：", _room.Settings.ThumbWidth.ToString());
            if (int.TryParse(v, out var w)) { _room.Settings.ThumbWidth = Math.Clamp(w, 160, 640); _room.Settings.Save(); if (_room.MonitorOn) _room.SetMonitor(true); }
        });
        Add(m, "🔁 輪播監看（自動依序放大每位學生）", () => OpenMonitor(_room.Students.FirstOrDefault(s => s.Online), rotate: true), _room.Students.Any(s => s.Online));
    });

    void SetMonitor(bool on) { _room.SetMonitor(on); SetStatus(on ? "監看中：學生畫面會定時更新" : "已停止監看"); }

    void OpenMonitor(StudentSession? s, bool rotate = false)
    {
        if (s == null) return;
        _monitorWindow?.Close();
        _monitorWindow = new MonitorWindow(_room, s, rotate, x => StartDemo(x, Dialogs.AskMode(_monitorWindow!))) { Owner = this };
        _monitorWindow.Closed += (_, _) => _monitorWindow = null;
        _monitorWindow.Show();
    }

    // ===== 派送 =====
    void SendFile_Click(object sender, RoutedEventArgs e)
    {
        if (!NeedOnline()) return;
        new SendFilesWindow(_room) { Owner = this }.ShowDialog();
    }

    void SendUrl_Click(object sender, RoutedEventArgs e) => ShowMenu(sender, m =>
    {
        Add(m, "🌐 派送網址…", () => { if (NeedOnline()) new UrlWindow(_room) { Owner = this }.ShowDialog(); });
        foreach (var u in _room.Settings.SavedUrls.Take(10))
            Add(m, "　↗ " + u, () => { if (NeedOnline()) { _room.SendUrl(u); SetStatus($"已派送網址給{_room.TargetLabel()}"); } });
        m.Items.Add(new Separator());
        Add(m, "▶ 遠端執行程式…", () => { if (NeedOnline()) new RunProgramWindow(_room) { Owner = this }.ShowDialog(); });
        Add(m, "🧹 清除學生的「上課資料」資料夾", () =>
        {
            if (Confirm($"確定要清除{_room.TargetLabel()}桌面上「上課資料」資料夾內的所有檔案？")) { _room.ClearFiles(); SetStatus("已送出清除指令"); }
        });
    });

    // ===== 收作業 =====
    void Homework_Click(object sender, RoutedEventArgs e) => ShowMenu(sender, m =>
    {
        var hw = _room.Homework;
        if (hw == null)
            Add(m, "📥 開始收作業…", () =>
            {
                var t = Dialogs.Ask(this, "開始收作業", "作業名稱（學生電腦會自動跳出上傳視窗）：", $"{DateTime.Now:MMdd} 作業");
                if (string.IsNullOrWhiteSpace(t)) return;
                _room.StartHomework(t.Trim());
                SetStatus($"開始收作業「{t.Trim()}」，檔案存到 {_room.HomeworkFolder(t.Trim())}");
            });
        else
        {
            Add(m, $"⏹ 停止收作業「{hw.Title}」", () => { _room.StopHomework(); SetStatus("已停止收作業"); });
            Add(m, "📱 顯示 iPad 上傳 QR Code", () => new IpadQrWindow(_room) { Owner = this }.Show());
            var missing = _room.Students.Where(s => s.Online && !s.Submitted).Select(s => s.DisplayPc).ToList();
            Add(m, $"⚠ 尚未繳交：{missing.Count} 台（查看）", () => MessageBox.Show(this, string.Join("\n", missing), "尚未繳交"), missing.Count > 0);
        }
        Add(m, "📂 開啟作業資料夾", () =>
        {
            var dir = hw != null ? _room.HomeworkFolder(hw.Title) : _room.Settings.HomeworkRoot;
            Directory.CreateDirectory(dir);
            Process.Start(new ProcessStartInfo(dir) { UseShellExecute = true });
        });
        Add(m, "💾 備份作業到 NAS／雲端資料夾", () =>
        {
            try { SetStatus($"已備份 {_room.BackupHomework()} 個檔案"); }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, "備份失敗"); }
        });
    });

    // ===== 文字 =====
    void Text_Click(object sender, RoutedEventArgs e) => ShowMenu(sender, m =>
    {
        Add(m, "🏃 螢幕跑馬燈…", () => { if (NeedOnline()) new TextWindow(_room, marquee: true) { Owner = this }.ShowDialog(); });
        Add(m, "📩 右下角訊息窗…", () => { if (NeedOnline()) new TextWindow(_room, marquee: false) { Owner = this }.ShowDialog(); });
        Add(m, "⏹ 停止跑馬燈", () => _room.StopMarquee());
    });

    // ===== 倒數計時 =====
    void Timer_Click(object sender, RoutedEventArgs e) => new TimerSetWindow(_room) { Owner = this }.ShowDialog();

    // ===== 限制 =====
    void Restrict_Click(object sender, RoutedEventArgs e) => ShowMenu(sender, m =>
    {
        Add(m, "📝 編輯網站白名單／黑名單、程式黑名單…", () => new RestrictWindow(_room) { Owner = this }.ShowDialog());
        AddCheck(m, "🌐 限制上網（只開放白名單網站）", _room.NetRestricted, v => _room.SetNetRestrict(v));
        AddCheck(m, "⛔ 禁止黑名單網站", _room.SitesBlocked, v => _room.SetSiteBlock(v));
        AddCheck(m, "🚫 禁止黑名單程式", _room.AppsBlocked, v => _room.SetAppBlock(v));
        AddCheck(m, "💾 停用 USB 隨身碟", _room.UsbBlocked, v => _room.SetUsb(v));
    });

    // ===== 電源 =====
    void Power_Click(object sender, RoutedEventArgs e) => ShowMenu(sender, m =>
    {
        Add(m, $"⏻ 關機（{_room.TargetLabel()}）", () => { if (Confirm($"確定要將{_room.TargetLabel()}關機？\n學生未存檔的資料會遺失。")) _room.Power(PowerAction.Shutdown); });
        Add(m, $"🔄 重新開機（{_room.TargetLabel()}）", () => { if (Confirm($"確定要將{_room.TargetLabel()}重新開機？")) _room.Power(PowerAction.Restart); });
        Add(m, $"🚪 登出（{_room.TargetLabel()}）", () => { if (Confirm($"確定要將{_room.TargetLabel()}登出？")) _room.Power(PowerAction.Logoff); });
        Add(m, "⚡ 網路喚醒開機（離線的電腦）", () => SetStatus($"已送出開機訊號給 {_room.WakeOnLan()} 台電腦"));
    });

    // ===== 設定 =====
    void Settings_Click(object sender, RoutedEventArgs e) => ShowMenu(sender, m =>
    {
        Add(m, "⚙ 系統設定…", () => new SettingsWindow(_room) { Owner = this }.ShowDialog());
        Add(m, "⬆ 更新學生端程式（選擇新版 Student.zip）…", () =>
        {
            var dlg = new Microsoft.Win32.OpenFileDialog { Filter = "學生端更新檔|*.zip", Title = "選擇新版學生端壓縮檔（發佈腳本產生的 Student.zip）" };
            if (dlg.ShowDialog(this) != true) return;
            if (!Confirm("所有在線的學生電腦會下載新版並自動重新啟動學生端程式（約 10～30 秒）。確定嗎？")) return;
            SetStatus($"已送出更新給 {_room.PushUpdate(dlg.FileName)} 台電腦");
        });
        Add(m, "📒 開啟今天的上課紀錄", () =>
        {
            if (!File.Exists(ClassLog.Today)) ClassLog.Add("開啟上課紀錄");
            Process.Start(new ProcessStartInfo(ClassLog.Today) { UseShellExecute = true });
        });
        Add(m, "⌨ 快捷鍵一覽", ShowHotkeys);
        Add(m, "ℹ 關於與授權", () => new AboutWindow { Owner = this }.ShowDialog());
    });

    void Link_RequestNavigate(object sender, System.Windows.Navigation.RequestNavigateEventArgs e)
    {
        Process.Start(new ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true });
        e.Handled = true;
    }

    void License_Click(object sender, RoutedEventArgs e) => new AboutWindow { Owner = this }.ShowDialog();
}
