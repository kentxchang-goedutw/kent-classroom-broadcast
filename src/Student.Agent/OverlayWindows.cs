using System.Runtime.InteropServices;
using System.Threading.Channels;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ClassroomBroadcast.Media;
using ClassroomBroadcast.Shared;

namespace ClassroomBroadcast.Agent;

/// <summary>鎖定畫面（每個螢幕一個）。</summary>
sealed class LockWindow : Window
{
    bool _allowClose;

    public LockWindow(LockData d, MonitorInfo mon)
    {
        WindowStyle = WindowStyle.None; ResizeMode = ResizeMode.NoResize; Topmost = true; ShowInTaskbar = false;
        Background = new SolidColorBrush(Color.FromRgb(0x3A, 0x36, 0x4A));
        Cursor = System.Windows.Input.Cursors.None;
        var panel = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
        if (d.Image is { Length: > 0 })
        {
            try
            {
                var img = new BitmapImage();
                img.BeginInit(); img.StreamSource = new MemoryStream(d.Image); img.CacheOption = BitmapCacheOption.OnLoad; img.EndInit();
                panel.Children.Add(new Image { Source = img, MaxHeight = 400, MaxWidth = 700, Margin = new Thickness(20) });
            }
            catch { }
        }
        panel.Children.Add(new TextBlock { Text = "🔒", FontSize = 64, HorizontalAlignment = HorizontalAlignment.Center, Foreground = new SolidColorBrush(Color.FromRgb(0xF8, 0xC8, 0xDC)) });
        panel.Children.Add(new TextBlock
        {
            Text = string.IsNullOrWhiteSpace(d.Text) ? "請注意老師" : d.Text, FontSize = 56, FontWeight = FontWeights.Bold,
            Foreground = new SolidColorBrush(Color.FromRgb(0xF8, 0xC8, 0xDC)), TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap, MaxWidth = 1400, FontFamily = new FontFamily("Microsoft JhengHei UI"),
        });
        Content = panel;
        SourceInitialized += (_, _) => WinUtil.PlacePixels(this, mon.Bounds);
        Closing += (_, e) => e.Cancel = !_allowClose;
    }

    public new void Close() { _allowClose = true; base.Close(); }
}

/// <summary>接收教師廣播：解碼 H.264 並顯示（全螢幕或視窗）。</summary>
sealed class BroadcastWindow : Window
{
    readonly Channel<byte[]> _queue = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(60) { FullMode = BoundedChannelFullMode.Wait });
    readonly Action _requestKey;
    readonly Image _image = new() { Stretch = Stretch.Uniform };
    readonly TextBlock _wait;
    WriteableBitmap? _bmp;
    bool _allowClose;
    public bool FullScreen { get; }

    public BroadcastWindow(BroadcastStartData d, Action requestKey)
    {
        _requestKey = requestKey;
        FullScreen = d.Mode == BroadcastMode.FullScreen;
        Title = string.IsNullOrWhiteSpace(d.Title) ? "老師廣播中" : d.Title;
        Background = Brushes.Black;
        RenderOptions.SetBitmapScalingMode(_image, BitmapScalingMode.HighQuality);
        _wait = new TextBlock { Text = "正在接收老師的畫面…", Foreground = Brushes.White, FontSize = 28, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        Content = new Grid { Children = { _image, _wait } };
        if (FullScreen)
        {
            WindowStyle = WindowStyle.None; ResizeMode = ResizeMode.NoResize; Topmost = true; ShowInTaskbar = false;
            var primary = Native.Monitors()[0];
            SourceInitialized += (_, _) => WinUtil.PlacePixels(this, primary.Bounds);
        }
        else
        {
            Width = 1024; Height = 640; WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }
        Closing += (_, e) => { if (!_allowClose) { e.Cancel = true; WindowState = WindowState.Minimized; } };
        var t = new Thread(DecodeLoop) { IsBackground = true, Name = "Decode" };
        t.Start();
    }

    public void Enqueue(byte[] packet)
    {
        if (!_queue.Writer.TryWrite(packet))
        {
            // 解碼跟不上：清空佇列，等下一個關鍵幀
            while (_queue.Reader.TryRead(out _)) { }
            _queue.Writer.TryWrite(Array.Empty<byte>());
            _requestKey();
        }
    }

    public void Stop()
    {
        _queue.Writer.TryComplete();
        _allowClose = true;
        Close();
    }

    unsafe void DecodeLoop()
    {
        H264Decoder? dec = null;
        IntPtr buf = IntPtr.Zero;
        int w = 0, h = 0;
        bool needKey = true;
        try
        {
            while (_queue.Reader.WaitToReadAsync().AsTask().Result)
            {
                while (_queue.Reader.TryRead(out var p))
                {
                    if (p.Length == 0) { needKey = true; continue; }
                    if (p.Length <= VideoPacket.HeaderSize) continue;
                    bool key = VideoPacket.IsKey(p);
                    if (needKey && !key) continue;
                    var (pw, ph) = VideoPacket.Size(p);
                    if (dec == null || pw != w || ph != h)
                    {
                        if (!key) { needKey = true; continue; }
                        dec?.Dispose();
                        if (buf != IntPtr.Zero) Marshal.FreeHGlobal(buf);
                        w = pw; h = ph;
                        dec = new H264Decoder(w, h);
                        buf = Marshal.AllocHGlobal(w * h * 4);
                    }
                    needKey = false;
                    try
                    {
                        if (dec.Decode(p.AsSpan(VideoPacket.HeaderSize), w, h, buf, w * 4))
                        {
                            int fw = w, fh = h; var fb = buf;
                            Dispatcher.Invoke(() => Show(fb, fw, fh), DispatcherPriority.Render);
                        }
                    }
                    catch (Exception ex)
                    {
                        Log.Error("解碼錯誤", ex);
                        needKey = true; _requestKey();
                    }
                }
            }
        }
        catch (Exception ex) { Log.Error("廣播接收結束", ex); }
        finally
        {
            dec?.Dispose();
            if (buf != IntPtr.Zero) Dispatcher.Invoke(() => Marshal.FreeHGlobal(buf));
        }
    }

    void Show(IntPtr buf, int w, int h)
    {
        if (_allowClose) return;
        if (_bmp == null || _bmp.PixelWidth != w || _bmp.PixelHeight != h)
        {
            _bmp = new WriteableBitmap(w, h, 96, 96, PixelFormats.Bgr32, null);
            _image.Source = _bmp;
            _wait.Visibility = Visibility.Collapsed;
        }
        _bmp.WritePixels(new Int32Rect(0, 0, w, h), buf, w * h * 4, w * 4);
    }
}

