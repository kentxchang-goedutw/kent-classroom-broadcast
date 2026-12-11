using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ClassroomBroadcast.Media;
using ClassroomBroadcast.Shared;

namespace ClassroomBroadcast.Teacher;

/// <summary>對話框共用外觀。</summary>
public class Dialog : Window
{
    protected readonly StackPanel Body = new() { Margin = new Thickness(18) };

    public Dialog(string title, double width)
    {
        Title = title; Width = width; SizeToContent = SizeToContent.Height; ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        SetResourceReference(StyleProperty, "MacaronWindow");
        Content = new ScrollViewer { Content = Body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxHeight = 820 };
    }

    protected TextBlock Head(string s) { var t = Ui.Text(s, 18, true); Body.Children.Add(t); return t; }
    protected TextBlock Label(string s) { var t = Ui.Text(s, 13, color: "InkSoft"); Body.Children.Add(t); return t; }
    protected T Add<T>(T e) where T : UIElement { Body.Children.Add(e); return e; }
    protected StackPanel Buttons(params Button[] b) { var r = Ui.Row(b); r.HorizontalAlignment = HorizontalAlignment.Right; r.Margin = new Thickness(0, 10, 0, 0); Body.Children.Add(r); return r; }
    protected static TextBox Box(string text = "", bool multi = false) => new()
    {
        Text = text, AcceptsReturn = multi, TextWrapping = multi ? TextWrapping.Wrap : TextWrapping.NoWrap,
        Height = multi ? 120 : double.NaN, VerticalScrollBarVisibility = multi ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled,
    };
}

public static class Dialogs
{
    /// <summary>簡單輸入框；取消時回傳 null。</summary>
    public static string? Ask(Window owner, string title, string prompt, string value, bool multiline = false)
    {
        var d = new Dialog(title, 440) { Owner = owner };
        string? result = null;
        var body = (StackPanel)((ScrollViewer)d.Content).Content;
        var box = new TextBox { Text = value, AcceptsReturn = multiline, TextWrapping = TextWrapping.Wrap, Height = multiline ? 120 : double.NaN };
        var ok = Ui.Btn("確定", "Mint", (_, _) => { result = box.Text; d.Close(); });
        ok.IsDefault = !multiline;
        var cancel = Ui.Btn("取消", "Gray", (_, _) => d.Close());
        cancel.IsCancel = true;
        body.Children.Add(Ui.Text(prompt));
        body.Children.Add(box);
        var row = Ui.Row(ok, cancel); row.HorizontalAlignment = HorizontalAlignment.Right;
        body.Children.Add(row);
        d.Loaded += (_, _) => { box.Focus(); box.SelectAll(); };
        d.ShowDialog();
        return result;
    }

    /// <summary>選擇要廣播的視窗。</summary>
    public static (IntPtr Handle, string Title)? PickWindow(Window owner)
    {
        var d = new Dialog("選擇要廣播的視窗", 520) { Owner = owner };
        var body = (StackPanel)((ScrollViewer)d.Content).Content;
        var list = new ListBox { Height = 320, Margin = new Thickness(4) };
        var self = new System.Windows.Interop.WindowInteropHelper(owner).Handle;
        foreach (var w in Native.TopWindows(self)) list.Items.Add(new ListBoxItem { Content = w.Title, Tag = w.Handle, Padding = new Thickness(6) });
        (IntPtr, string)? result = null;
        var ok = Ui.Btn("廣播這個視窗", "Blue", (_, _) =>
        {
            if (list.SelectedItem is ListBoxItem i) { result = ((IntPtr)i.Tag, (string)i.Content); d.Close(); }
        });
        body.Children.Add(Ui.Text("只廣播這個視窗的範圍，可保護教師桌面的其他內容："));
        body.Children.Add(list);
        body.Children.Add(Ui.Row(ok, Ui.Btn("取消", "Gray", (_, _) => d.Close())));
        d.ShowDialog();
        return result;
    }

