using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using ClassroomBroadcast.Shared;

namespace ClassroomBroadcast.Service;

/// <summary>以具名管道與使用者桌面上的學生端程式（Agent）溝通。同時只接受一個 Agent。</summary>
sealed class AgentHost(Action<bool> onConnected, Action<Frame> onFrame, Action onDisconnected)
{
    FramedConnection? _conn;
    bool _everConnected;

    public void Send(Msg m) => _conn?.Send(m);
    public void SendMedia(Frame f) => _conn?.SendMedia(f);

    public async Task Run(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            NamedPipeServerStream pipe;
            try
            {
                var sec = new PipeSecurity();
                sec.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.AuthenticatedUserSid, null), PipeAccessRights.ReadWrite, AccessControlType.Allow));
                sec.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), PipeAccessRights.FullControl, AccessControlType.Allow));
                sec.AddAccessRule(new PipeAccessRule(WindowsIdentity.GetCurrent().User!, PipeAccessRights.FullControl, AccessControlType.Allow));
                pipe = NamedPipeServerStreamAcl.Create(Ports.AgentPipe, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 1 << 20, 1 << 20, sec);
                await pipe.WaitForConnectionAsync(ct);
            }
            catch (OperationCanceledException) { break; }
            catch (Exception ex) { Log.Error("建立管道失敗", ex); await Task.Delay(2000, ct); continue; }

            var conn = new FramedConnection(pipe);
            conn.Start();
            _conn = conn;
            bool restarted = _everConnected;
            _everConnected = true;
            Log.Info(restarted ? "學生端程式重新連上" : "學生端程式已連上");
            onConnected(restarted);
            while (true)
            {
                var f = await conn.ReadAsync(ct);
                if (f == null) break;
                try { onFrame(f.Value); } catch (Exception ex) { Log.Error("處理學生端訊息錯誤", ex); }
            }
            _conn = null;
            await conn.DisposeAsync();
            onDisconnected();
            Log.Info("學生端程式中斷");
        }
    }
}
