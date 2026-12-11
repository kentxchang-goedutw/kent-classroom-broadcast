using System.Buffers.Binary;
using System.Threading.Channels;

namespace ClassroomBroadcast.Shared;

public readonly record struct Frame(FrameKind Kind, byte[] Payload)
{
    public Msg AsMsg() => Msg.FromBytes(Payload);
    public static Frame Of(Msg m) => new(FrameKind.Json, m.ToBytes());
}

/// <summary>
/// 以「4 位元組長度 + 1 位元組種類 + 內容」為單位讀寫框架。
/// 控制訊息有獨立佇列且優先送出；媒體影格佇列有上限，塞住時丟棄舊影格（直到下一個關鍵幀），
/// 確保網路慢的學生不會拖慢其他人。
/// </summary>
public sealed class FramedConnection : IAsyncDisposable
{
    public const int MaxFrame = 32 * 1024 * 1024;
    readonly Stream _stream;
    readonly Channel<Frame> _control = Channel.CreateUnbounded<Frame>();
    readonly Channel<Frame> _media = Channel.CreateBounded<Frame>(new BoundedChannelOptions(8) { FullMode = BoundedChannelFullMode.Wait });
    readonly CancellationTokenSource _cts = new();
    readonly SemaphoreSlim _signal = new(0);
    Task? _writer;
    int _mediaDropped;

    public FramedConnection(Stream stream) => _stream = stream;

    public bool IsClosed => _cts.IsCancellationRequested;
    public event Action? Closed;
    /// <summary>媒體影格因佇列滿而被丟棄時觸發（呼叫端可要求關鍵幀）。</summary>
    public event Action? MediaDropped;

    public void Start() => _writer ??= Task.Run(WriteLoop);

    public void Send(Msg m) => SendFrame(Frame.Of(m));

    public void SendFrame(Frame f)
    {
        if (IsClosed) return;
        _control.Writer.TryWrite(f);
        _signal.Release();
    }

    /// <summary>送出可丟棄的媒體影格。回傳 false 表示已丟棄。</summary>
    public bool SendMedia(Frame f)
    {
        if (IsClosed) return false;
        if (!_media.Writer.TryWrite(f))
        {
            if (Interlocked.Increment(ref _mediaDropped) == 1) MediaDropped?.Invoke();
            return false;
        }
        _signal.Release();
        return true;
    }

    public int TakeDroppedCount() => Interlocked.Exchange(ref _mediaDropped, 0);

    /// <summary>清空待送的媒體影格（例如要改送關鍵幀時）。</summary>
    public void ClearMedia() { while (_media.Reader.TryRead(out _)) { } }

    async Task WriteLoop()
    {
        var header = new byte[5];
        try
        {
            while (!_cts.IsCancellationRequested)
            {
                await _signal.WaitAsync(_cts.Token);
                if (!_control.Reader.TryRead(out var f) && !_media.Reader.TryRead(out f)) continue;
                BinaryPrimitives.WriteInt32LittleEndian(header, f.Payload.Length);
                header[4] = (byte)f.Kind;
                await _stream.WriteAsync(header, _cts.Token);
                await _stream.WriteAsync(f.Payload, _cts.Token);
                await _stream.FlushAsync(_cts.Token);
            }
        }
        catch { Close(); }
    }

    /// <summary>讀取下一個框架；連線結束時回傳 null。</summary>
    public async Task<Frame?> ReadAsync(CancellationToken ct = default)
    {
        try
        {
            var header = new byte[5];
            if (!await ReadExactly(header, ct)) return null;
            int len = BinaryPrimitives.ReadInt32LittleEndian(header);
            if (len < 0 || len > MaxFrame) throw new InvalidDataException("框架長度不正確");
            var payload = new byte[len];
            if (!await ReadExactly(payload, ct)) return null;
            return new Frame((FrameKind)header[4], payload);
        }
        catch
        {
            Close();
            return null;
        }
    }

    async Task<bool> ReadExactly(byte[] buf, CancellationToken ct)
    {
        int read = 0;
        while (read < buf.Length)
        {
            int n = await _stream.ReadAsync(buf.AsMemory(read), ct);
            if (n == 0) return false;
            read += n;
        }
        return true;
    }

    public void Close()
    {
        if (_cts.IsCancellationRequested) return;
        _cts.Cancel();
        try { _stream.Dispose(); } catch { }
        Closed?.Invoke();
    }

    public async ValueTask DisposeAsync()
    {
        Close();
        if (_writer != null) try { await _writer; } catch { }
    }
}
