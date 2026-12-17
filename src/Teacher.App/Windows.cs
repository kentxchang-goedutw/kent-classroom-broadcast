using System.Runtime.InteropServices;
using System.Threading.Channels;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Ink;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ClassroomBroadcast.Media;
using ClassroomBroadcast.Shared;

namespace ClassroomBroadcast.Teacher;

/// <summary>放大監看：顯示單一學生每秒更新的截圖；可截圖存檔、輪播，也可遠端操作（改為即時影像）。</summary>
public sealed class MonitorWindow : Window
{
    readonly Classroom _room;
    StudentSession _s;
    readonly Image _img = new() { Stretch = Stretch.Uniform };
    readonly TextBlock _title = Ui.Text("", 18, true);
    readonly TextBlock _info = Ui.Text("", 13, color: "InkSoft");
    readonly DispatcherTimer _rotate = new() { Interval = TimeSpan.FromSeconds(8) };
    byte[]? _last;
    readonly ToggleButton _control = new() { Content = "🖱 遠端操作", Padding = new Thickness(10, 4, 10, 4), Margin = new Thickness(4) };
    readonly CheckBox _rotateBox;
    readonly DispatcherTimer _moveTimer = new() { Interval = TimeSpan.FromMilliseconds(33) }; // 滑鼠移動每秒最多送 30 次
    VideoView? _video;      // 遠端操作中才有
    Point? _pendingMove;

    public MonitorWindow(Classroom room, StudentSession s, bool rotate, Action<StudentSession> demo)
    {
        _room = room; _s = s;
        Title = "放大監看"; Width = 1100; Height = 760; WindowStartupLocation = WindowStartupLocation.CenterOwner;
        SetResourceReference(StyleProperty, "MacaronWindow");
        RenderOptions.SetBitmapScalingMode(_img, BitmapScalingMode.HighQuality);
        var rotateBox = _rotateBox = new CheckBox { Content = "輪播（每 8 秒換下一台）", IsChecked = rotate, VerticalAlignment = VerticalAlignment.Center };
        rotateBox.Click += (_, _) => { if (rotateBox.IsChecked == true) _rotate.Start(); else _rotate.Stop(); };
        var bar = Ui.Row(
            Ui.Btn("◀ 上一台", "Mint", (_, _) => Move(-1)),
            Ui.Btn("下一台 ▶", "Mint", (_, _) => Move(1)),
            rotateBox,
            _control,
            Ui.Btn("📷 截圖存檔", "Apricot", (_, _) => SaveShot()),
            Ui.Btn("🔒 鎖定", "Pink", (_, _) => Only(_room.Lock)),
            Ui.Btn("🔓 解鎖", "Pink", (_, _) => Only(_room.Unlock)),
            Ui.Btn("🎥 示範給全班", "Blue", (_, _) => demo(_s)),
            Ui.Btn("💬 傳訊息", "Lemon", (_, _) =>
            {
                var t = Dialogs.Ask(this, "傳訊息", $"要傳給 {_s.Title} 的訊息：", "", multiline: true);
                if (!string.IsNullOrWhiteSpace(t)) _room.SendMessageTo(_s, t);
            }));
        var top = new StackPanel { Margin = new Thickness(10, 6, 10, 0), Children = { _title, _info, bar } };
        DockPanel.SetDock(top, Dock.Top);
        Content = new DockPanel { Children = { top, new Border { Background = Brushes.Black, Margin = new Thickness(10), CornerRadius = new CornerRadius(8), Child = _img } } };
        _room.Screenshot += OnShot;
        _room.StateChanged += SyncControl;
        _room.ControlFrame += OnControlFrame;
        InitControl();
        _rotate.Tick += (_, _) => Move(1);
        if (rotate) _rotate.Start();
        Closed += (_, _) => { _room.Screenshot -= OnShot; _rotate.Stop(); _room.Focus(null); _room.StopControl(); _room.StateChanged -= SyncControl; _room.ControlFrame -= OnControlFrame; };
        Show(s);
    }

