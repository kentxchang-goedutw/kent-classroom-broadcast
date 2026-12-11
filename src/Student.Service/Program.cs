using ClassroomBroadcast.Service;
using ClassroomBroadcast.Shared;

// 用法：
//   StudentService.exe                     以 Windows 服務執行（由安裝程式註冊）
//   StudentService.exe --console [--agent 路徑]  開發測試：以一般程式執行，並以子程序啟動學生端程式
//   StudentService.exe config --room ROOM1 --key 金鑰 [--teacher 192.168.1.10]
//                                          寫入設定檔（需系統管理員權限）
if (args.Length > 0 && args[0] == "config")
    return ConfigCommand.Run(args);

Log.FilePath = Path.Combine(StudentConfig.Dir, "logs", "service.log");
bool console = args.Contains("--console");
var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddWindowsService(o => o.ServiceName = "ClassroomBroadcastStudent");
int ai = Array.IndexOf(args, "--agent");
builder.Services.AddSingleton(new ServiceOptions(console, ai >= 0 && ai + 1 < args.Length ? args[ai + 1] : null));
builder.Services.AddHostedService<StudentWorker>();
builder.Build().Run();
return 0;

public record ServiceOptions(bool ConsoleMode, string? AgentPath);
