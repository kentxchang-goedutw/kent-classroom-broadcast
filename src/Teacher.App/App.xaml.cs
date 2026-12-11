using System.Windows;
using ClassroomBroadcast.Shared;

namespace ClassroomBroadcast.Teacher;

public partial class App : Application
{
    static Mutex? _single;

    protected override void OnStartup(StartupEventArgs e)
    {
        _single = new Mutex(true, @"Local\ClassroomBroadcastTeacher", out bool first);
        if (!first)
        {
            MessageBox.Show("教師端程式已經在執行中。", "電腦教室廣播", MessageBoxButton.OK, MessageBoxImage.Information);
            Shutdown();
            return;
        }
        Log.FilePath = Path.Combine(TeacherSettings.Dir, "logs", "teacher.log");
        DispatcherUnhandledException += (_, ex) =>
        {
            Log.Error("未處理的錯誤", ex.Exception);
            MessageBox.Show(ex.Exception.Message, "發生錯誤", MessageBoxButton.OK, MessageBoxImage.Warning);
            ex.Handled = true;
        };
        base.OnStartup(e);
    }
}