    void Show(StudentSession s)
    {
        if (s != _s) _room.StopControl();
        _s = s; _last = null;
        _title.Text = $"👀 {s.Title}";
        _info.Text = s.Online ? $"{s.Machine}　{s.Ip}　{s.Foreground}" : "這台電腦目前離線";
        _img.Source = s.Thumb;
        _room.Focus(s);
    }

    void OnShot(StudentSession s, byte[] jpeg)
    {
        if (s != _s) return;
        _last = jpeg;
        if (_video == null) _img.Source = s.Thumb;
        _info.Text = $"{s.Machine}　{s.Ip}　{s.Foreground}";
    }

    // ===== 遠端操作 =====
    public void StartControl()
    {
        _rotateBox.IsChecked = false; _rotate.Stop();
        var err = _room.StartControl(_s);
        if (err != null) MessageBox.Show(this, err, "遠端操作");
        SyncControl();
    }

    void InitControl()
    {
        _control.Click += (_, _) => { if (_control.IsChecked == true) StartControl(); else _room.StopControl(); };
        _rotateBox.Click += (_, _) => { if (_rotateBox.IsChecked == true) _room.StopControl(); };
        _moveTimer.Tick += (_, _) => FlushMove();
        _img.MouseMove += (_, e) => { if (_video != null) _pendingMove = At(e); };
        _img.MouseDown += (_, e) => OnButton(e, true);
        _img.MouseUp += (_, e) => OnButton(e, false);
        _img.MouseWheel += (_, e) => { if (_video != null) Input(InputKind.Wheel, At(e), e.Delta); };
        PreviewKeyDown += (_, e) => OnKey(e, true);
        PreviewKeyUp += (_, e) => OnKey(e, false);
        Deactivated += (_, _) => { if (_video != null) Input(InputKind.ReleaseAll, default); }; // 切到別的視窗就收不到放開按鍵
    }

    /// <summary>依教室狀態切換操作模式（按鈕、換台、學生斷線都會走到這裡）。</summary>
    void SyncControl()
    {
        bool on = _room.IsControlling(_s);
        _control.IsChecked = on;
        if (on == (_video != null)) return;
        InputMethod.SetIsInputMethodEnabled(this, !on); // 操作中由學生電腦的輸入法處理
        if (on)
        {
            _video = new VideoView(_img);
            _moveTimer.Start();
            _title.Text = $"🖱 遠端操作中：{_s.Title}";
            Keyboard.Focus(this);
        }
        else
        {
            _video!.Dispose(); _video = null;
            _moveTimer.Stop(); _pendingMove = null;
            _img.ReleaseMouseCapture();
            _title.Text = $"👀 {_s.Title}";
            _img.Source = _s.Thumb;
        }
    }

    void OnControlFrame(byte[] p) => _video?.Enqueue(p);

    void Input(InputKind kind, Point p, int code = 0, bool down = false) =>
        _s.Send(Msg.Create(T.ControlInput, new InputData(kind, p.X, p.Y, code, down)));

    Point At(MouseEventArgs e)
    {
        var p = e.GetPosition(_img);
        return new Point(Math.Clamp(p.X / _img.ActualWidth, 0, 1), Math.Clamp(p.Y / _img.ActualHeight, 0, 1));
    }

    void FlushMove()
    {
        if (_pendingMove is not { } p) return;
        _pendingMove = null;
        Input(InputKind.Move, p);
    }

    void OnButton(MouseButtonEventArgs e, bool down)
    {
        int b = e.ChangedButton switch { MouseButton.Left => 0, MouseButton.Right => 1, MouseButton.Middle => 2, _ => -1 };
        if (_video == null || b < 0) return;
        if (down) { Keyboard.Focus(this); _img.CaptureMouse(); } // 拖曳到畫面外也能收到放開
        var at = At(e);
        if (!down && e.LeftButton == MouseButtonState.Released && e.RightButton == MouseButtonState.Released && e.MiddleButton == MouseButtonState.Released) _img.ReleaseMouseCapture();
        _pendingMove = null;
        Input(InputKind.Button, at, b, down);
        e.Handled = true;
    }

