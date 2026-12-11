using System.Text.Json;
using System.Text.Json.Serialization;

namespace ClassroomBroadcast.Shared;

/// <summary>網路與管道共用的固定連接埠與名稱。</summary>
public static class Ports
{
    public const int Control = 47800;   // 教師端 TCP+TLS 控制通道
    public const int Http = 47801;      // 教師端 HTTPS（派送檔案、交作業）
    public const int Beacon = 47802;    // UDP 探索廣播
    public const string AgentPipe = "ClassroomBroadcast.Agent";
}

/// <summary>每個框架的種類。控制訊息以 JSON 傳送，影像/聲音以二進位傳送。</summary>
public enum FrameKind : byte
{
    Json = 0,
    Video = 1,        // 教師廣播 H.264 影格（或學生示範影格經教師轉送）
    Screenshot = 2,   // 學生監看截圖（JPEG）
    Audio = 3,        // 教師廣播聲音（PCM）
    DemoVideo = 4,    // 學生示範：學生 → 教師的 H.264 影格
}

/// <summary>所有控制訊息的類型名稱。</summary>
public static class T
{
    // 連線/驗證
    public const string Hello = "hello", Challenge = "challenge", Proof = "proof", Welcome = "welcome", Denied = "denied";
    public const string Heartbeat = "heartbeat", AgentConfig = "agentConfig";
    // 廣播
    public const string BroadcastStart = "broadcastStart", BroadcastStop = "broadcastStop", KeyFrameRequest = "keyFrameRequest";
    public const string DemoStart = "demoStart", DemoStop = "demoStop";
    // 鎖定
    public const string Lock = "lock", Unlock = "unlock", LockRestored = "lockRestored";
    // 監看
    public const string MonitorStart = "monitorStart", MonitorStop = "monitorStop";
    // 派送
    public const string Download = "download", DownloadProgress = "downloadProgress", OpenUrl = "openUrl", RunProgram = "runProgram", ClearFiles = "clearFiles";
    // 文字
    public const string Marquee = "marquee", MarqueeStop = "marqueeStop", Message = "message";
    // 收作業（老師開始收作業時，學生端自動跳出上傳視窗；停止時關閉）
    public const string Homework = "homework", HomeworkStop = "homeworkStop";
    // 互動
    public const string Timer = "timer", TimerStop = "timerStop";
    // 系統
    public const string Power = "power", NetRestrict = "netRestrict", AppBlock = "appBlock", UsbBlock = "usbBlock", Result = "result", Update = "update";
    // 自訂電腦名稱：PcName 雙向（老師改名 / 學生端回報）；PcNameChange 為學生端程式→服務；NamePassword 為老師下發的改名密碼雜湊
    public const string PcName = "pcName", PcNameChange = "pcNameChange", NamePassword = "namePassword";
}

public sealed class Msg
{
    [JsonPropertyName("t")] public string Type { get; set; } = "";
    [JsonPropertyName("d")] public JsonElement Data { get; set; }

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static Msg Create(string type, object? data = null) => new()
    {
        Type = type,
        Data = JsonSerializer.SerializeToElement(data ?? new { }, Json),
    };

    public TData Get<TData>() => Data.Deserialize<TData>(Json)!;

    public byte[] ToBytes() => JsonSerializer.SerializeToUtf8Bytes(this, Json);
    public static Msg FromBytes(ReadOnlySpan<byte> bytes) => JsonSerializer.Deserialize<Msg>(bytes, Json)!;
}

// ===== 訊息內容 =====

public record HelloData(string Machine, string Mac, string Version, string Nonce, string? PcName);
public record ChallengeData(string Nonce, string Proof);
public record ProofData(string Proof);
public record WelcomeData(int HttpPort, string UploadToken);
public record HeartbeatData(string? ForegroundTitle, bool LoggedOnUser);
public record AgentConfigData(string TeacherHost, int HttpPort, string Thumbprint, string UploadToken, bool Connected, string PcName);

public enum BroadcastMode { FullScreen, Window }
public record BroadcastStartData(BroadcastMode Mode, int Width, int Height, int Fps, bool Audio, string Title);

public record LockData(string Text, byte[]? Image);

public record MonitorStartData(int IntervalMs, int MaxWidth, int Quality);

public record DownloadData(string Id, string FileName, long Size, string Url, bool OpenAfter);
public record DownloadProgressData(string Id, int Percent, bool Done, string? Error);
public record OpenUrlData(string Url);
public record RunProgramData(string Path, string? Args);

public enum MarqueePosition { Top, Middle, Bottom }
public record MarqueeData(string Text, int Repeat, double FontSize, string Color, MarqueePosition Position);
public record MessageData(string Id, string From, DateTime Time, string Text);

public record HomeworkData(string Id, string Title, long MaxBytes);

public record TimerData(int Seconds, string Label);

public enum PowerAction { Shutdown, Restart, Logoff }
public record PowerData(PowerAction Action);
public record NetRestrictData(bool Enabled, List<string> AllowHosts);
public record AppBlockData(List<string> Blocked);
public record UsbBlockData(bool Blocked);
public record ResultData(string Of, bool Ok, string? Error);
public record UpdateData(string Url, string Version);
public record PcNameData(string Name);
public record PcNameChangeData(string Name, string Password);
public record NamePasswordData(string Salt, string Hash);