    public static BroadcastMode AskMode(Window owner) =>
        MessageBox.Show(owner, "要以全螢幕方式廣播嗎？\n\n是：全螢幕（學生無法操作）\n否：視窗（學生可同時操作）", "廣播方式", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes
            ? BroadcastMode.FullScreen : BroadcastMode.Window;
}

/// <summary>派送檔案（單次總量上限 200 MB）。</summary>
public sealed class SendFilesWindow : Dialog
{
    readonly List<string> _files = [];
    readonly ListBox _list = new() { Height = 180, Margin = new Thickness(4) };
    readonly TextBlock _total;
    readonly CheckBox _open = new() { Content = "下載完成後自動開啟（執行檔不會自動開啟）" };
    readonly Button _send;

    public SendFilesWindow(Classroom room) : base("派送檔案", 560)
    {
        Head($"📁 派送檔案給{room.TargetLabel()}");
        Label("檔案會存到學生桌面的「上課資料」資料夾。單次派送總量上限 200 MB。");
        Add(_list);
        _total = Label("");
        Add(_open);
        _send = Ui.Btn("派送", "Peach", (_, _) =>
        {
            var targets = room.SendFiles(_files, _open.IsChecked == true);
            MessageBox.Show(this, $"已派送給 {targets.Count} 台電腦，下載進度會顯示在座位圖上。", "派送檔案");
            Close();
        });
        Buttons(Ui.Btn("加入檔案…", "Apricot", (_, _) => Pick()), _send, Ui.Btn("取消", "Gray", (_, _) => Close()));
        Update();
    }

    void Pick()
    {
        var dlg = new Microsoft.Win32.OpenFileDialog { Multiselect = true, Title = "選擇要派送的檔案" };
        if (dlg.ShowDialog(this) != true) return;
        foreach (var f in dlg.FileNames) if (!_files.Contains(f)) _files.Add(f);
        Update();
    }