    void OnKey(KeyEventArgs e, bool down)
    {
        if (_video == null) return;
        var key = e.Key switch { Key.System => e.SystemKey, Key.ImeProcessed => e.ImeProcessedKey, Key.DeadCharProcessed => e.DeadCharProcessedKey, _ => e.Key };
        if (key is Key.LWin or Key.RWin) return; // Windows 鍵會先打開老師自己的開始功能表，不轉送
        e.Handled = true;
        Input(InputKind.Key, default, KeyInterop.VirtualKeyFromKey(key), down);
    }

    void Move(int d)
    {
        var list = _room.Students.Where(x => x.Online).OrderBy(x => int.TryParse(x.Seat, out var n) ? n : 999).ThenBy(x => x.Machine).ToList();
        if (list.Count == 0) return;
        int i = list.IndexOf(_s);
        Show(list[((i < 0 ? 0 : i + d) % list.Count + list.Count) % list.Count]);
    }

    void Only(Action a)
    {
        var prev = _room.Students.Where(x => x.Selected).ToList();
        foreach (var x in _room.Students) x.Selected = x == _s;
        try { a(); } finally { foreach (var x in _room.Students) x.Selected = prev.Contains(x); }
    }

    void SaveShot()
    {
        if (_last == null) { MessageBox.Show(this, "還沒有收到畫面。"); return; }
        var dir = Path.Combine(_room.Settings.HomeworkRoot, "監看截圖", DateTime.Now.ToString("yyyy-MM-dd"));
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, $"{SafeName.File(_s.Title)}_{DateTime.Now:HHmmss}.jpg");
        File.WriteAllBytes(path, _last);
        ClassLog.Add($"監看截圖存檔：{path}");
        MessageBox.Show(this, "已存檔：\n" + path, "截圖存檔");
    }
}

/// <summary>學生示範時，教師端也看得到該學生的畫面。</summary>
public sealed class DemoWindow : Window
{
    readonly VideoView _video;

    public DemoWindow(string title, Action stop)
    {
        Title = title; Width = 960; Height = 600; Background = Brushes.Black;
        var stopBtn = Ui.Btn("⏹ 停止示範", "Pink", (_, _) => Close());
        stopBtn.HorizontalAlignment = HorizontalAlignment.Right; stopBtn.VerticalAlignment = VerticalAlignment.Top;
        var img = new Image { Stretch = Stretch.Uniform };
        _video = new VideoView(img);
        Content = new Grid { Children = { img, stopBtn } };
        Closed += (_, _) => { _video.Dispose(); stop(); };
    }

    public void Enqueue(byte[] p) => _video.Enqueue(p);
}

/// <summary>把學生送來的 H.264 影格解碼後顯示在指定的 Image（示範與遠端操作共用）。</summary>
sealed class VideoView : IDisposable
{
    readonly Channel<byte[]> _q = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(30) { FullMode = BoundedChannelFullMode.DropOldest });
    readonly Image _img;
    WriteableBitmap? _bmp;
    volatile bool _closed;

    public VideoView(Image img)
    {
        _img = img;
        new Thread(Decode) { IsBackground = true }.Start();
    }

    public void Enqueue(byte[] p) => _q.Writer.TryWrite(p);

    public void Dispose() { _closed = true; _q.Writer.TryComplete(); }

    void Decode()
    {
        H264Decoder? dec = null; IntPtr buf = IntPtr.Zero; int w = 0, h = 0; bool started = false;
        try
        {
            while (_q.Reader.WaitToReadAsync().AsTask().Result)
                while (_q.Reader.TryRead(out var p))
                {
                    if (!started && !VideoPacket.IsKey(p)) continue;
                    var (pw, ph) = VideoPacket.Size(p);
                    if (dec == null || pw != w || ph != h)
                    {
                        if (!VideoPacket.IsKey(p)) continue;
                        dec?.Dispose(); if (buf != IntPtr.Zero) Marshal.FreeHGlobal(buf);
                        w = pw; h = ph; dec = new H264Decoder(w, h); buf = Marshal.AllocHGlobal(w * h * 4);
                    }
                    started = true;
                    try
                    {
                        if (!dec.Decode(p.AsSpan(VideoPacket.HeaderSize), w, h, buf, w * 4)) continue;
                    }
                    catch { started = false; continue; }
                    int fw = w, fh = h; var fb = buf;
                    _img.Dispatcher.Invoke(() =>
                    {
                        if (_closed) return;
                        if (_bmp == null || _bmp.PixelWidth != fw || _bmp.PixelHeight != fh) { _bmp = new WriteableBitmap(fw, fh, 96, 96, PixelFormats.Bgr32, null); _img.Source = _bmp; }
                        _bmp.WritePixels(new Int32Rect(0, 0, fw, fh), fb, fw * fh * 4, fw * 4);
                    });
                }
        }
        catch { }
        finally
        {
            dec?.Dispose();
            if (buf != IntPtr.Zero) Marshal.FreeHGlobal(buf);
        }
    }
}

