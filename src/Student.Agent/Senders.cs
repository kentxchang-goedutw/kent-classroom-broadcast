using System.Security.Cryptography;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ClassroomBroadcast.Media;
using ClassroomBroadcast.Shared;

namespace ClassroomBroadcast.Agent;

/// <summary>監看：依教師設定的間隔截圖（JPEG），畫面沒變化就不重送。</summary>
sealed class ScreenshotSender(Action<Frame> send)
{
    CancellationTokenSource? _cts;

    public void Start(MonitorStartData d)
    {
        Stop();
        var cts = _cts = new CancellationTokenSource();
        _ = Task.Run(async () =>
        {
            byte[]? lastHash = null;
            DateTime lastSent = DateTime.MinValue;
            while (!cts.IsCancellationRequested)
            {
                try
                {
                    var jpeg = Capture(Math.Clamp(d.MaxWidth, 160, 1920), Math.Clamp(d.Quality, 30, 95));
                    var hash = SHA256.HashData(jpeg);
                    if (lastHash == null || !hash.AsSpan().SequenceEqual(lastHash) || DateTime.UtcNow - lastSent > TimeSpan.FromSeconds(30))
                    {
                        send(new Frame(FrameKind.Screenshot, jpeg));
                        lastHash = hash; lastSent = DateTime.UtcNow;
                    }
                }
                catch (Exception ex) { Log.Error("截圖失敗", ex); }
                try { await Task.Delay(Math.Clamp(d.IntervalMs, 500, 60000), cts.Token); } catch { }
            }
        });
    }

    public void Stop() { _cts?.Cancel(); _cts = null; }

    static byte[] Capture(int maxWidth, int quality)
    {
        var mon = Native.Monitors()[0];
        using var dib = ScreenCapture.Snapshot(mon, maxWidth);
        var src = BitmapSource.Create(dib.Width, dib.Height, 96, 96, PixelFormats.Bgr32, null, dib.Bits, dib.Stride * dib.Height, dib.Stride);
        var enc = new JpegBitmapEncoder { QualityLevel = quality };
        enc.Frames.Add(BitmapFrame.Create(src));
        using var ms = new MemoryStream();
        enc.Save(ms);
        return ms.ToArray();
    }
}

/// <summary>學生示範／遠端操作：把自己的畫面編碼成 H.264 送給教師（示範時由教師轉播給全班）。</summary>
sealed class DemoSender(Action<Frame> send)
{
    CancellationTokenSource? _cts;
    volatile bool _forceKey;

    public void ForceKey() => _forceKey = true;

    public void Start()
    {
        Stop();
        var cts = _cts = new CancellationTokenSource();
        var t = new Thread(() =>
        {
            try
            {
                var mon = Native.Monitors()[0];
                double scale = Math.Min(1.0, 1280.0 / mon.Bounds.Width);
                int w = (int)(mon.Bounds.Width * scale) & ~1, h = (int)(mon.Bounds.Height * scale) & ~1;
                const int fps = 10;
                using var cap = new ScreenCapture(mon, w, h);
                using var enc = new H264Encoder(w, h, fps, 1_500_000);
                var nv12 = new byte[Yuv.Nv12Size(w, h)];
                bool first = true;
                var sw = System.Diagnostics.Stopwatch.StartNew();
                long next = 0;
                while (!cts.IsCancellationRequested)
                {
                    cap.Capture();
                    Yuv.BgraToNv12(cap.Output.Bits, cap.Output.Stride, w, h, nv12);
                    foreach (var p in enc.Encode(nv12, first || _forceKey)) send(new Frame(FrameKind.DemoVideo, p));
                    first = false; _forceKey = false;
                    next += 1000 / fps;
                    var wait = next - sw.ElapsedMilliseconds;
                    if (wait > 0) Thread.Sleep((int)wait); else next = sw.ElapsedMilliseconds;
                }
            }
            catch (Exception ex) { Log.Error("示範畫面編碼失敗", ex); }
        }) { IsBackground = true, Name = "Demo" };
        t.Start();
    }

    public void Stop() { _cts?.Cancel(); _cts = null; }
}
