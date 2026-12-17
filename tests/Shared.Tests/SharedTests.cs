using System.IO.Pipes;
using ClassroomBroadcast.Shared;

namespace ClassroomBroadcast.Tests;

public class SafeNameTests
{
    [Theory]
    [InlineData(@"..\..\Windows\system32\evil.exe", "evil.exe")]
    [InlineData("../../etc/passwd", "passwd")]
    [InlineData("作業:第1課?.sb3", "作業_第1課_.sb3")]
    [InlineData("CON.txt", "_CON.txt")]
    [InlineData("   ", "file")]
    [InlineData("..", "file")]
    public void File_RemovesPathsAndInvalidChars(string input, string expected) => Assert.Equal(expected, SafeName.File(input));

    [Fact]
    public void IsUnder_DetectsTraversal()
    {
        Assert.True(SafeName.IsUnder(@"C:\作業\701", @"C:\作業\701\a.txt"));
        Assert.False(SafeName.IsUnder(@"C:\作業\701", @"C:\作業\701\..\702\a.txt"));
        Assert.False(SafeName.IsUnder(@"C:\作業\701", @"C:\作業\7010\a.txt"));
    }

    [Theory]
    [InlineData("https://example.com", true)]
    [InlineData("http://192.168.1.1/a?b=1", true)]
    [InlineData("file:///C:/Windows/notepad.exe", false)]
    [InlineData("javascript:alert(1)", false)]
    [InlineData("cmd.exe", false)]
    public void IsWebUrl_OnlyHttp(string url, bool ok) => Assert.Equal(ok, SafeName.IsWebUrl(url));

    [Theory]
    [InlineData("youtube.com", "youtube.com")]
    [InlineData(" https://www.YouTube.com/watch?v=1 ", "youtube.com")]
    [InlineData("*.roblox.com", "roblox.com")]
    [InlineData("http://game.example.com.tw:8080/a", "game.example.com.tw")]
    [InlineData("bücher.example", "xn--bcher-kva.example")]
    [InlineData("a.com'; calc; '", null)]
    [InlineData("a.com' -x", null)]
    [InlineData("a.com\nb.com", null)]
    [InlineData("localhost", null)]
    [InlineData("8.8.8.8", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void Domain_CleansAndRejectsUnsafe(string? input, string? expected) => Assert.Equal(expected, SafeName.Domain(input));

    [Fact]
    public void IsExecutable()
    {
        Assert.True(SafeName.IsExecutable("setup.EXE"));
        Assert.True(SafeName.IsExecutable("a.ps1"));
        Assert.False(SafeName.IsExecutable("講義.pdf"));
    }
}

public class AuthTests
{
    [Fact]
    public void Proof_VerifiesOnlyWithSameKeyRoleNonceAndThumbprint()
    {
        var p = Auth.Proof("key", "T", "n1", "abc");
        Assert.True(Auth.Verify("key", "T", "n1", "ABC", p));
        Assert.False(Auth.Verify("other", "T", "n1", "abc", p));
        Assert.False(Auth.Verify("key", "S", "n1", "abc", p));
        Assert.False(Auth.Verify("key", "T", "n2", "abc", p));
        Assert.False(Auth.Verify("key", "T", "n1", "abd", p)); // 不同憑證（中間人）
        Assert.False(Auth.Verify("key", "T", "n1", "abc", ""));
    }

    [Fact]
    public void EmptyKey_WorksOnlyWhenBothSidesHaveNoKey()
    {
        var p = Auth.Proof("", "T", "n1", "abc");
        Assert.True(Auth.Verify("", "T", "n1", "abc", p));
        Assert.False(Auth.Verify("key", "T", "n1", "abc", p));
        Assert.False(Auth.Verify("", "T", "n1", "abc", Auth.Proof("key", "T", "n1", "abc")));
    }

    [Fact]
    public void NamePassword_VerifiesOnlyCorrectPassword()
    {
        var salt = Auth.NewNonce();
        var hash = Auth.PasswordHash("1234", salt);
        Assert.True(Auth.VerifyPassword("1234", salt, hash));
        Assert.False(Auth.VerifyPassword("12345", salt, hash));
        Assert.False(Auth.VerifyPassword("", "", ""));   // 老師未設定密碼
        Assert.False(Auth.VerifyPassword("1234", Auth.NewNonce(), hash));
    }

    [Theory]
    [InlineData("  A01 ", "A01")]
    [InlineData("", null)]
    [InlineData("a\nb", null)]
    [InlineData("1234567890123456789012345678901", null)]
    public void PcName_Cleaned(string input, string? expected) => Assert.Equal(expected, StudentConfig.CleanPcName(input));
}

public class DiscoveryTests
{
    [Fact]
    public void Beacon_RoundTrip()
    {
        Assert.True(Discovery.TryParse(Discovery.Beacon("ROOM1", 47800), out var room, out var port));
        Assert.Equal("ROOM1", room);
        Assert.Equal(47800, port);
        Assert.False(Discovery.TryParse("hello", out _, out _));
    }
}

public class FramingTests
{
    [Fact]
    public async Task Frames_RoundTrip_ControlAndMedia()
    {
        var name = "cbtest-" + Guid.NewGuid().ToString("N");
        using var server = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        using var client = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous);
        await Task.WhenAll(server.WaitForConnectionAsync(), client.ConnectAsync());
        var a = new FramedConnection(server); a.Start();
        var b = new FramedConnection(client); b.Start();

        a.Send(Msg.Create(T.Marquee, new MarqueeData("哈囉", 3, 72, "#FF0000", MarqueePosition.Top)));
        Assert.True(a.SendMedia(new Frame(FrameKind.Video, [1, 2, 3])));

        var f1 = await b.ReadAsync();
        var m = f1!.Value.AsMsg();
        Assert.Equal(T.Marquee, m.Type);
        var d = m.Get<MarqueeData>();
        Assert.Equal("哈囉", d.Text);
        Assert.Equal(MarqueePosition.Top, d.Position);
        var f2 = await b.ReadAsync();
        Assert.Equal(FrameKind.Video, f2!.Value.Kind);
        Assert.Equal(new byte[] { 1, 2, 3 }, f2.Value.Payload);

        await a.DisposeAsync();
        Assert.Null(await b.ReadAsync());
    }
}
