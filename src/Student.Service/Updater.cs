using System.Diagnostics;
using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;
using ClassroomBroadcast.Shared;

namespace ClassroomBroadcast.Service;

/// <summary>
/// 自動更新：從教師機下載新版學生端壓縮檔，解壓後由批次檔停止服務、覆蓋檔案、重新啟動服務。
/// 只接受已通過配對驗證的教師機（以憑證指紋確認）。
/// </summary>
static class Updater
{
    public static async Task Run(UpdateData d, string host, int port, string thumbprint)
    {
        var dir = Path.Combine(StudentConfig.Dir, "update");
        var staging = Path.Combine(dir, "staging");
        if (Directory.Exists(dir)) Directory.Delete(dir, true);
        Directory.CreateDirectory(staging);
        var zip = Path.Combine(dir, "student.zip");

        using (var http = new HttpClient(new HttpClientHandler
        {
            ServerCertificateCustomValidationCallback = (_, cert, _, _) =>
                cert != null && string.Equals(cert.GetCertHashString(HashAlgorithmName.SHA256), thumbprint, StringComparison.OrdinalIgnoreCase),
        }) { Timeout = TimeSpan.FromMinutes(10) })
        {
            await using var src = await http.GetStreamAsync($"https://{host}:{port}{d.Url}");
            await using var dst = File.Create(zip);
            await src.CopyToAsync(dst);
        }
        ZipFile.ExtractToDirectory(zip, staging, true);
        // 壓縮檔內可能多包一層資料夾
        var root = File.Exists(Path.Combine(staging, "StudentService.exe")) ? staging
            : Directory.GetDirectories(staging).FirstOrDefault(x => File.Exists(Path.Combine(x, "StudentService.exe")))
              ?? throw new InvalidDataException("更新檔中找不到 StudentService.exe");

        var install = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar);
        var cmd = Path.Combine(dir, "update.cmd");
        File.WriteAllText(cmd, $"""
            @echo off
            timeout /t 2 /nobreak >nul
            sc stop ClassroomBroadcastStudent >nul
            timeout /t 5 /nobreak >nul
            taskkill /f /im StudentAgent.exe >nul 2>&1
            taskkill /f /im StudentService.exe >nul 2>&1
            robocopy "{root}" "{install}" /E /R:5 /W:2 >nul
            sc start ClassroomBroadcastStudent >nul
            """);
        Log.Info($"下載更新 {d.Version} 完成，準備安裝");
        Process.Start(new ProcessStartInfo("cmd.exe", $"/c \"{cmd}\"") { CreateNoWindow = true, UseShellExecute = false, WorkingDirectory = dir });
    }
}
