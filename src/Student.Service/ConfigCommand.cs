using System.Security.AccessControl;
using System.Security.Principal;
using ClassroomBroadcast.Shared;

namespace ClassroomBroadcast.Service;

static class ConfigCommand
{
    public static int Run(string[] args)
    {
        var cfg = JsonFile.Load<StudentConfig>(StudentConfig.FilePath);
        for (int i = 1; i + 1 < args.Length; i += 2)
        {
            switch (args[i])
            {
                case "--room": cfg.RoomCode = args[i + 1]; break;
                case "--key": cfg.PairingKey = args[i + 1] is "-" ? "" : args[i + 1].Trim(); break;
                case "--teacher": cfg.TeacherHost = args[i + 1] is "auto" or "-" ? "" : args[i + 1]; break;
                case "--name": cfg.PcName = args[i + 1].Trim().Length == 0 ? "" : StudentConfig.CleanPcName(args[i + 1]) ?? throw new ArgumentException($"電腦名稱需為 1～{StudentConfig.MaxPcName} 字"); break;
                case "--unlock-after": cfg.UnlockAfterDisconnectSeconds = int.Parse(args[i + 1]); break;
            }
        }
        JsonFile.Save(StudentConfig.FilePath, cfg);
        Protect(StudentConfig.FilePath);
        Console.WriteLine($"已寫入 {StudentConfig.FilePath}（教室代碼 {cfg.RoomCode}，教師機 {(cfg.TeacherHost == "" ? "自動尋找" : cfg.TeacherHost)}，" +
            $"配對金鑰 {(cfg.PairingKey == "" ? "未使用" : "已設定")}，電腦名稱 {(cfg.PcName == "" ? Environment.MachineName : cfg.PcName)}）");
        return 0;
    }

    /// <summary>設定檔只允許 SYSTEM 與系統管理員讀寫，學生無法讀取配對金鑰。</summary>
    public static void Protect(string path)
    {
        var sec = new FileSecurity();
        sec.SetAccessRuleProtection(true, false);
        sec.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), FileSystemRights.FullControl, AccessControlType.Allow));
        sec.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), FileSystemRights.FullControl, AccessControlType.Allow));
        new FileInfo(path).SetAccessControl(sec);
    }
}