    void Update()
    {
        _list.Items.Clear();
        foreach (var f in _files) _list.Items.Add($"{Path.GetFileName(f)}（{new FileInfo(f).Length / 1024.0 / 1024:F1} MB）");
        long total = _files.Sum(f => new FileInfo(f).Length);
        bool ok = total <= HttpHost.MaxSendBytes;
        _total.Text = $"共 {_files.Count} 個檔案，{total / 1024.0 / 1024:F1} MB" + (ok ? "" : "　❌ 超過 200 MB 上限，請減少檔案");
        _send.IsEnabled = _files.Count > 0 && ok;
    }
}

/// <summary>派送網址（只允許 http/https），可儲存常用網址。</summary>
public sealed class UrlWindow : Dialog
{
    public UrlWindow(Classroom room) : base("派送網址", 560)
    {
        Head($"🌐 派送網址給{room.TargetLabel()}");
        var box = Add(Box("https://"));
        var save = Add(new CheckBox { Content = "加入常用網址", IsChecked = true });
        Label("常用網址（點兩下派送，按 Delete 移除）：");
        var list = Add(new ListBox { Height = 160, Margin = new Thickness(4) });
        foreach (var u in room.Settings.SavedUrls) list.Items.Add(u);
        list.MouseDoubleClick += (_, _) => { if (list.SelectedItem is string u) { box.Text = u; Send(); } };
        list.KeyDown += (_, e) =>
        {
            if (e.Key != System.Windows.Input.Key.Delete || list.SelectedItem is not string u) return;
            room.Settings.SavedUrls.Remove(u); room.Settings.Save(); list.Items.Remove(u);
        };
        void Send()
        {
            var url = box.Text.Trim();
            if (!url.Contains("://")) url = "https://" + url;
            if (!SafeName.IsWebUrl(url)) { MessageBox.Show(this, "只能派送 http:// 或 https:// 開頭的網址。", "網址不正確"); return; }
            if (save.IsChecked == true && !room.Settings.SavedUrls.Contains(url)) { room.Settings.SavedUrls.Insert(0, url); room.Settings.Save(); }
            room.SendUrl(url);
            Close();
        }
        var send = Ui.Btn("派送", "Peach", (_, _) => Send());
        send.IsDefault = true;
        Buttons(send, Ui.Btn("取消", "Gray", (_, _) => Close()));
        Loaded += (_, _) => { box.Focus(); box.CaretIndex = box.Text.Length; };
    }
}

/// <summary>遠端執行學生電腦上已安裝的程式。</summary>
public sealed class RunProgramWindow : Dialog
{
    public RunProgramWindow(Classroom room) : base("遠端執行程式", 560)
    {
        Head($"▶ 在{room.TargetLabel()}開啟程式");
        Label("程式路徑（學生電腦上的路徑，可用 %ProgramFiles% 等環境變數）：");
        var path = Add(Box(room.Settings.SavedPrograms.FirstOrDefault() ?? @"%ProgramFiles%\"));
        Label("參數（可留空）：");
        var args = Add(Box());
        Label("常用程式（點兩下帶入）：");
        var list = Add(new ListBox { Height = 120, Margin = new Thickness(4) });
        foreach (var p in room.Settings.SavedPrograms) list.Items.Add(p);
        list.MouseDoubleClick += (_, _) => { if (list.SelectedItem is string p) path.Text = p; };
        Buttons(Ui.Btn("執行", "Peach", (_, _) =>
        {
            var p = path.Text.Trim();
            if (p.Length == 0) return;
            if (!room.Settings.SavedPrograms.Contains(p)) { room.Settings.SavedPrograms.Insert(0, p); room.Settings.Save(); }
            room.RunProgram(p, args.Text.Trim());
            Close();
        }), Ui.Btn("取消", "Gray", (_, _) => Close()));
    }
}

/// <summary>派送文字：螢幕跑馬燈或右下角訊息窗。</summary>
public sealed class TextWindow : Dialog
{
    static readonly string[] Palette = ["#E0457B", "#FF5A5F", "#FF9F1C", "#F2C94C", "#2BB673", "#2D9CDB", "#7B61FF", "#FFFFFF", "#333333"];

    public TextWindow(Classroom room, bool marquee) : base(marquee ? "螢幕跑馬燈" : "右下角訊息窗", 600)
    {
        var s = room.Settings;
        Head(marquee ? $"🏃 跑馬燈（{room.TargetLabel()}）" : $"📩 訊息窗（{room.TargetLabel()}）");
        Label(marquee ? "跑馬燈文字（最多 200 字）：" : "訊息內容（最多 5,000 字，學生可一鍵複製）：");
        var text = Add(Box(multi: !marquee));
        text.MaxLength = marquee ? 200 : 5000;
        if (!marquee)
        {
            Buttons(Ui.Btn("送出", "Lemon", (_, _) =>
            {
                if (text.Text.Trim().Length == 0) return;
                room.SendMessage(text.Text);
                Close();
            }), Ui.Btn("取消", "Gray", (_, _) => Close()));
            Loaded += (_, _) => text.Focus();
            return;
        }

        var repeat = new TextBox { Text = s.MarqueeRepeat.ToString(), Width = 60 };
        Add(Ui.Row(Ui.Text("出現次數："), repeat, Ui.Text("次（1～10）")));
        var size = new Slider { Minimum = 24, Maximum = 200, Value = s.MarqueeSize, Width = 300, VerticalAlignment = VerticalAlignment.Center };
        var sizeText = Ui.Text($"{s.MarqueeSize:F0} px");
        size.ValueChanged += (_, _) => sizeText.Text = $"{size.Value:F0} px";
        Add(Ui.Row(Ui.Text("文字大小："), size, sizeText));

        string color = s.MarqueeColor;
        var preview = new TextBlock { Text = "預覽文字", FontWeight = FontWeights.Bold, FontSize = 36, Margin = new Thickness(8),
            Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 6, ShadowDepth = 0, Color = Colors.Black, Opacity = 0.8 } };
        void UpdatePreview()
        {
            try { preview.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color)); } catch { }
            preview.Text = text.Text.Length == 0 ? "預覽文字" : text.Text;
            preview.FontSize = Math.Min(size.Value, 64);
        }
        var colors = new WrapPanel();
        foreach (var c in Palette)
        {
            var b = new Button { Width = 34, Height = 34, Padding = new Thickness(0), Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(c)) };
            b.Click += (_, _) => { color = c; UpdatePreview(); };
            colors.Children.Add(b);
        }
        var custom = new TextBox { Text = color, Width = 90 };
        custom.TextChanged += (_, _) => { if (custom.Text.StartsWith('#') && custom.Text.Length is 7 or 9) { color = custom.Text; UpdatePreview(); } };
        colors.Children.Add(Ui.Text("自訂："));
        colors.Children.Add(custom);
        Add(Ui.Text("文字顏色："));
        Add(colors);

