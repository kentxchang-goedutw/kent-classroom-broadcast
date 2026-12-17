using System.Diagnostics;
using System.IO.Pipes;
using System.Windows;
using System.Windows.Threading;
using ClassroomBroadcast.Media;
using ClassroomBroadcast.Shared;

namespace ClassroomBroadcast.Agent;

/// <summary>學生端程式核心：與服務溝通，依教師指令開關各種畫面。</summary>
public sealed class AgentCore
{
    readonly Dispatcher _ui;
    FramedConnection? _svc;
    readonly Tray _tray;

    public AgentConfigData Config { get; private set; } = new("", Ports.Http, "", "", false, Environment.MachineName);

    readonly List<LockWindow> _lockWindows = [];
    BroadcastWindow? _broadcast;
    AudioPlayer? _audio;
    MarqueeWindow? _marquee;
    MessageWindow? _messages;
    TimerWindow? _timer;
    readonly ScreenshotSender _screens;
    readonly DemoSender _demo;
    volatile bool _blockControlPanel;
    bool _demoOn, _controlOn;   // 示範與遠端操作共用同一份影像
    readonly TeacherHttp _http;
    readonly DispatcherTimer _topTimer;

    public AgentCore(Dispatcher ui)
    {
        _ui = ui;
        _tray = new Tray(this);
        _screens = new ScreenshotSender(f => _svc?.SendMedia(f));
        _demo = new DemoSender(f => _svc?.SendMedia(f));
        _http = new TeacherHttp(() => Config);
        _topTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _topTimer.Tick += (_, _) => KeepOnTop();
    }

    public void Start()
    {
        _ = Task.Run(PipeLoop);
        _ = Task.Run(HeartbeatLoop);
        _ = Task.Run(ControlPanelLoop);
        _topTimer.Start();
    }

    public void Send(Msg m) => _svc?.Send(m);

    async Task PipeLoop()
    {
        while (true)
        {
            try
            {
                var pipe = new NamedPipeClientStream(".", Ports.AgentPipe, PipeDirection.InOut, PipeOptions.Asynchronous);
                await pipe.ConnectAsync(2000);
                var conn = new FramedConnection(pipe);
                conn.Start();
                _svc = conn;
                Log.Info("已連上學生端服務");
                while (true)
                {
                    var f = await conn.ReadAsync();
                    if (f == null) break;
                    OnFrame(f.Value);
                }
                _svc = null;
                _blockControlPanel = false;
                _ui.Invoke(() => { _tray.SetStatus(false, Config); StopControl(); });
            }
            catch (TimeoutException) { }
            catch (Exception ex) { Log.Error("服務連線錯誤", ex); }
            await Task.Delay(1000);
        }
    }

    async Task HeartbeatLoop()
    {
        while (true)
        {
            await Task.Delay(3000);
            try { Send(Msg.Create(T.Heartbeat, new HeartbeatData(Native.WindowTitle(Native.GetForegroundWindow()), true))); } catch { }
        }
    }

    /// <summary>
    /// 控制台的視窗由檔案總管（explorer.exe）顯示，control.exe 啟動後就結束，無法用關閉程式的方式禁止，
    /// 所以程式黑名單有 control.exe 時，每秒檢查並關閉位於控制台的視窗，不影響其他資料夾視窗。
    /// </summary>
    async Task ControlPanelLoop()
    {
        while (true)
        {
            await Task.Delay(1000);
            if (_blockControlPanel)
                try { CloseControlPanel(); } catch (Exception ex) { Log.Error("關閉控制台失敗", ex); }
        }
    }

    static void CloseControlPanel()
    {
        dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application")!)!;
        foreach (dynamic w in shell.Windows())
            try
            {
                string path = w.Document.Folder.Self.Path;
                if (path.StartsWith("::{26EE0668-A00A-44D7-9371-BEB064C98683}", StringComparison.OrdinalIgnoreCase) ||
                    path.StartsWith("::{21EC2020-3AEA-1069-A2DD-08002B30309D}", StringComparison.OrdinalIgnoreCase)) w.Quit();
            }
            catch { } // 視窗剛好關閉或不是資料夾視窗
    }

    void OnFrame(Frame f)
    {
        switch (f.Kind)
        {
            case FrameKind.Video: _broadcast?.Enqueue(f.Payload); return;
            case FrameKind.Audio: _audio?.Add(f.Payload); return;
            case FrameKind.Json:
                var m = f.AsMsg();
                _ui.InvokeAsync(() =>
                {
                    try { Handle(m); }
                    catch (Exception ex) { Log.Error("處理指令錯誤 " + m.Type, ex); }
                });
                return;
        }
    }

