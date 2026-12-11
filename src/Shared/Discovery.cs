using System.Net;
using System.Net.Sockets;
using System.Text;

namespace ClassroomBroadcast.Shared;

/// <summary>教師端以 UDP 廣播宣告自己（教室代碼 + 控制埠），學生端收聽後連線。</summary>
public static class Discovery
{
    const string Prefix = "CBS1|";

    public static string Beacon(string room, int port) => $"{Prefix}{room}|{port}";

    public static bool TryParse(string text, out string room, out int port)
    {
        room = ""; port = 0;
        if (!text.StartsWith(Prefix)) return false;
        var parts = text.Split('|');
        return parts.Length == 3 && int.TryParse(parts[2], out port) && (room = parts[1]).Length > 0;
    }

    /// <summary>教師端：每 2 秒送出一次廣播。</summary>
    public static async Task AnnounceLoop(string room, int port, CancellationToken ct)
    {
        using var udp = new UdpClient { EnableBroadcast = true };
        var data = Encoding.UTF8.GetBytes(Beacon(room, port));
        while (!ct.IsCancellationRequested)
        {
            foreach (var target in BroadcastAddresses())
                try { await udp.SendAsync(data, new IPEndPoint(target, Ports.Beacon), ct); } catch { }
            try { await Task.Delay(2000, ct); } catch { }
        }
    }

    /// <summary>學生端：等待指定教室的教師廣播，回傳教師 IP 與埠。</summary>
    public static async Task<IPEndPoint> WaitForTeacher(string room, CancellationToken ct)
    {
        using var udp = new UdpClient();
        udp.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
        udp.Client.Bind(new IPEndPoint(IPAddress.Any, Ports.Beacon));
        while (true)
        {
            var r = await udp.ReceiveAsync(ct);
            if (TryParse(Encoding.UTF8.GetString(r.Buffer), out var rm, out var port) && rm == room)
                return new IPEndPoint(r.RemoteEndPoint.Address, port);
        }
    }

    /// <summary>各網卡的子網路廣播位址（加上 255.255.255.255）。</summary>
    static IEnumerable<IPAddress> BroadcastAddresses()
    {
        yield return IPAddress.Broadcast;
        foreach (var ni in System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces())
        {
            if (ni.OperationalStatus != System.Net.NetworkInformation.OperationalStatus.Up) continue;
            foreach (var ua in ni.GetIPProperties().UnicastAddresses)
            {
                if (ua.Address.AddressFamily != AddressFamily.InterNetwork || IPAddress.IsLoopback(ua.Address)) continue;
                var ip = ua.Address.GetAddressBytes();
                var mask = ua.IPv4Mask.GetAddressBytes();
                var b = new byte[4];
                for (int i = 0; i < 4; i++) b[i] = (byte)(ip[i] | ~mask[i]);
                yield return new IPAddress(b);
            }
        }
    }
}