        var pos = new ComboBox { Width = 120, ItemsSource = new[] { "上方", "中間", "下方" }, SelectedIndex = (int)s.MarqueePosition };
        Add(Ui.Row(Ui.Text("顯示位置："), pos));
        Add(new Border { Background = Ui.B("Gray"), CornerRadius = new CornerRadius(10), Child = preview, Margin = new Thickness(4, 8, 4, 4), ClipToBounds = true });
        text.TextChanged += (_, _) => UpdatePreview();
        size.ValueChanged += (_, _) => UpdatePreview();
        UpdatePreview();
        Label("跑馬燈背景透明、不擋操作，會顯示在廣播與鎖定畫面的上方。");

        Buttons(Ui.Btn("送出", "Lemon", (_, _) =>
        {
            if (text.Text.Trim().Length == 0) return;
            s.MarqueeRepeat = Math.Clamp(int.TryParse(repeat.Text, out var r) ? r : 3, 1, 10);
            s.MarqueeSize = size.Value; s.MarqueeColor = color; s.MarqueePosition = (MarqueePosition)pos.SelectedIndex;
            s.Save();
            room.SendMarquee(new MarqueeData(text.Text.Trim(), s.MarqueeRepeat, s.MarqueeSize, color, s.MarqueePosition));
            Close();
        }), Ui.Btn("取消", "Gray", (_, _) => Close()));
        Loaded += (_, _) => text.Focus();
    }
}

/// <summary>倒數計時設定。</summary>
public sealed class TimerSetWindow : Dialog
{
    public TimerSetWindow(Classroom room) : base("倒數計時", 420)
    {
        Head($"⏱ 在{room.TargetLabel()}螢幕右上角顯示倒數");
        var min = new TextBox { Text = "5", Width = 60 }; var sec = new TextBox { Text = "0", Width = 60 };
        Add(Ui.Row(min, Ui.Text("分"), sec, Ui.Text("秒")));
        Label("標題（例如：練習時間）");
        var label = Add(Box("練習時間"));
        Buttons(Ui.Btn("開始", "Lemon", (_, _) =>
        {
            int total = (int.TryParse(min.Text, out var m) ? m : 0) * 60 + (int.TryParse(sec.Text, out var s) ? s : 0);
            if (total <= 0) return;
            room.StartTimer(total, label.Text.Trim());
            Close();
        }), Ui.Btn("停止全部倒數", "Gray", (_, _) => { room.StopTimer(); Close(); }));
    }
}