/// <summary>螢幕跑馬燈：透明、點擊穿透、不擋操作；跑完指定次數自動關閉。</summary>
sealed class MarqueeWindow : Window
{
    public MarqueeWindow(MarqueeData d)
    {
        WindowStyle = WindowStyle.None; AllowsTransparency = true; Background = Brushes.Transparent;
        Topmost = true; ShowInTaskbar = false; ShowActivated = false; ResizeMode = ResizeMode.NoResize;
        var mon = Native.Monitors()[0];
        double size = Math.Clamp(d.FontSize, 12, 300);
        Color color;
        try { color = (Color)ColorConverter.ConvertFromString(d.Color); } catch { color = Colors.Red; }
        var text = new TextBlock
        {
            Text = d.Text.Replace('\n', ' ').Replace('\r', ' '), FontSize = size, FontWeight = FontWeights.Bold,
            Foreground = new SolidColorBrush(color), FontFamily = new FontFamily("Microsoft JhengHei UI"),
            Effect = new DropShadowEffect { Color = Colors.Black, BlurRadius = 6, ShadowDepth = 0, Opacity = 0.9 },
        };
        var canvas = new Canvas { ClipToBounds = true };
        canvas.Children.Add(text);
        Content = canvas;

        SourceInitialized += (_, _) =>
        {
            WinUtil.MakeOverlay(this, clickThrough: true);
            var dpi = VisualTreeHelper.GetDpi(this);
            int hPx = (int)(size * 1.5 * dpi.DpiScaleY);
            var b = mon.Bounds;
            int top = d.Position switch
            {
                MarqueePosition.Top => b.Top + (int)(20 * dpi.DpiScaleY),
                MarqueePosition.Bottom => b.Bottom - hPx - (int)(60 * dpi.DpiScaleY),
                _ => b.Top + (b.Height - hPx) / 2,
            };
            WinUtil.PlacePixels(this, new Native.RECT { Left = b.Left, Top = top, Right = b.Right, Bottom = top + hPx });
        };
        Loaded += (_, _) =>
        {
            text.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            double from = ActualWidth, to = -text.DesiredSize.Width;
            double seconds = (from - to) / (180 + size * 2); // 字越大跑越快，維持易讀
            var anim = new DoubleAnimation(from, to, TimeSpan.FromSeconds(seconds)) { RepeatBehavior = new RepeatBehavior(Math.Clamp(d.Repeat, 1, 100)) };
            anim.Completed += (_, _) => Close();
            text.BeginAnimation(Canvas.LeftProperty, anim);
        };
    }
}

/// <summary>倒數計時器（右上角，點擊穿透）。</summary>
sealed class TimerWindow : Window
{
    public TimerWindow(TimerData d)
    {
        WindowStyle = WindowStyle.None; AllowsTransparency = true; Background = Brushes.Transparent;
        Topmost = true; ShowInTaskbar = false; ShowActivated = false; SizeToContent = SizeToContent.WidthAndHeight;
        var label = new TextBlock { Text = d.Label, FontSize = 16, Foreground = Ui.B("Ink"), HorizontalAlignment = HorizontalAlignment.Center };
        var time = new TextBlock { FontSize = 40, FontWeight = FontWeights.Bold, Foreground = Ui.B("Ink"), HorizontalAlignment = HorizontalAlignment.Center };
        Content = new Border
        {
            Background = Ui.B("Lemon"), CornerRadius = new CornerRadius(16), Padding = new Thickness(18, 8, 18, 10), Opacity = 0.95,
            BorderBrush = Ui.B("Line"), BorderThickness = new Thickness(1),
            Child = new StackPanel { Children = { label, time } },
        };
        var end = DateTime.UtcNow.AddSeconds(d.Seconds);
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        void Update()
        {
            var left = end - DateTime.UtcNow;
            if (left <= TimeSpan.Zero)
            {
                time.Text = "時間到！";
                ((Border)Content).Background = Ui.B("Pink");
                timer.Stop();
                var close = new DispatcherTimer { Interval = TimeSpan.FromSeconds(8) };
                close.Tick += (_, _) => { close.Stop(); Close(); };
                close.Start();
                return;
            }
            time.Text = $"{(int)left.TotalMinutes:00}:{left.Seconds:00}";
        }
        timer.Tick += (_, _) => Update();
        Update();
        timer.Start();
        Closed += (_, _) => timer.Stop();
        SourceInitialized += (_, _) => WinUtil.MakeOverlay(this, clickThrough: true);
        Loaded += (_, _) =>
        {
            var wa = SystemParameters.WorkArea;
            Left = wa.Right - ActualWidth - 20; Top = wa.Top + 20;
        };
    }
}
