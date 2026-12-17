using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using ClassroomBroadcast.Shared;

namespace ClassroomBroadcast.Service;

/// <summary>
/// 學生端服務主體：維持與教師機的加密連線，把畫面相關指令轉給學生端程式（Agent），
/// 自己處理需要系統權限的動作（關機、網路/程式/USB 限制），並在 Agent 被關閉時重新啟動它。
/// </summary>
sealed class StudentWorker : BackgroundService
{
    readonly ServiceOptions _opt;
    readonly StudentConfig _cfg;
    readonly AgentHost _agent;
    readonly AgentLauncher _launcher;
    readonly Restrictions _restrict = new();

    FramedConnection? _teacher;
    string _teacherHost = "", _thumbprint = "", _uploadToken = "";
    int _httpPort = Ports.Http;
    DateTime _disconnectedAt = DateTime.UtcNow;
    bool _restrictionsLifted = true;

    // Agent 重新啟動時需要補送的「目前狀態」訊息
    readonly Dictionary<string, Msg> _sticky = new();
    readonly object _gate = new();
    HeartbeatData _hb = new(null, false);

    public StudentWorker(ServiceOptions opt)
    {
        _opt = opt;
        _cfg = JsonFile.Load<StudentConfig>(StudentConfig.FilePath);
        _agent = new AgentHost(OnAgentConnected, OnAgentFrame, OnAgentDisconnected);
        _launcher = new AgentLauncher(opt.ConsoleMode, opt.AgentPath);
    }

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        Log.Info($"學生端服務啟動（教室 {_cfg.RoomCode}）");
        if (!_opt.ConsoleMode) SyncInstalledVersion();
        _restrict.RestoreAll(); // 上次異常結束時留下的限制，一律先解除
        _ = _agent.Run(ct);
        _ = _launcher.Run(ct);
        _ = Task.Run(() => Housekeeping(ct), ct);
        while (!ct.IsCancellationRequested)
        {
            try { await ConnectAndRun(ct); }
            catch (OperationCanceledException) { break; }
            catch (Exception ex) { Log.Error("與教師機連線錯誤", ex); }
            SetTeacher(null);
            try { await Task.Delay(3000, ct); } catch { break; }
        }
        _restrict.RestoreAll();
        _launcher.StopChild();
    }

    /// <summary>由教師端更新後，讓 Windows「已安裝的應用程式」顯示的版本跟著更新。</summary>
    static void SyncInstalledVersion()
    {
        try
        {
            using var k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\ClassroomBroadcastStudent", true);
            k?.SetValue("DisplayVersion", AppVersion.Text);
        }
        catch (Exception ex) { Log.Error("更新已安裝版本失敗", ex); }
    }

    async Task ConnectAndRun(CancellationToken ct)
    {
        IPEndPoint ep;
        if (_cfg.TeacherHost.Length > 0)
        {
            var addrs = await Dns.GetHostAddressesAsync(_cfg.TeacherHost, AddressFamily.InterNetwork, ct);
            ep = new IPEndPoint(addrs[0], _cfg.ControlPort);
        }
        else ep = await Discovery.WaitForTeacher(_cfg.RoomCode, ct);

        using var tcp = new TcpClient { NoDelay = true };
        using (var cts = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            cts.CancelAfter(5000);
            await tcp.ConnectAsync(ep, cts.Token);
        }
        tcp.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive, true);
        string thumb = "";
        var ssl = new SslStream(tcp.GetStream(), false, (_, cert, _, _) =>
        {
            thumb = cert == null ? "" : cert.GetCertHashString(HashAlgorithmName.SHA256);
            return cert != null; // 憑證真偽由下方配對金鑰的挑戰驗證確認
        });
        await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = "ClassroomBroadcast", EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13 }, ct);
        var conn = new FramedConnection(ssl);
        conn.Start();

        var nonce = Auth.NewNonce();
        conn.Send(Msg.Create(T.Hello, new HelloData(Environment.MachineName, Machine.Mac(), AppVersion.Text, nonce, NullIfEmpty(_cfg.PcName))));
        var ch = await ReadMsg(conn, ct);
        if (ch?.Type != T.Challenge) throw new InvalidDataException("教師端沒有回應驗證");
        var chd = ch.Get<ChallengeData>();
        if (!Auth.Verify(_cfg.PairingKey, "T", nonce, thumb, chd.Proof))
        {
            Log.Error($"教師機 {ep} 驗證失敗（配對金鑰不符），拒絕連線");
            await conn.DisposeAsync();
            await Task.Delay(10000, ct);
            return;
        }
        conn.Send(Msg.Create(T.Proof, new ProofData(Auth.Proof(_cfg.PairingKey, "S", chd.Nonce, thumb))));
        var wel = await ReadMsg(conn, ct);
        if (wel?.Type != T.Welcome) throw new InvalidDataException("教師端拒絕連線");
        var w = wel.Get<WelcomeData>();
        _teacherHost = ep.Address.ToString(); _thumbprint = thumb; _httpPort = w.HttpPort; _uploadToken = w.UploadToken;
        Log.Info($"已連線到教師機 {ep}");
        SetTeacher(conn);
        SendHeartbeat();

        while (!ct.IsCancellationRequested)
        {
            var f = await conn.ReadAsync(ct);
            if (f == null) break;
            HandleTeacherFrame(f.Value);
        }
        Log.Info("與教師機的連線中斷");
    }

    static async Task<Msg?> ReadMsg(FramedConnection c, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(10000);
        var f = await c.ReadAsync(cts.Token);
        return f is { Kind: FrameKind.Json } fr ? fr.AsMsg() : null;
    }

    void SetTeacher(FramedConnection? c)
    {
        lock (_gate)
        {
            _teacher = c;
            if (c == null)
            {
                _disconnectedAt = DateTime.UtcNow;
                // 斷線：停止廣播與監看（鎖定維持到逾時）
                foreach (var t in new[] { T.BroadcastStart, T.MonitorStart, T.DemoStart, T.ControlStart, T.Homework, T.Timer }) _sticky.Remove(t);
                _agent.Send(Msg.Create(T.BroadcastStop));
                _agent.Send(Msg.Create(T.MonitorStop));
                _agent.Send(Msg.Create(T.DemoStop));
                _agent.Send(Msg.Create(T.ControlStop));
                _agent.Send(Msg.Create(T.HomeworkStop));
            }
            else _restrictionsLifted = false;
        }
        SendAgentConfig();
    }

    void SendAgentConfig() =>
        _agent.Send(Msg.Create(T.AgentConfig, new AgentConfigData(_teacherHost, _httpPort, _thumbprint, _uploadToken, _teacher != null,
            _cfg.PcName.Length > 0 ? _cfg.PcName : Environment.MachineName)));

    static string? NullIfEmpty(string s) => s.Length > 0 ? s : null;

    void SaveConfig()
    {
        lock (_gate)
        {
            JsonFile.Save(StudentConfig.FilePath, _cfg);
            // 開發模式以一般使用者執行，鎖住權限後自己會讀不到；正式服務（SYSTEM）才保護設定檔
            if (!_opt.ConsoleMode)
                try { ConfigCommand.Protect(StudentConfig.FilePath); } catch (Exception ex) { Log.Error("設定檔權限", ex); }
        }
    }

    void SetPcName(string name)
    {
        _cfg.PcName = name;
        SaveConfig();
        Log.Info($"電腦名稱改為「{name}」");
        SendAgentConfig();
    }

    /// <summary>學生端改電腦名稱：需輸入老師設定的密碼（以老師下發的雜湊比對，離線也能用）。</summary>
    void ChangePcNameFromAgent(PcNameChangeData d)
    {
        string? err = null;
        var name = StudentConfig.CleanPcName(d.Name);
        if (name == null) err = $"電腦名稱需為 1～{StudentConfig.MaxPcName} 個字";
        else if (_cfg.NamePasswordHash.Length == 0) err = "老師尚未設定改名密碼（或這台電腦還沒連上過老師）";
        else if (!Auth.VerifyPassword(d.Password, _cfg.NamePasswordSalt, _cfg.NamePasswordHash)) err = "密碼錯誤";
        if (err == null)
        {
            SetPcName(name!);
            SendTeacher(Msg.Create(T.PcName, new PcNameData(name!)));
        }
        else Log.Info("學生端改電腦名稱失敗：" + err);
        _agent.Send(Msg.Create(T.Result, new ResultData(T.PcNameChange, err == null, err)));
    }

    void HandleTeacherFrame(Frame f)
    {
        if (f.Kind is FrameKind.Video or FrameKind.Audio) { _agent.SendMedia(f); return; }
        if (f.Kind != FrameKind.Json) return;
        var m = f.AsMsg();
        switch (m.Type)
        {
            case T.Power:
                Reply(m.Type, () => Restrictions.Power(m.Get<PowerData>().Action, _launcher.ActiveSession));
                return;
            case T.NetRestrict:
                Reply(m.Type, () => _restrict.SetNetwork(m.Get<NetRestrictData>(), _teacherHost));
                return;
            case T.SiteBlock:
                Reply(m.Type, () => _restrict.SetSites(m.Get<SiteBlockData>().Hosts));
                return;
            case T.AppBlock:
                Reply(m.Type, () => _restrict.SetBlockedApps(m.Get<AppBlockData>().Blocked));
                break; // 學生端程式也要知道：控制台視窗屬於檔案總管，要由它來關
            case T.UsbBlock:
                Reply(m.Type, () => _restrict.SetUsb(m.Get<UsbBlockData>().Blocked));
                return;
            case T.PcName:
                if (StudentConfig.CleanPcName(m.Get<PcNameData>().Name) is { } newName) SetPcName(newName);
                return;
            case T.NamePassword:
                var np = m.Get<NamePasswordData>();
                if (np.Salt != _cfg.NamePasswordSalt || np.Hash != _cfg.NamePasswordHash)
                {
                    _cfg.NamePasswordSalt = np.Salt; _cfg.NamePasswordHash = np.Hash;
                    SaveConfig();
                }
                return;
            case T.Update:
                if (_opt.ConsoleMode) { Log.Info("開發模式不執行自動更新"); return; }
                var u = m.Get<UpdateData>();
                _ = Task.Run(async () =>
                {
                    try { await Updater.Run(u, _teacherHost, _httpPort, _thumbprint); }
                    catch (Exception ex) { Log.Error("自動更新失敗", ex); SendTeacher(Msg.Create(T.Result, new ResultData(T.Update, false, ex.Message))); }
                });
                return;
        }
        lock (_gate)
        {
            switch (m.Type)
            {
                case T.Lock: case T.BroadcastStart: case T.MonitorStart: case T.DemoStart: case T.ControlStart: case T.Homework: case T.Timer: case T.AppBlock:
                    _sticky[m.Type] = m; break;
                case T.Unlock: _sticky.Remove(T.Lock); break;
                case T.BroadcastStop: _sticky.Remove(T.BroadcastStart); break;
                case T.MonitorStop: _sticky.Remove(T.MonitorStart); break;
                case T.DemoStop: _sticky.Remove(T.DemoStart); break;
                case T.ControlStop: _sticky.Remove(T.ControlStart); break;
                case T.HomeworkStop: _sticky.Remove(T.Homework); break;
                case T.TimerStop: _sticky.Remove(T.Timer); break;
            }
        }
        _agent.Send(m);
    }

    void Reply(string of, Action action)
    {
        try { action(); SendTeacher(Msg.Create(T.Result, new ResultData(of, true, null))); }
        catch (Exception ex) { Log.Error(of, ex); SendTeacher(Msg.Create(T.Result, new ResultData(of, false, ex.Message))); }
    }

    void SendTeacher(Msg m) => _teacher?.Send(m);

    // ===== Agent 事件 =====

    void OnAgentConnected(bool restarted)
    {
        SendAgentConfig();
        List<Msg> replay;
        lock (_gate) replay = _sticky.Values.ToList();
        foreach (var m in replay) _agent.Send(m);
        bool locked = replay.Any(m => m.Type == T.Lock);
        if (restarted && locked) SendTeacher(Msg.Create(T.LockRestored));
        if (replay.Any(m => m.Type is T.BroadcastStart or T.DemoStart)) SendTeacher(Msg.Create(T.KeyFrameRequest));
        _hb = _hb with { LoggedOnUser = true };
        SendHeartbeat();
    }

    void OnAgentDisconnected()
    {
        _hb = _hb with { LoggedOnUser = false, ForegroundTitle = null };
        SendHeartbeat();
    }

    void OnAgentFrame(Frame f)
    {
        if (f.Kind is FrameKind.Screenshot or FrameKind.DemoVideo) { _teacher?.SendMedia(f); return; }
        if (f.Kind != FrameKind.Json) return;
        var m = f.AsMsg();
        switch (m.Type)
        {
            case T.Heartbeat:
                var h = m.Get<HeartbeatData>();
                _hb = _hb with { ForegroundTitle = h.ForegroundTitle, LoggedOnUser = true };
                return;
            case T.PcNameChange:
                ChangePcNameFromAgent(m.Get<PcNameChangeData>());
                return;
            case T.Hello: case T.Proof: case T.Welcome: case T.Challenge: case T.PcName: case T.NamePassword:
                return; // Agent 不得送出驗證或改名相關訊息（改名須經過密碼檢查）
        }
        SendTeacher(m);
    }

    void SendHeartbeat() => SendTeacher(Msg.Create(T.Heartbeat, _hb));

    async Task Housekeeping(CancellationToken ct)
    {
        int tick = 0;
        while (!ct.IsCancellationRequested)
        {
            try { await Task.Delay(1000, ct); } catch { break; }
            try
            {
                if (++tick % 5 == 0) SendHeartbeat();
                _restrict.EnforceApps();
                // 斷線超過設定秒數：自動解除鎖定與各項限制，避免教師機當機時整間教室被卡住
                if (_teacher == null && !_restrictionsLifted && (DateTime.UtcNow - _disconnectedAt).TotalSeconds > _cfg.UnlockAfterDisconnectSeconds)
                {
                    _restrictionsLifted = true;
                    lock (_gate) { _sticky.Remove(T.Lock); _sticky.Remove(T.AppBlock); }
                    _agent.Send(Msg.Create(T.Unlock));
                    _agent.Send(Msg.Create(T.AppBlock, new AppBlockData([])));
                    _restrict.RestoreAll();
                    Log.Info("教師機斷線逾時，已自動解除鎖定與限制");
                }
            }
            catch (Exception ex) { Log.Error("例行檢查錯誤", ex); }
        }
    }
}