/// <summary>網路白名單與程式黑名單設定。</summary>
public sealed class RestrictWindow : Dialog
{
    public RestrictWindow(Classroom room) : base("限制設定", 560)
    {
        var s = room.Settings;
        Head("🌐 網路限制");
        Label("啟用後學生只能連到教師機、校內網路與下列網站（每行一個網址或網域）。\n注意：大型網站使用多組伺服器位址，可能需要多列幾個網域。");
        var hosts = Add(Box(string.Join("\n", s.AllowHosts), multi: true));
        var netOn = Add(new CheckBox { Content = "啟用網路限制（全班）", IsChecked = room.NetRestricted });
        Head("🚫 程式黑名單");
        Label("每行一個程式名稱（例如 chrome.exe、steam）。啟用後學生開啟會被立即關閉。");
        var apps = Add(Box(string.Join("\n", s.BlockedApps), multi: true));
        var appOn = Add(new CheckBox { Content = "啟用程式限制（全班）", IsChecked = room.AppsBlocked });
        Head("💾 USB 隨身碟");
        var usb = Add(new CheckBox { Content = "停用 USB 隨身碟（全班）", IsChecked = room.UsbBlocked });
        Label("教師端關閉或斷線超過 1 分鐘，學生端會自動解除以上所有限制。");
        Buttons(Ui.Btn("套用", "Pink", (_, _) =>
        {
            s.AllowHosts = Lines(hosts.Text); s.BlockedApps = Lines(apps.Text); s.Save();
            room.SetNetRestrict(netOn.IsChecked == true);
            room.SetAppBlock(appOn.IsChecked == true);
            if (usb.IsChecked != room.UsbBlocked) room.SetUsb(usb.IsChecked == true);
            Close();
        }), Ui.Btn("取消", "Gray", (_, _) => Close()));
    }

    static List<string> Lines(string t) => t.Split('\n', ',').Select(x => x.Trim()).Where(x => x.Length > 0).Distinct().ToList();
}

/// <summary>系統設定。</summary>
public sealed class SettingsWindow : Dialog
{
    public SettingsWindow(Classroom room) : base("系統設定", 600)
    {
        var s = room.Settings;
        Head("⚙ 系統設定");
        Label("教師名稱（顯示在學生的訊息窗）"); var name = Add(Box(s.TeacherName));
        Label("教室代碼（同一教室的學生端須設定相同代碼；變更後需重新開啟程式）"); var room1 = Add(Box(s.RoomCode));
        Label("配對金鑰（選用。空白＝不使用，區網內教室代碼相同的學生端都會自動連上；" +
              "設定後學生端也必須設定相同金鑰，可防止學生自行執行教師端來控制別人的電腦）");
        var key = new TextBox { Text = s.PairingKey, Width = 300 };
        Add(Ui.Row(key, Ui.Btn("複製", "Apricot", (_, _) => { if (key.Text.Length > 0) Clipboard.SetText(key.Text); }), Ui.Btn("產生金鑰", "Gray", (_, _) =>
            key.Text = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(8))),
            Ui.Btn("不使用", "Gray", (_, _) => key.Text = "")));
        Label($"學生端改電腦名稱的密碼（目前：{(s.NamePasswordHash.Length > 0 ? "已設定" : "未設定，學生端無法自行改名")}；留空表示不變更）");
        var namePwd = new PasswordBox { Width = 300, HorizontalAlignment = HorizontalAlignment.Left };
        var clearPwd = new CheckBox { Content = "停用學生端改名（清除密碼）" };
        Add(Ui.Row(namePwd, clearPwd));
        Label("作業存放資料夾"); var root = Add(Box(s.HomeworkRoot));
        Add(Ui.Btn("選擇資料夾…", "Apricot", (_, _) => Folder(root)));
        Label("作業備份位置（例如 \\\\NAS\\作業備份 或 Google 雲端硬碟資料夾，可留空）"); var backup = Add(Box(s.BackupPath));
        Add(Ui.Btn("選擇資料夾…", "Apricot", (_, _) => Folder(backup)));
        Label("廣播每秒張數（1～30，預設 10）"); var fps = Add(Box(s.Fps.ToString()));
        Label("鎖定畫面文字"); var lockText = Add(Box(s.LockText));
        Label("鎖定畫面圖片（可留空）"); var lockImg = Add(Box(s.LockImagePath ?? ""));
        Add(Ui.Btn("選擇圖片…", "Apricot", (_, _) =>
        {
            var dlg = new Microsoft.Win32.OpenFileDialog { Filter = "圖片|*.png;*.jpg;*.jpeg;*.bmp;*.gif" };
            if (dlg.ShowDialog(this) == true) lockImg.Text = dlg.FileName;
        }));
        Head("備份與還原設定");
        Add(Ui.Row(
            Ui.Btn("匯出設定…", "Apricot", (_, _) =>
            {
                room.SaveSeats();
                var dlg = new Microsoft.Win32.SaveFileDialog { FileName = "教師端設定.json", Filter = "設定檔|*.json" };
                if (dlg.ShowDialog(this) == true) File.Copy(TeacherSettings.FilePath, dlg.FileName, true);
            }),
            Ui.Btn("匯入設定…", "Apricot", (_, _) =>
            {
                var dlg = new Microsoft.Win32.OpenFileDialog { Filter = "設定檔|*.json" };
                if (dlg.ShowDialog(this) != true) return;
                File.Copy(dlg.FileName, TeacherSettings.FilePath, true);
                MessageBox.Show(this, "已匯入，請重新開啟教師端程式。", "匯入設定");
            }),
            Ui.Btn("開啟紀錄資料夾", "Apricot", (_, _) => System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(TeacherSettings.Dir) { UseShellExecute = true }))));
        Buttons(Ui.Btn("儲存", "Mint", (_, _) =>
        {
            s.TeacherName = name.Text.Trim().Length > 0 ? name.Text.Trim() : "老師";
            s.RoomCode = room1.Text.Trim().Length > 0 ? room1.Text.Trim() : s.RoomCode;
            var newKey = key.Text.Trim();
            if (newKey != s.PairingKey && MessageBox.Show(this, newKey.Length == 0
                    ? "停用配對金鑰後，只要教室代碼相同的學生端都能連上（有設定金鑰的學生端需改為不使用）。確定嗎？"
                    : "變更配對金鑰後，所有學生端都必須設定相同金鑰才能連線。確定嗎？", "配對金鑰", MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
            s.PairingKey = newKey;
            if (clearPwd.IsChecked == true) room.SetNamePassword("");
            else if (namePwd.Password.Length > 0) room.SetNamePassword(namePwd.Password);
            s.HomeworkRoot = root.Text.Trim(); s.BackupPath = backup.Text.Trim();
            s.Fps = Math.Clamp(int.TryParse(fps.Text, out var f) ? f : 10, 1, 30);
            s.LockText = lockText.Text; s.LockImagePath = lockImg.Text.Trim().Length > 0 ? lockImg.Text.Trim() : null;
            s.Save();
            Close();
        }), Ui.Btn("取消", "Gray", (_, _) => Close()));
    }

    void Folder(TextBox target)
    {
        var dlg = new Microsoft.Win32.OpenFolderDialog { InitialDirectory = Directory.Exists(target.Text) ? target.Text : null };
        if (dlg.ShowDialog(this) == true) target.Text = dlg.FolderName;
    }
}