    void Handle(Msg m)
    {
        switch (m.Type)
        {
            case T.AgentConfig:
                Config = m.Get<AgentConfigData>();
                _tray.SetStatus(Config.Connected, Config);
                break;
            case T.Result:
                var r = m.Get<ResultData>();
                if (r.Of == T.PcNameChange) PcNameResult?.Invoke(r);
                break;

            case T.Lock: Lock(m.Get<LockData>()); break;
            case T.Unlock: Unlock(); break;

            case T.BroadcastStart: StartBroadcast(m.Get<BroadcastStartData>()); break;
            case T.BroadcastStop: StopBroadcast(); break;

            case T.MonitorStart: _screens.Start(m.Get<MonitorStartData>()); break;
            case T.MonitorStop: _screens.Stop(); break;
            case T.DemoStart: _demoOn = true; if (_controlOn) _demo.ForceKey(); else _demo.Start(); break;
            case T.DemoStop: _demoOn = false; if (!_controlOn) _demo.Stop(); break;
            case T.ControlStart: _controlOn = true; if (_demoOn) _demo.ForceKey(); else _demo.Start(); break;
            case T.ControlStop: StopControl(); break;
            case T.ControlInput: if (_controlOn) RemoteInput.Apply(m.Get<InputData>()); break;
            case T.AppBlock:
                _blockControlPanel = m.Get<AppBlockData>().Blocked.Any(a => Path.GetFileNameWithoutExtension(a.Trim()).Equals("control", StringComparison.OrdinalIgnoreCase));
                break;
            case T.KeyFrameRequest: _demo.ForceKey(); break;

            case T.Download: _ = Download(m.Get<DownloadData>()); break;
            case T.OpenUrl:
                var url = m.Get<OpenUrlData>().Url;
                if (SafeName.IsWebUrl(url)) Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
                break;
            case T.RunProgram:
                var rp = m.Get<RunProgramData>();
                Process.Start(new ProcessStartInfo(Environment.ExpandEnvironmentVariables(rp.Path), rp.Args ?? "") { UseShellExecute = true });
                break;
            case T.ClearFiles: TeacherHttp.ClearClassFolder(); break;

            case T.Marquee:
                _marquee?.Close();
                _marquee = new MarqueeWindow(m.Get<MarqueeData>());
                _marquee.Closed += (s, _) => { if (_marquee == s) _marquee = null; };
                _marquee.Show();
                break;
            case T.MarqueeStop: _marquee?.Close(); break;
            case T.Message: ShowMessage(m.Get<MessageData>()); break;

            case T.Homework: UploadWindow.Open(this, m.Get<HomeworkData>()); break;
            case T.HomeworkStop: UploadWindow.CloseCurrent(); break;

            case T.Timer:
                _timer?.Close();
                _timer = new TimerWindow(m.Get<TimerData>());
                _timer.Show();
                break;
            case T.TimerStop: _timer?.Close(); _timer = null; break;
        }
    }

    public event Action<ResultData>? PcNameResult;

    /// <summary>結束遠端操作（老師停止，或與服務斷線）。</summary>
    void StopControl()
    {
        _controlOn = false;
        if (!_demoOn) _demo.Stop();
        RemoteInput.ReleaseAll();
    }

    // ===== 鎖定 =====
    void Lock(LockData d)
    {
        Unlock();
        foreach (var mon in Native.Monitors())
        {
            var w = new LockWindow(d, mon);
            w.Show();
            _lockWindows.Add(w);
        }
        InputBlocker.Set("lock", true);
    }

    void Unlock()
    {
        foreach (var w in _lockWindows) w.Close();
        _lockWindows.Clear();
        InputBlocker.Set("lock", false);
    }

    // ===== 廣播 =====
    void StartBroadcast(BroadcastStartData d)
    {
        StopBroadcast();
        _broadcast = new BroadcastWindow(d, () => Send(Msg.Create(T.KeyFrameRequest)));
        _broadcast.Show();
        if (d.Mode == BroadcastMode.FullScreen) InputBlocker.Set("broadcast", true);
        if (d.Audio) try { _audio = new AudioPlayer(); } catch (Exception ex) { Log.Error("無法播放聲音", ex); }
    }

    void StopBroadcast()
    {
        _broadcast?.Stop();
        _broadcast = null;
        _audio?.Dispose();
        _audio = null;
        InputBlocker.Set("broadcast", false);
    }

    /// <summary>鎖定/全螢幕廣播時維持在最上層；跑馬燈、訊息窗、計時器再疊在其上。</summary>
    void KeepOnTop()
    {
        if (_lockWindows.Count == 0 && _broadcast is not { FullScreen: true }) return;
        if (_broadcast is { FullScreen: true }) WinUtil.BringTop(_broadcast);
        foreach (var w in _lockWindows) WinUtil.BringTop(w);
        if (_messages is { IsVisible: true }) WinUtil.BringTop(_messages);
        if (_timer != null) WinUtil.BringTop(_timer);
        if (_marquee != null) WinUtil.BringTop(_marquee);
    }

    // ===== 訊息 =====
    void ShowMessage(MessageData d)
    {
        if (_messages == null)
        {
            _messages = new MessageWindow();
            _messages.Closed += (_, _) => _messages = null;
        }
        _messages.Add(d);
        _messages.Show();
    }

    // ===== 檔案 =====
    async Task Download(DownloadData d)
    {
        try
        {
            var path = await _http.Download(d, p => Send(Msg.Create(T.DownloadProgress, new DownloadProgressData(d.Id, p, false, null))));
            Send(Msg.Create(T.DownloadProgress, new DownloadProgressData(d.Id, 100, true, null)));
            if (d.OpenAfter && !SafeName.IsExecutable(path))
                Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Log.Error("下載失敗 " + d.FileName, ex);
            Send(Msg.Create(T.DownloadProgress, new DownloadProgressData(d.Id, 0, true, ex.Message)));
        }
    }

    public Task<UploadResult> Upload(string homeworkId, string seat, string name, string file, IProgress<int>? progress) =>
        _http.Upload(homeworkId, seat, name, file, progress);
}
