using System.Text;

namespace ClassroomBroadcast.Teacher;

/// <summary>上課紀錄：記錄本節課的操作（廣播、鎖定、派送、作業繳交…）。</summary>
public static class ClassLog
{
    public static string Dir => Path.Combine(TeacherSettings.Dir, "上課紀錄");
    public static string Today => Path.Combine(Dir, $"{DateTime.Now:yyyy-MM-dd}.txt");
    public static event Action<string>? Added;

    public static void Add(string text)
    {
        var line = $"{DateTime.Now:HH:mm:ss}  {text}";
        try
        {
            Directory.CreateDirectory(Dir);
            File.AppendAllText(Today, line + Environment.NewLine, Encoding.UTF8);
        }
        catch { }
        Added?.Invoke(line);
    }
}
