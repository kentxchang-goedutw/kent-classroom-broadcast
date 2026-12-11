using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using ClassroomBroadcast.Shared;

namespace ClassroomBroadcast.Teacher;

/// <summary>
/// 教師端控制伺服器：接受學生端服務的 TLS 連線，以配對金鑰雙向驗證後建立 session。
/// </summary>
public sealed class Server
{
    readonly Func<TeacherSettings> _settings;
    public X509Certificate2 Certificate { get; }
    public string Thumbprint { get; }

    /// <summary>驗證通過的新連線（machine、ip、mac、seat、name、連線）。</summary>
    public event Action<HelloData, string, FramedConnection>? Connected;
    public event Action<string, FramedConnection, Frame>? FrameReceived;
    public event Action<string, FramedConnection>? Disconnected;

    public Server(Func<TeacherSettings> settings)
    {
        _settings = settings;
        Certificate = LoadOrCreateCertificate();
        Thumbprint = Certificate.GetCertHashString(HashAlgorithmName.SHA256);
    }

    static X509Certificate2 LoadOrCreateCertificate()
    {
        var path = Path.Combine(TeacherSettings.Dir, "teacher.pfx");
        const string pwd = "ClassroomBroadcast";
        if (File.Exists(path))
            try { return X509CertificateLoader.LoadPkcs12FromFile(path, pwd, X509KeyStorageFlags.UserKeySet | X509KeyStorageFlags.PersistKeySet); } catch { }
        using var rsa = RSA.Create(2048);
        var req = new CertificateRequest("CN=ClassroomBroadcast Teacher", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        req.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.1")], false));
        using var cert = req.CreateSelfSigned(DateTimeOffset.Now.AddDays(-1), DateTimeOffset.Now.AddYears(20));
        Directory.CreateDirectory(TeacherSettings.Dir);
        File.WriteAllBytes(path, cert.Export(X509ContentType.Pfx, pwd));
        return X509CertificateLoader.LoadPkcs12FromFile(path, pwd, X509KeyStorageFlags.UserKeySet | X509KeyStorageFlags.PersistKeySet);
    }

    public async Task Run(CancellationToken ct)
    {
        var listener = new TcpListener(IPAddress.Any, Ports.Control);
        listener.Start();
        _ = Discovery.AnnounceLoop(_settings().RoomCode, Ports.Control, ct);
        Log.Info("控制伺服器啟動於埠 " + Ports.Control);
        while (!ct.IsCancellationRequested)
        {
            TcpClient tcp;
            try { tcp = await listener.AcceptTcpClientAsync(ct); }
            catch (OperationCanceledException) { break; }
            _ = Task.Run(() => Handle(tcp, ct));
        }
        listener.Stop();
    }

    async Task Handle(TcpClient tcp, CancellationToken ct)
    {
        var ip = ((IPEndPoint)tcp.Client.RemoteEndPoint!).Address.MapToIPv4().ToString();
        FramedConnection? conn = null;
        string machine = "";
        try
        {
            tcp.NoDelay = true;
            tcp.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive, true);
            var ssl = new SslStream(tcp.GetStream(), false);
            using (var cts = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                cts.CancelAfter(10000);
                await ssl.AuthenticateAsServerAsync(new SslServerAuthenticationOptions { ServerCertificate = Certificate, EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13 }, cts.Token);
            }
            conn = new FramedConnection(ssl);
            conn.Start();
            var key = _settings().PairingKey;

            var hello = (await ReadMsg(conn, ct))?.Get<HelloData>() ?? throw new InvalidDataException("沒有收到 hello");
            var nonce = Auth.NewNonce();
            conn.Send(Msg.Create(T.Challenge, new ChallengeData(nonce, Auth.Proof(key, "T", hello.Nonce, Thumbprint))));
            var proof = await ReadMsg(conn, ct);
            if (proof?.Type != T.Proof || !Auth.Verify(key, "S", nonce, Thumbprint, proof.Get<ProofData>().Proof))
            {
                Log.Info($"拒絕 {ip}（{hello.Machine}）：配對金鑰不符");
                conn.Send(Msg.Create(T.Denied));
                await Task.Delay(300);
                return;
            }
            machine = hello.Machine;
            Connected?.Invoke(hello, ip, conn);
            while (!ct.IsCancellationRequested)
            {
                using var idle = CancellationTokenSource.CreateLinkedTokenSource(ct);
                idle.CancelAfter(TimeSpan.FromSeconds(30)); // 30 秒沒有任何訊息（含心跳）視為斷線
                var f = await conn.ReadAsync(idle.Token);
                if (f == null) break;
                FrameReceived?.Invoke(machine, conn, f.Value);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { Log.Error($"連線 {ip} 錯誤", ex); }
        catch { }
        finally
        {
            if (conn != null) await conn.DisposeAsync();
            tcp.Dispose();
            if (machine.Length > 0 && conn != null) Disconnected?.Invoke(machine, conn);
        }
    }

    static async Task<Msg?> ReadMsg(FramedConnection c, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(10000);
        var f = await c.ReadAsync(cts.Token);
        return f is { Kind: FrameKind.Json } fr ? fr.AsMsg() : null;
    }
}
