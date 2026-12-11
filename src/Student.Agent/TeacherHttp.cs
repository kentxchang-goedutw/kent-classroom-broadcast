using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using ClassroomBroadcast.Shared;

namespace ClassroomBroadcast.Agent;

public record UploadResult(bool Ok, string? Error, string? SavedName);

/// <summary>以 HTTPS 向教師機下載派送檔案、上傳作業。只信任教師機的憑證指紋。</summary>
sealed class TeacherHttp
{
    readonly Func<AgentConfigData> _cfg;
    HttpClient? _client;
    string _thumb = "";

    public TeacherHttp(Func<AgentConfigData> cfg) => _cfg = cfg;

    public static string ClassFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "上課資料");

    HttpClient Client()
    {
        var c = _cfg();
        if (_client != null && _thumb == c.Thumbprint) return _client;
        _thumb = c.Thumbprint;
        var handler = new HttpClientHandler
        {
            ServerCertificateCustomValidationCallback = (_, cert, _, _) =>
                cert != null && string.Equals(cert.GetCertHashString(HashAlgorithmName.SHA256), _thumb, StringComparison.OrdinalIgnoreCase),
        };
        _client = new HttpClient(handler) { Timeout = TimeSpan.FromMinutes(30) };
        return _client;
    }

    string Base() { var c = _cfg(); return $"https://{c.TeacherHost}:{c.HttpPort}"; }

    public async Task<string> Download(DownloadData d, Action<int> progress)
    {
        Directory.CreateDirectory(ClassFolder);
        var name = SafeName.File(d.FileName);
        var path = Path.Combine(ClassFolder, name);
        for (int i = 1; File.Exists(path); i++)
            path = Path.Combine(ClassFolder, $"{Path.GetFileNameWithoutExtension(name)} ({i}){Path.GetExtension(name)}");
        using var resp = await Client().GetAsync(Base() + d.Url, HttpCompletionOption.ResponseHeadersRead);
        resp.EnsureSuccessStatusCode();
        await using var src = await resp.Content.ReadAsStreamAsync();
        await using var dst = File.Create(path);
        var buf = new byte[81920];
        long total = 0; int lastPct = -1, n;
        while ((n = await src.ReadAsync(buf)) > 0)
        {
            await dst.WriteAsync(buf.AsMemory(0, n));
            total += n;
            int pct = d.Size > 0 ? (int)(total * 100 / d.Size) : 0;
            if (pct / 10 != lastPct / 10) { lastPct = pct; progress(pct); }
        }
        return path;
    }

    public async Task<UploadResult> Upload(string homeworkId, string seat, string student, string file, IProgress<int>? progress)
    {
        var c = _cfg();
        if (!c.Connected) return new(false, "尚未連線到老師的電腦", null);
        var url = $"{Base()}/upload?a={Uri.EscapeDataString(homeworkId)}&t={Uri.EscapeDataString(c.UploadToken)}&name={Uri.EscapeDataString(Path.GetFileName(file))}" +
                  $"&seat={Uri.EscapeDataString(seat)}&student={Uri.EscapeDataString(student)}";
        await using var fs = File.OpenRead(file);
        var content = new ProgressContent(fs, progress);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        using var resp = await Client().PostAsync(url, content);
        var body = await resp.Content.ReadAsStringAsync();
        if (!resp.IsSuccessStatusCode) return new(false, string.IsNullOrWhiteSpace(body) ? resp.ReasonPhrase : body, null);
        var r = System.Text.Json.JsonSerializer.Deserialize<UploadResult>(body, Msg.Json);
        return r ?? new(true, null, null);
    }

    public static void ClearClassFolder()
    {
        if (!Directory.Exists(ClassFolder)) return;
        foreach (var f in Directory.GetFiles(ClassFolder)) try { File.Delete(f); } catch { }
        foreach (var d in Directory.GetDirectories(ClassFolder)) try { Directory.Delete(d, true); } catch { }
    }

    sealed class ProgressContent(Stream src, IProgress<int>? progress) : HttpContent
    {
        protected override async Task SerializeToStreamAsync(Stream stream, System.Net.TransportContext? context)
        {
            var buf = new byte[81920];
            long sent = 0, len = src.Length; int n;
            while ((n = await src.ReadAsync(buf)) > 0)
            {
                await stream.WriteAsync(buf.AsMemory(0, n));
                sent += n;
                progress?.Report(len == 0 ? 100 : (int)(sent * 100 / len));
            }
        }
        protected override bool TryComputeLength(out long length) { length = src.Length; return true; }
    }
}
