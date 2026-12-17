using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace ClassroomBroadcast.Setup;

/// <summary>安裝畫面（馬卡龍配色）。</summary>
sealed class SetupForm : Form
{
    static readonly Color Cream = Color.FromArgb(0xFF, 0xF8, 0xF0), Pink = Color.FromArgb(0xF8, 0xC8, 0xDC),
        Mint = Color.FromArgb(0xBD, 0xE7, 0xD6), Gray = Color.FromArgb(0xE6, 0xE6, 0xE6), Ink = Color.FromArgb(0x4A, 0x4A, 0x4A), Soft = Color.FromArgb(0x80, 0x80, 0x80);

    readonly FlowLayoutPanel _body;
    readonly TextBox _pcName, _room, _teacher, _key;
    readonly CheckBox _openAfter;
    readonly Label _status;
    readonly ProgressBar _bar;
    readonly Button _install, _cancel;
    bool _done;

    public SetupForm()
    {
        // 以 96 DPI 的尺寸撰寫，由 WinForms 依螢幕縮放比例自動放大
        SuspendLayout();
        AutoScaleDimensions = new SizeF(96f, 96f);
        AutoScaleMode = AutoScaleMode.Dpi;
        Text = $"{Product.DisplayName} 安裝程式 v{Product.Version}";
        Font = new Font("Microsoft JhengHei UI", 10f);
        BackColor = Cream; ForeColor = Ink;
        FormBorderStyle = FormBorderStyle.FixedDialog; MaximizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        AutoSize = true; AutoSizeMode = AutoSizeMode.GrowAndShrink;

        var outer = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false, Padding = new Padding(0), Margin = new Padding(0) };
        var header = new Panel { BackColor = Pink, Width = 560, Height = 86, Margin = new Padding(0) };
        header.Controls.Add(new Label { Text = Product.Title, Font = new Font(Font.FontFamily, 18f, FontStyle.Bold), AutoSize = true, Location = new Point(22, 12) });
        header.Controls.Add(new Label { Text = $"{Product.Role}安裝", Font = new Font(Font.FontFamily, 12f), AutoSize = true, Location = new Point(25, 52) });
        outer.Controls.Add(header);

