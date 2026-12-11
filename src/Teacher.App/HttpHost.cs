using System.Collections.Concurrent;
using System.Text.Json;
using ClassroomBroadcast.Shared;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.Logging;

namespace ClassroomBroadcast.Teacher;

/// <summary>
/// 教師端 HTTPS 伺服器：提供派送檔案下載、接收學生作業上傳。
/// 下載同時最多 10 台，避免教師機網路瞬間壅塞。
/// </summary>
public sealed class HttpHost
{
    public const long MaxSendBytes = 200L * 1024 * 1024;
    readonly ConcurrentDictionary<string, (string Path, string Token)> _files = new();
    readonly SemaphoreSlim _downloadSlots = new(10);
    WebApplication? _app;

    /// <summary>上傳作業時呼叫（token, 作業代號, 座號, 姓名, 檔名, 大小）：驗證後回傳存檔路徑或錯誤。</summary>
    public Func<string, string, string, string, string, long, (string? SavePath, string? Error)>? PrepareUpload;
    public Action<string, string, string, string, string>? UploadCompleted; // token, 作業代號, 座號, 姓名, 存檔名

    public async Task Start(System.Security.Cryptography.X509Certificates.X509Certificate2 cert)
    {
        var b = WebApplication.CreateSlimBuilder();
        b.Logging.ClearProviders();
        b.WebHost.ConfigureKestrel(k =>
        {
            k.ListenAnyIP(Ports.Http, l => { l.UseHttps(cert); l.Protocols = HttpProtocols.Http1; });
            k.Limits.MaxRequestBodySize = 600L * 1024 * 1024;
        });
        var app = b.Build();

        app.MapGet("/files/{id}", async (HttpContext ctx, string id, string t) =>
        {
            if (!_files.TryGetValue(id, out var f) || f.Token != t || !File.Exists(f.Path)) { ctx.Response.StatusCode = 404; return; }
            await _downloadSlots.WaitAsync(ctx.RequestAborted);
            try
            {
                ctx.Response.ContentType = "application/octet-stream";
                ctx.Response.ContentLength = new FileInfo(f.Path).Length;
                await using var fs = File.OpenRead(f.Path);
                await fs.CopyToAsync(ctx.Response.Body, ctx.RequestAborted);
            }
            finally { _downloadSlots.Release(); }
        });

        app.MapPost("/upload", async (HttpContext ctx, string a, string t, string name, string seat, string student) =>
        {
            long len = ctx.Request.ContentLength ?? -1;
            var (path, error) = PrepareUpload?.Invoke(t, a, seat, student, name, len) ?? (null, "伺服器尚未就緒");
            if (path == null) { ctx.Response.StatusCode = 400; await ctx.Response.WriteAsync(error ?? "無法上傳"); return; }
            var tmp = path + ".uploading";
            try
            {
                await using (var fs = File.Create(tmp)) await ctx.Request.Body.CopyToAsync(fs, ctx.RequestAborted);
                File.Move(tmp, path, true);
            }
            catch
            {
                try { File.Delete(tmp); } catch { }
                throw;
            }
            UploadCompleted?.Invoke(t, a, seat, student, Path.GetFileName(path));
            await ctx.Response.WriteAsync(JsonSerializer.Serialize(new { ok = true, savedName = Path.GetFileName(path) }));
        });

        await app.StartAsync();
        _app = app;
        Log.Info("HTTPS 伺服器啟動於埠 " + Ports.Http);
    }

    /// <summary>登記一個可下載的檔案，回傳相對網址。</summary>
    public (string Id, string Url) Publish(string path)
    {
        var id = Guid.NewGuid().ToString("N");
        var token = Auth.NewToken();
        _files[id] = (path, token);
        return (id, $"/files/{id}?t={token}");
    }

    public async Task Stop() { if (_app != null) await _app.StopAsync(); }
}