/// <summary>關於與授權說明（規劃書 9.3 節）。</summary>
public sealed class AboutWindow : Dialog
{
    public AboutWindow() : base("關於與授權", 600)
    {
        Head("電腦教室廣播管理系統");
        var link = new System.Windows.Documents.Hyperlink(new System.Windows.Documents.Run("阿剛老師")) { NavigateUri = new Uri("https://kentxchang.blogspot.tw") };
        link.RequestNavigate += (_, e) => System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true });
        var by = Ui.Text("Made by "); by.Inlines.Add(link);
        Add(by);
        Add(new Border
        {
            Background = Ui.B("Apricot"), CornerRadius = new CornerRadius(12), Padding = new Thickness(14), Margin = new Thickness(0, 8, 0, 8),
            Child = Ui.Text(License.Summary, 14),
        });
        Buttons(Ui.Btn("檢視授權條款全文（英文）", "Lavender", (_, _) =>
        {
            var w = new Dialog("授權條款全文", 760) { Owner = this };
            var tb = new TextBox { Text = License.FullText, IsReadOnly = true, TextWrapping = TextWrapping.Wrap, Height = 600, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, FontFamily = new FontFamily("Consolas") };
            ((StackPanel)((ScrollViewer)w.Content).Content).Children.Add(tb);
            w.ShowDialog();
        }), Ui.Btn("關閉", "Gray", (_, _) => Close()));
    }
}
