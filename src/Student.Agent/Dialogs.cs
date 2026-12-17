using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using ClassroomBroadcast.Shared;

namespace ClassroomBroadcast.Agent;

/// <summary>右下角訊息窗：每則訊息都有「複製」按鈕；學生按關閉才消失。</summary>
sealed class MessageWindow : Window
{
    readonly StackPanel _list = new();

    public MessageWindow()
    {
        Title = "老師的訊息"; Width = 400; Height = 420; Topmost = true; ShowActivated = false; ShowInTaskbar = true;
        ResizeMode = ResizeMode.CanResize; WindowStyle = WindowStyle.ToolWindow;
        SetResourceReference(StyleProperty, "MacaronWindow");
        Content = new DockPanel
        {
            Children =
            {
                Header(),
                new ScrollViewer { Content = _list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(8) },
            },
        };
        Loaded += (_, _) =>
        {
            var wa = SystemParameters.WorkArea;
            Left = wa.Right - Width - 12; Top = wa.Bottom - Height - 12;
        };
    }

    UIElement Header()
    {
        var h = new Border { Background = Ui.B("Lemon"), Padding = new Thickness(12, 8, 12, 8), Child = Ui.Text("📩 老師傳來的訊息", 15, true) };
        DockPanel.SetDock(h, Dock.Top);
        return h;
    }

    public void Add(MessageData m)
    {
        var body = new TextBox
        {
            Text = m.Text, IsReadOnly = true, TextWrapping = TextWrapping.Wrap, BorderThickness = new Thickness(0),
            Background = Brushes.Transparent, MaxHeight = 220, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, FontSize = 14,
        };
        Button? copy = null;
        copy = Ui.Btn("📋 複製", "Lemon", (_, _) =>
        {
            try { Clipboard.SetText(m.Text); } catch { return; }
            copy!.Content = "✅ 已複製";
            var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            t.Tick += (_, _) => { t.Stop(); copy.Content = "📋 複製"; };
            t.Start();
        });
        copy.HorizontalAlignment = HorizontalAlignment.Right;
        var card = new Border
        {
            Background = Brushes.White, CornerRadius = new CornerRadius(12), Padding = new Thickness(10), Margin = new Thickness(0, 0, 0, 10),
            BorderBrush = Ui.B("Line"), BorderThickness = new Thickness(1),
            Child = new StackPanel
            {
                Children =
                {
                    Ui.Text($"{m.From}　{m.Time.ToLocalTime():HH:mm}", 12, color: "InkSoft"),
                    body, copy,
                },
            },
        };
        _list.Children.Insert(0, card);
    }
}

/// <summary>學生端修改電腦名稱：需輸入老師在教師端設定的密碼。</summary>
static class PcNameWindow
{
    public static void ShowWindow(AgentCore core)
    {
        var w = Ui.Window("修改電腦名稱", 400, 330);
        var name = new TextBox { Text = core.Config.PcName, MaxLength = StudentConfig.MaxPcName };
        var pwd = new PasswordBox();
        var msg = Ui.Text("", 13, color: "InkSoft");
        Action<ResultData> onResult = r =>
        {
            if (r.Ok) { msg.Text = "✅ 已修改"; w.Dispatcher.BeginInvoke(async () => { await Task.Delay(800); w.Close(); }); }
            else msg.Text = "❌ " + r.Error;
        };
        core.PcNameResult += onResult;
        w.Closed += (_, _) => core.PcNameResult -= onResult;
        var ok = Ui.Btn("確定", "Mint", (_, _) =>
        {
            if (StudentConfig.CleanPcName(name.Text) == null) { msg.Text = $"電腦名稱需為 1～{StudentConfig.MaxPcName} 個字"; return; }
            msg.Text = "處理中…";
            core.Send(Msg.Create(T.PcNameChange, new PcNameChangeData(name.Text.Trim(), pwd.Password)));
        });
        ok.IsDefault = true;
        w.Content = new StackPanel
        {
            Margin = new Thickness(16),
            Children = { Ui.Text("🖥 修改電腦名稱", 16, true), Ui.Text("新的電腦名稱（例如 A01）"), name, Ui.Text("老師設定的密碼"), pwd, msg, ok },
        };
        w.Show(); name.Focus(); name.SelectAll();
    }
}

/// <summary>
/// 收作業：老師開始收作業時自動跳出，學生輸入座號姓名後拖曳或選擇檔案上傳，也可用 iPad 掃 QR Code 上傳。
/// 學生不能關閉（可最小化）；老師停止收作業時自動關閉。
/// </summary>
sealed class UploadWindow : Window
{
    static UploadWindow? _current;
    // 同一次開機使用期間記住座號姓名，下次收作業不用重打
    static string _seat = "", _name = "";