        _body = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false, Padding = new Padding(22, 14, 22, 8), Width = 560 };
        outer.Controls.Add(_body);

        if (Product.IsTeacher)
        {
            Note("將安裝教師端程式，設定防火牆（TCP 47800、47801、47803），並在桌面與開始功能表建立捷徑。");
            Note("學生端安裝後會自動出現在座位圖上，不需要額外設定。");
            _openAfter = new CheckBox { Text = "安裝完成後開啟教師端", Checked = true, AutoSize = true, Margin = new Padding(0, 10, 0, 0) };
            _body.Controls.Add(_openAfter);
        }
        else
        {
            var o = StudentOptions.LoadExisting();
            Note("安裝後學生端會在開機時自動執行，並自動在區網中找到教師端。以下設定都可以留空。");
            _pcName = Field($"電腦名稱（顯示在老師的座位圖；空白則使用「{Environment.MachineName}」）", o.PcName);
            _pcName.MaxLength = 30;
            _room = Field("教室代碼（需與教師端相同；同一區網只有一間電腦教室時用預設值即可）", o.Room);
            var adv = new CheckBox { Text = "進階設定", AutoSize = true, Margin = new Padding(0, 10, 0, 0) };
            _body.Controls.Add(adv);
            var advPanel = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false, Margin = new Padding(0) };
            _teacher = Field("教師機 IP（空白＝自動尋找）", o.Teacher, advPanel);
            _key = Field("配對金鑰（只有教師端啟用配對金鑰時才需要）", o.Key, advPanel);
            _body.Controls.Add(advPanel);
            advPanel.Visible = adv.Checked = o.Teacher.Length > 0 || o.Key.Length > 0;
            adv.CheckedChanged += (_, _) => advPanel.Visible = adv.Checked;
        }
        Note("安裝位置：" + Product.InstallDir, Soft);

        _status = new Label { AutoSize = true, MaximumSize = new Size(516, 0), Margin = new Padding(0, 12, 0, 0) };
        _bar = new ProgressBar { Style = ProgressBarStyle.Marquee, Width = 516, Height = 12, Visible = false };
        _body.Controls.Add(_status);
        _body.Controls.Add(_bar);

        _install = Btn("安裝", Mint, (_, _) => Install());
        _cancel = Btn("取消", Gray, (_, _) => Close());
        var buttons = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, Width = 516, Height = 52, Margin = new Padding(0, 10, 0, 0) };
        buttons.Controls.Add(_cancel);
        buttons.Controls.Add(_install);
        _body.Controls.Add(buttons);

        var footer = new LinkLabel { Text = "Made by 阿剛老師　｜　非商業授權 PolyForm Noncommercial 1.0.0，禁止販售", AutoSize = true, ForeColor = Soft, LinkColor = Color.FromArgb(0xC0, 0x4A, 0x7A), Margin = new Padding(0, 4, 0, 4) };
        footer.Links.Add(footer.Text.IndexOf("阿剛老師", StringComparison.Ordinal), 4);
        footer.LinkClicked += (_, _) => Process.Start(new ProcessStartInfo("https://kentxchang.blogspot.tw") { UseShellExecute = true });
        _body.Controls.Add(footer);

        Controls.Add(outer);
        AcceptButton = _install;
        CancelButton = _cancel;
        ResumeLayout(false);
        PerformLayout();
        Load += (_, _) => header.Width = _body.Width;
    }

    void Note(string text, Color? color = null) =>
        _body.Controls.Add(new Label { Text = text, AutoSize = true, MaximumSize = new Size(516, 0), ForeColor = color ?? Ink, Margin = new Padding(0, 4, 0, 4) });

    TextBox Field(string label, string value, FlowLayoutPanel parent = null)
    {
        parent ??= _body;
        parent.Controls.Add(new Label { Text = label, AutoSize = true, MaximumSize = new Size(516, 0), Margin = new Padding(0, 10, 0, 2) });
        var box = new TextBox { Text = value, Width = 516 };
        parent.Controls.Add(box);
        return box;
    }

    static Button Btn(string text, Color color, EventHandler click)
    {
        var b = new Button { Text = text, BackColor = color, FlatStyle = FlatStyle.Flat, AutoSize = true, MinimumSize = new Size(110, 38), Margin = new Padding(8, 0, 0, 0) };
        b.FlatAppearance.BorderColor = Color.FromArgb(0xC8, 0xC8, 0xC8);
        b.Click += click;
        return b;
    }

    async void Install()
    {
        if (_done) { Close(); return; }
        var opt = new StudentOptions();
        if (!Product.IsTeacher)
        {
            opt.PcName = _pcName.Text.Trim(); opt.Room = _room.Text.Trim(); opt.Teacher = _teacher.Text.Trim(); opt.Key = _key.Text.Trim();
            if (opt.PcName.Any(char.IsControl)) { Error("電腦名稱不可包含特殊控制字元。"); return; }
        }
        else if (Process.GetProcessesByName("TeacherConsole").Length > 0 &&
                 MessageBox.Show(this, "教師端正在執行，安裝前會將它關閉。要繼續嗎？", Text, MessageBoxButtons.OKCancel, MessageBoxIcon.Warning) != DialogResult.OK) return;

        foreach (Control c in _body.Controls) if (c is TextBox or CheckBox or FlowLayoutPanel { FlowDirection: FlowDirection.TopDown }) c.Enabled = false;
        _install.Enabled = _cancel.Enabled = false;
        _bar.Visible = true;
        try
        {
            await Task.Run(() => Installer.Install(opt, s => BeginInvoke(new Action(() => _status.Text = s))));
            _done = true;
            _status.Text = Product.IsTeacher
                ? "✅ 安裝完成！可從桌面的「電腦教室廣播（教師端）」開啟。"
                : "✅ 安裝完成！學生端已開始執行，教師端開啟後就會看到這台電腦。";
            _install.Text = "完成";
            _install.Enabled = true;
            if (Product.IsTeacher && _openAfter.Checked)
                // 透過檔案總管開啟，讓教師端以一般權限（而不是安裝程式的系統管理員權限）執行
                Process.Start("explorer.exe", "\"" + Path.Combine(Product.InstallDir, Product.MainExe) + "\"");
        }
        catch (Exception ex)
        {
            _status.Text = "";
            Error("安裝失敗：\n" + ex.Message);
            _cancel.Enabled = true;
        }
        finally { _bar.Visible = false; }
    }

    void Error(string msg) => MessageBox.Show(this, msg, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
}
