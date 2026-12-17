using System.Drawing;
using System.Windows.Forms;
using ClassroomBroadcast.Shared;

namespace ClassroomBroadcast.Agent;

/// <summary>系統匣圖示：顯示連線狀態與版本號，只提供「修改電腦名稱」。學生無法從這裡結束程式。</summary>
sealed class Tray
{
    static readonly string Version = "v" + typeof(Tray).Assembly.GetName().Version!.ToString(3);
    readonly NotifyIcon _icon;
    readonly ToolStripMenuItem _status;

    public Tray(AgentCore core)
    {
        var menu = new ContextMenuStrip { Font = new Font("Microsoft JhengHei UI", 10f) };
        _status = new ToolStripMenuItem("尚未連線到老師") { Enabled = false };
        menu.Items.Add(_status);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("🖥 修改電腦名稱（需老師密碼）", null, (_, _) => PcNameWindow.ShowWindow(core));
        _icon = new NotifyIcon { Icon = MakeIcon(Color.FromArgb(0xF8, 0xC8, 0xDC)), Text = $"電腦教室廣播（學生端）{Version}", ContextMenuStrip = menu, Visible = true };
    }

    public void SetStatus(bool connected, AgentConfigData c)
    {
        _status.Text = $"{c.PcName}｜" + (connected ? "已連線到老師" : "尚未連線到老師");
        _icon.Icon = MakeIcon(connected ? Color.FromArgb(0xBD, 0xE7, 0xD6) : Color.FromArgb(0xE6, 0xE6, 0xE6));
        _icon.Text = connected ? $"電腦教室廣播 {Version}：已連線（{c.PcName}）" : $"電腦教室廣播 {Version}：未連線";
    }

    static Icon MakeIcon(Color fill)
    {
        using var bmp = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.FillEllipse(new SolidBrush(fill), 1, 1, 30, 30);
            g.DrawEllipse(new Pen(Color.FromArgb(0x4A, 0x4A, 0x4A), 2), 2, 2, 28, 28);
            using var f = new Font("Microsoft JhengHei UI", 13f, FontStyle.Bold, GraphicsUnit.Pixel);
            var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
            g.DrawString("課", f, new SolidBrush(Color.FromArgb(0x4A, 0x4A, 0x4A)), new RectangleF(0, 1, 32, 32), sf);
        }
        return Icon.FromHandle(bmp.GetHicon());
    }
}