    readonly AgentCore _core;
    readonly HomeworkData _hw;
    readonly TextBox _seatBox = new(), _nameBox = new();
    readonly TextBlock _status = Ui.Text("", 13);
    readonly ProgressBar _progress = new() { Margin = new Thickness(4), Height = 10, Visibility = Visibility.Collapsed };
    bool _allowClose;

    public static void Open(AgentCore core, HomeworkData hw)
    {
        if (_current?._hw.Id == hw.Id) { _current.Activate(); return; }
        CloseCurrent();
        var w = new UploadWindow(core, hw);
        _current = w;
        w.Closed += (_, _) => { if (_current == w) _current = null; };
        w.Show();
        w.Activate();
    }

    public static void CloseCurrent()
    {
        if (_current == null) return;
        _current._allowClose = true;
        _current.Close();
    }

    UploadWindow(AgentCore core, HomeworkData hw)
    {
        _core = core; _hw = hw;
        Title = "上傳作業"; Width = 740; SizeToContent = SizeToContent.Height; ResizeMode = ResizeMode.CanMinimize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        SetResourceReference(StyleProperty, "MacaronWindow");
        _seatBox.Text = _seat; _nameBox.Text = _name;
        _seatBox.MaxLength = 10; _nameBox.MaxLength = 20;
        var drop = new Border
        {
            Background = Ui.B("Lavender"), CornerRadius = new CornerRadius(16), Margin = new Thickness(4, 10, 4, 4), Padding = new Thickness(20), AllowDrop = true,
            Child = new StackPanel
            {
                Children =
                {
                    Ui.Text("📂 把檔案拖曳到這裡", 18, true),
                    Ui.Btn("或按這裡選擇檔案", "Cream", (_, _) => Pick()),
                },
            },
        };
        drop.Drop += (_, e) => { if (e.Data.GetData(DataFormats.FileDrop) is string[] files) _ = UploadAll(files); };
        var left = new StackPanel
        {
            Width = 420,
            Children =
            {
                Ui.Text("📤 老師正在收作業", 18, true),
                Ui.Text($"作業：{hw.Title}", 15),
                Ui.Text("座號"), _seatBox, Ui.Text("姓名"), _nameBox,
                drop, _progress, _status,
            },
        };
        var ipad = new StackPanel
        {
            Width = 240, Margin = new Thickness(20, 0, 0, 0),
            Children =
            {
                Ui.Text("📱 用 iPad 交作業", 18, true),
                Ui.Text("用 iPad 相機掃描 QR Code，開啟網頁後選擇照片或檔案上傳。", 13),
                Ui.Qr(hw.IpadUrl(core.Config.TeacherHost, core.Config.UploadToken), 228),
                Ui.Text(Ui.IpadHint, 13, true),
            },
        };
        var row = Ui.Row(left, ipad); row.Margin = new Thickness(16);
        Content = row;
        Closing += (_, e) => { if (!_allowClose) { e.Cancel = true; WindowState = WindowState.Minimized; } };
        Loaded += (_, _) => (_seat.Length == 0 ? _seatBox : _nameBox.Text.Length == 0 ? _nameBox : (Control)_seatBox).Focus();
    }

    void Pick()
    {
        var dlg = new Microsoft.Win32.OpenFileDialog { Multiselect = true, Title = "選擇要繳交的檔案" };
        if (dlg.ShowDialog(this) == true) _ = UploadAll(dlg.FileNames);
    }

    async Task UploadAll(string[] files)
    {
        var seat = _seatBox.Text.Trim(); var name = _nameBox.Text.Trim();
        if (seat.Length == 0 || name.Length == 0) { _status.Text = "❗ 請先輸入座號和姓名"; return; }
        _seat = seat; _name = name;
        _progress.Visibility = Visibility.Visible;
        var lines = new List<string>();
        foreach (var f in files.Where(File.Exists))
        {
            var fn = Path.GetFileName(f);
            if (new FileInfo(f).Length > _hw.MaxBytes) { lines.Add($"❌ {fn}：檔案超過 {_hw.MaxBytes / 1024 / 1024} MB"); continue; }
            _status.Text = $"上傳中：{fn}";
            try
            {
                var r = await _core.Upload(_hw.Id, seat, name, f, new Progress<int>(p => _progress.Value = p));
                lines.Add(r.Ok ? $"✅ {fn} 已繳交" : $"❌ {fn}：{r.Error}");
            }
            catch (Exception ex) { lines.Add($"❌ {fn}：{ex.Message}"); }
        }
        _progress.Visibility = Visibility.Collapsed;
        _status.Text = string.Join("\n", lines);
    }
}
