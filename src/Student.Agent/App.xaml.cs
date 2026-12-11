using System.Windows;
using ClassroomBroadcast.Shared;

namespace ClassroomBroadcast.Agent;

public partial class App : Application
{
    static Mutex? _single;
    public static AgentCore Core { get; private set; } = null!;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        _single = new Mutex(true, @"Local\ClassroomBroadcastAgent", out bool first);
        if (!first) { Shutdown(); return; }
        Log.FilePath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ClassroomBroadcast", "agent.log");
        DispatcherUnhandledException += (_, ex) => { Log.Error("未處理的錯誤", ex.Exception); ex.Handled = true; };
        Core = new AgentCore(Dispatcher);
        Core.Start();
    }
}
