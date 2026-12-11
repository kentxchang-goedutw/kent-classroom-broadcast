using System.Diagnostics;
using ClassroomBroadcast.Media;
using ClassroomBroadcast.Shared;

namespace ClassroomBroadcast.Teacher;

/// <summary>
/// 教師畫面廣播：擷取 → 轉 NV12 → H.264 軟體編碼（只做一次）→ 分送給每位學生。
/// 學生網路慢時只丟他自己的影格並從下一個關鍵幀接上。
/// CPU 不夠時自動降低每秒張數（最低 5 張），仍不足再把解析度降到 720p；負載下降後恢復。
/// </summary>
public sealed class Broadcaster
{
    readonly Func<IEnumerable<StudentSession>> _viewers;
    Thread? _thread;
    volatile bool _stop;
    volatile bool _forceKey;
    AudioCapture? _audio;

    public bool Running => _thread != null;
    public int TargetFps { get; private set; }
    public int CurrentFps { get; private set; }
    public string Resolution { get; private set; } = "";
    public event Action? StatsChanged;

    public Broadcaster(Func<IEnumerable<StudentSession>> viewers) => _viewers = viewers;

    public void ForceKey() => _forceKey = true;

    public void Start(MonitorInfo monitor, IntPtr window, int fps, bool audio, bool mic)
    {
        Stop();
        _stop = false;
        TargetFps = CurrentFps = Math.Clamp(fps, 1, 30);
        _thread = new Thread(() => Loop(monitor, window)) { IsBackground = true, Name = "Broadcast", Priority = ThreadPriority.AboveNormal };
        _thread.Start();
        if (audio || mic)
        {
            try { _audio = new AudioCapture(mic, SendAudio); }
            catch (Exception ex) { Log.Error("無法擷取聲音", ex); }
        }
    }

    public void Stop()
    {
        _stop = true;
        _thread?.Join(2000);
        _thread = null;
        _audio?.Dispose();
        _audio = null;
    }

    void SendAudio(byte[] pcm)
    {
        var f = new Frame(FrameKind.Audio, pcm);
        foreach (var s in _viewers()) s.Conn?.SendMedia(f);
    }

    /// <summary>把一個影格送給所有觀看者（也用於轉播學生示範畫面）。回傳是否有人需要關鍵幀。</summary>
    public static bool Distribute(IEnumerable<StudentSession> viewers, byte[] packet)
    {
        bool key = VideoPacket.IsKey(packet);
        bool needKey = false;
        var f = new Frame(FrameKind.Video, packet);
        foreach (var s in viewers)
        {
            var c = s.Conn;
            if (c == null) continue;
            if (s.NeedKey && !key) { needKey = true; continue; }
            if (key) { s.NeedKey = false; c.ClearMedia(); }
            if (!c.SendMedia(f)) { s.NeedKey = true; needKey = true; }
        }
        return needKey;
    }

    void Loop(MonitorInfo mon, IntPtr window)
    {
        int full = 0;           // 0 = 原解析度，1 = 720p
        ScreenCapture? cap = null;
        H264Encoder? enc = null;
        byte[] nv12 = [];
        var sw = Stopwatch.StartNew();
        double avgWork = 0;
        DateTime lastAdjust = DateTime.UtcNow;
        long next = 0;
        try
        {
            while (!_stop)
            {
                if (enc == null || enc.Fps != CurrentFps)
                {
                    cap?.Dispose(); enc?.Dispose();
                    double srcW = mon.Bounds.Width, srcH = mon.Bounds.Height;
                    if (window != IntPtr.Zero && Native.IsWindow(window))
                    {
                        var r = Native.WindowBounds(window);
                        srcW = Math.Min(r.Width, mon.Bounds.Width); srcH = Math.Min(r.Height, mon.Bounds.Height);
                    }
                    double scale = full == 1 ? Math.Min(1.0, 720.0 / srcH) : Math.Min(1.0, 1920.0 / srcW);
                    int w = Math.Max(64, (int)(srcW * scale)) & ~1, h = Math.Max(64, (int)(srcH * scale)) & ~1;
                    cap = new ScreenCapture(mon, w, h) { Window = window };
                    int bitrate = (int)Math.Clamp(w * h * CurrentFps * 0.12, 500_000, 8_000_000);
                    enc = new H264Encoder(w, h, CurrentFps, bitrate);
                    nv12 = new byte[Yuv.Nv12Size(w, h)];
                    Resolution = $"{w}×{h}";
                    _forceKey = true;
                    StatsChanged?.Invoke();
                }

                long t0 = sw.ElapsedMilliseconds;
                cap!.Capture();
                Yuv.BgraToNv12(cap.Output.Bits, cap.Output.Stride, enc.Width, enc.Height, nv12);
                bool force = _forceKey; _forceKey = false;
                var viewers = _viewers().ToList();
                foreach (var p in enc.Encode(nv12, force))
                    if (Distribute(viewers, p)) _forceKey = true;
                long work = sw.ElapsedMilliseconds - t0;

                // 自動調整：處理時間超過每張可用時間的 80% → 降低；低於 40% 持續 10 秒 → 回升
                int interval = 1000 / CurrentFps;
                avgWork = avgWork * 0.8 + work * 0.2;
                var since = (DateTime.UtcNow - lastAdjust).TotalSeconds;
                if (avgWork > interval * 0.8 && since > 3)
                {
                    if (CurrentFps > 5) CurrentFps = Math.Max(5, CurrentFps - Math.Max(1, CurrentFps / 4));
                    else if (full == 0) { full = 1; enc.Dispose(); enc = null; }
                    lastAdjust = DateTime.UtcNow;
                    Log.Info($"CPU 負載高，自動調整為每秒 {CurrentFps} 張{(full == 1 ? "、720p" : "")}");
                    StatsChanged?.Invoke();
                }
                else if (avgWork < interval * 0.4 && since > 10 && (CurrentFps < TargetFps || full == 1))
                {
                    if (full == 1 && avgWork < interval * 0.2) { full = 0; enc.Dispose(); enc = null; }
                    else if (CurrentFps < TargetFps) CurrentFps = Math.Min(TargetFps, CurrentFps + Math.Max(1, CurrentFps / 4));
                    lastAdjust = DateTime.UtcNow;
                    StatsChanged?.Invoke();
                }

                next += 1000 / CurrentFps;
                long wait = next - sw.ElapsedMilliseconds;
                if (wait > 0) Thread.Sleep((int)wait); else next = sw.ElapsedMilliseconds;
            }
        }
        catch (Exception ex) { Log.Error("廣播錯誤", ex); }
        finally
        {
            enc?.Dispose();
            cap?.Dispose();
        }
    }
}