/// <summary>螢幕註記：在教師螢幕上畫線、圈選（廣播時學生也看得到）。</summary>
public sealed class AnnotateWindow : Window
{
    public AnnotateWindow(MonitorInfo mon)
    {
        WindowStyle = WindowStyle.None; AllowsTransparency = true; Topmost = true; ShowInTaskbar = false;
        Background = new SolidColorBrush(Color.FromArgb(1, 255, 255, 255)); // 幾乎透明但可接收滑鼠
        var ink = new InkCanvas { Background = Brushes.Transparent };
        ink.DefaultDrawingAttributes = new DrawingAttributes { Color = Color.FromRgb(0xE0, 0x45, 0x7B), Width = 5, Height = 5, FitToCurve = true };
        var bar = new WrapPanel { Background = Ui.B("Apricot"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 8, 0, 0) };
        foreach (var c in new[] { "#E0457B", "#FF9F1C", "#2BB673", "#2D9CDB", "#7B61FF", "#333333" })
        {
            var col = (Color)ColorConverter.ConvertFromString(c);
            var b = new Button { Width = 30, Height = 30, Padding = new Thickness(0), Background = new SolidColorBrush(col) };
            b.Click += (_, _) => { ink.EditingMode = InkCanvasEditingMode.Ink; ink.DefaultDrawingAttributes.Color = col; };
            bar.Children.Add(b);
        }
        bar.Children.Add(Ui.Btn("細", "Cream", (_, _) => { ink.DefaultDrawingAttributes.Width = ink.DefaultDrawingAttributes.Height = 3; }));
        bar.Children.Add(Ui.Btn("粗", "Cream", (_, _) => { ink.DefaultDrawingAttributes.Width = ink.DefaultDrawingAttributes.Height = 10; }));
        bar.Children.Add(Ui.Btn("螢光筆", "Lemon", (_, _) =>
        {
            ink.EditingMode = InkCanvasEditingMode.Ink;
            ink.DefaultDrawingAttributes.Color = Color.FromArgb(120, 255, 230, 0);
            ink.DefaultDrawingAttributes.Width = 20; ink.DefaultDrawingAttributes.Height = 20;
        }));
        bar.Children.Add(Ui.Btn("橡皮擦", "Gray", (_, _) => ink.EditingMode = InkCanvasEditingMode.EraseByStroke));
        bar.Children.Add(Ui.Btn("清除", "Gray", (_, _) => ink.Strokes.Clear()));
        bar.Children.Add(Ui.Btn("✖ 結束註記", "Pink", (_, _) => Close()));
        Content = new Grid { Children = { ink, bar } };
        SourceInitialized += (_, _) =>
        {
            var h = new System.Windows.Interop.WindowInteropHelper(this).Handle;
            SetWindowPos(h, new IntPtr(-1), mon.Bounds.Left, mon.Bounds.Top, mon.Bounds.Width, mon.Bounds.Height, 0x0040);
        };
        KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Escape) Close(); };
    }

    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
}
