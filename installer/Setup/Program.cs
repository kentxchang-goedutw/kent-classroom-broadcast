using System;
using System.Diagnostics;
using System.IO;
using System.Windows.Forms;

namespace ClassroomBroadcast.Setup;

static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        if (Product.HasPayload) { Application.Run(new SetupForm()); return; }
        Uninstall(args.Length > 0 && args[0] == "/run");
    }

    /// <summary>
    /// 不含程式檔的版本就是移除程式（安裝時放在安裝資料夾中，名為 Uninstall.exe）。
    /// 因為要刪除自己所在的資料夾，先複製到暫存資料夾再執行。
    /// </summary>
    static void Uninstall(bool fromTemp)
    {
        var self = Application.ExecutablePath;
        if (!fromTemp)
        {
            var note = Product.IsTeacher ? "\n\n教師的設定、座位圖與作業資料會保留。" : "";
            if (MessageBox.Show($"確定要移除「{Product.DisplayName}」嗎？{note}", "移除程式", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            var tmp = Path.Combine(Path.GetTempPath(), $"cb-uninstall-{Guid.NewGuid():N}.exe");
            File.Copy(self, tmp);
            Process.Start(tmp, "/run");
            return;
        }
        // 老師啟用程式黑名單時，學生端服務每秒關閉一次禁止的程式；先等一下，確保移除動作開始前就會被關閉
        if (!Product.IsTeacher) System.Threading.Thread.Sleep(2000);
        try
        {
            Cursor.Current = Cursors.WaitCursor;
            Installer.Uninstall(Product.InstallDir);
            MessageBox.Show($"「{Product.DisplayName}」已移除。", "移除程式", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show("移除時發生錯誤：\n" + ex.Message, "移除程式", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        // 結束後刪除暫存的自己
        Process.Start(new ProcessStartInfo("cmd.exe", $"/c ping 127.0.0.1 -n 3 >nul & del \"{self}\"") { CreateNoWindow = true, UseShellExecute = false });
    }
}
