using System.Buffers.Binary;
using System.Runtime.InteropServices;
using SharpGen.Runtime;
using Vortice.MediaFoundation;

namespace ClassroomBroadcast.Media;

/// <summary>影格封包：[旗標 1][寬 4][高 4][H.264 Annex-B 資料]。</summary>
public static class VideoPacket
{
    public const int HeaderSize = 9;

    public static byte[] Build(bool key, int w, int h, ReadOnlySpan<byte> data)
    {
        var buf = new byte[HeaderSize + data.Length];
        buf[0] = (byte)(key ? 1 : 0);
        BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(1), w);
        BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(5), h);
        data.CopyTo(buf.AsSpan(HeaderSize));
        return buf;
    }

    public static bool IsKey(byte[] p) => p.Length > 0 && (p[0] & 1) != 0;
    public static (int W, int H) Size(byte[] p) => (BinaryPrimitives.ReadInt32LittleEndian(p.AsSpan(1)), BinaryPrimitives.ReadInt32LittleEndian(p.AsSpan(5)));
}

/// <summary>Media Foundation 共用常數與輔助方法。</summary>
static unsafe class MF
{
    public static readonly Guid MT_MAJOR_TYPE = new("48eba18e-f8c9-4687-bf11-0a74c9f96a8f");
    public static readonly Guid MT_SUBTYPE = new("f7e34c9a-42e8-4714-b74b-cb29d72c35e5");
    public static readonly Guid MT_FRAME_SIZE = new("1652c33d-d6b2-4012-b834-72030849a37d");
    public static readonly Guid MT_FRAME_RATE = new("c459a2e8-3d2c-4e44-b132-fee5156c7bb0");
    public static readonly Guid MT_AVG_BITRATE = new("20332624-fb0d-4d9e-bd0d-cbf6786c102e");
    public static readonly Guid MT_INTERLACE_MODE = new("e2724bb8-e676-4806-b4b2-a8d6efb44ccd");
    public static readonly Guid MT_PIXEL_ASPECT_RATIO = new("c6376a1e-8d0a-4027-be45-6d9a0ad39bb6");
    public static readonly Guid MT_MPEG2_PROFILE = new("ad76a80b-2d5c-4e0b-b375-64e520137036");
    public static readonly Guid MT_DEFAULT_STRIDE = new("644b4e48-1e02-4516-b0eb-c01ca9d49ac6");
    public static readonly Guid MediaType_Video = new("73646976-0000-0010-8000-00AA00389B71");
    public static readonly Guid Format_H264 = new("34363248-0000-0010-8000-00AA00389B71");
    public static readonly Guid Format_NV12 = new("3231564E-0000-0010-8000-00AA00389B71");
    public static readonly Guid LOW_LATENCY = new("9c27891a-ed7a-40e1-88e8-b22727a024ee");
    public static readonly Guid CLSID_H264Encoder = new("6CA50344-051A-4DED-9779-A43305165E35");
    public static readonly Guid CLSID_H264Decoder = new("62CE7E72-4C71-4D20-B15D-452831A87D9D");
    static readonly Guid IID_IMFTransform = new("bf94c121-5b05-4e6f-8000-ba598961414d");
    static readonly Guid IID_ICodecAPI = new("901db4c7-31ce-41a2-85dc-8fa0bf41b8da");

    public static readonly Guid CODECAPI_GOPSize = new("95f31b26-95a4-41aa-9303-246a7fc6eef1");
    public static readonly Guid CODECAPI_ForceKeyFrame = new("398c1b98-8353-475a-9ef2-8f265d260345");
    public static readonly Guid CODECAPI_RateControlMode = new("1c0608e9-370c-4710-8a58-cb6181c42423");
    public static readonly Guid CODECAPI_MeanBitRate = new("f7222374-2144-4815-b550-a37f8e12ee52");

    public const int E_NEED_MORE_INPUT = unchecked((int)0xC00D6D72);
    public const int E_STREAM_CHANGE = unchecked((int)0xC00D6D61);
    public const int OUTPUT_PROVIDES_SAMPLES = 0x100, OUTPUT_CAN_PROVIDE_SAMPLES = 0x200;

    static int _started;
    public static void Startup()
    {
        if (Interlocked.Exchange(ref _started, 1) == 0) MediaFactory.MFStartup(true).CheckError();
    }

    [DllImport("ole32.dll")] static extern int CoCreateInstance(in Guid clsid, IntPtr outer, uint ctx, in Guid iid, out IntPtr ppv);
    [DllImport("ole32.dll")] static extern int CoInitializeEx(IntPtr reserved, uint coInit);

    public static IMFTransform Create(Guid clsid)
    {
        Startup();
        CoInitializeEx(IntPtr.Zero, 0); // MTA；已初始化時回傳錯誤，忽略
        int hr = CoCreateInstance(clsid, IntPtr.Zero, 1, IID_IMFTransform, out var p);
        if (hr < 0) throw new COMException("系統缺少 H.264 編解碼元件（Windows N 版需安裝「媒體功能套件」）", hr);
        return new IMFTransform(p);
    }

    public static ulong Pack(int hi, int lo) => ((ulong)(uint)hi << 32) | (uint)lo;

    [StructLayout(LayoutKind.Explicit, Size = 24)]
    struct Variant { [FieldOffset(0)] public ushort vt; [FieldOffset(8)] public uint ulVal; }

    /// <summary>透過 ICodecAPI 設定編碼器參數（不支援時忽略）。</summary>
    public static bool SetCodecValue(ComObject obj, Guid api, uint value)
    {
        Guid iid = IID_ICodecAPI;
        if (Marshal.QueryInterface(obj.NativePointer, in iid, out var p) != 0) return false;
        try
        {
            var vtbl = *(IntPtr**)p;
            var setValue = (delegate* unmanaged[Stdcall]<IntPtr, Guid*, Variant*, int>)vtbl[9];
            var v = new Variant { vt = 19 /*VT_UI4*/, ulVal = value };
            return setValue(p, &api, &v) >= 0;
        }
        finally { Marshal.Release(p); }
    }

    public static IMFSample NewSample(int size)
    {
        var s = MediaFactory.MFCreateSample();
        using var b = MediaFactory.MFCreateMemoryBuffer(size);
        s.AddBuffer(b);
        return s;
    }

    public static byte[] ReadSample(IMFSample s)
    {
        using var buf = s.ConvertToContiguousBuffer();
        buf.Lock(out var p, out _, out var len);
        try { return new Span<byte>((void*)p, len).ToArray(); }
        finally { buf.Unlock(); }
    }
}

/// <summary>
/// H.264 軟體編碼器（Windows 內建 Media Foundation，僅用 CPU，不依賴獨立顯卡）。
/// </summary>
public sealed unsafe class H264Encoder : IDisposable
{
    readonly IMFTransform _mft;
    readonly bool _providesSamples;
    readonly int _outSize;
    readonly long _duration;
    long _index;
    byte[]? _spsPps;

    public int Width { get; }
    public int Height { get; }
    public int Fps { get; }

    public H264Encoder(int width, int height, int fps, int bitrate)
    {
        Width = width & ~1; Height = height & ~1; Fps = Math.Clamp(fps, 1, 30);
        _duration = 10_000_000 / Fps;
        _mft = MF.Create(MF.CLSID_H264Encoder);
        try { _mft.Attributes.Set(MF.LOW_LATENCY, 1u); } catch { }
        MF.SetCodecValue(_mft, MF.CODECAPI_RateControlMode, 2); // UnconstrainedVBR：靜止畫面幾乎不占頻寬
        MF.SetCodecValue(_mft, MF.CODECAPI_MeanBitRate, (uint)bitrate);
        MF.SetCodecValue(_mft, MF.CODECAPI_GOPSize, (uint)(Fps * 2)); // 每 2 秒一個關鍵幀

        using (var outType = MediaFactory.MFCreateMediaType())
        {
            outType.Set(MF.MT_MAJOR_TYPE, MF.MediaType_Video);
            outType.Set(MF.MT_SUBTYPE, MF.Format_H264);
            outType.Set(MF.MT_AVG_BITRATE, (uint)bitrate);
            outType.Set(MF.MT_FRAME_SIZE, MF.Pack(Width, Height));
            outType.Set(MF.MT_FRAME_RATE, MF.Pack(Fps, 1));
            outType.Set(MF.MT_INTERLACE_MODE, 2u);
            outType.Set(MF.MT_PIXEL_ASPECT_RATIO, MF.Pack(1, 1));
            outType.Set(MF.MT_MPEG2_PROFILE, 66u); // Baseline：沒有 B 幀，延遲最低
            _mft.SetOutputType(0, outType, 0);
        }
        using (var inType = MediaFactory.MFCreateMediaType())
        {
            inType.Set(MF.MT_MAJOR_TYPE, MF.MediaType_Video);
            inType.Set(MF.MT_SUBTYPE, MF.Format_NV12);
            inType.Set(MF.MT_FRAME_SIZE, MF.Pack(Width, Height));
            inType.Set(MF.MT_FRAME_RATE, MF.Pack(Fps, 1));
            inType.Set(MF.MT_INTERLACE_MODE, 2u);
            inType.Set(MF.MT_PIXEL_ASPECT_RATIO, MF.Pack(1, 1));
            _mft.SetInputType(0, inType, 0);
        }
        var info = _mft.GetOutputStreamInfo(0);
        _providesSamples = (info.Flags & (MF.OUTPUT_PROVIDES_SAMPLES | MF.OUTPUT_CAN_PROVIDE_SAMPLES)) != 0;
        _outSize = Math.Max(info.Size, Width * Height * 2);
        _mft.ProcessMessage(TMessageType.MessageNotifyBeginStreaming, 0);
        _mft.ProcessMessage(TMessageType.MessageNotifyStartOfStream, 0);
    }

    /// <summary>編碼一張 NV12 畫面，回傳零到多個影格封包。</summary>
    public List<byte[]> Encode(byte[] nv12, bool forceKey)
    {
        if (forceKey) MF.SetCodecValue(_mft, MF.CODECAPI_ForceKeyFrame, 1);
        using (var sample = MF.NewSample(nv12.Length))
        {
            using (var buf = sample.GetBufferByIndex(0))
            {
                buf.Lock(out var p, out _, out _);
                Marshal.Copy(nv12, 0, p, nv12.Length);
                buf.Unlock();
                buf.CurrentLength = nv12.Length;
            }
            sample.SampleTime = _index * _duration;
            sample.SampleDuration = _duration;
            _index++;
            _mft.ProcessInput(0, sample, 0);
        }
        var result = new List<byte[]>();
        while (true)
        {
            var odb = new OutputDataBuffer { StreamID = 0 };
            IMFSample? mine = _providesSamples ? null : MF.NewSample(_outSize);
            odb.Sample = mine!;
            var hr = _mft.ProcessOutput(ProcessOutputFlags.None, 1, ref odb, out _);
            if (hr.Code == MF.E_NEED_MORE_INPUT) { mine?.Dispose(); break; }
            hr.CheckError();
            var data = MF.ReadSample(odb.Sample);
            if (!ReferenceEquals(odb.Sample, mine)) odb.Sample?.Dispose();
            mine?.Dispose();
            odb.Events?.Dispose();
            result.Add(Packetize(data));
        }
        return result;
    }

    /// <summary>判斷是否為關鍵幀；若關鍵幀沒帶 SPS/PPS，補上最近一次的 SPS/PPS，讓中途加入的學生也能解碼。</summary>
    byte[] Packetize(byte[] data)
    {
        bool idr = false, hasSps = false;
        int spsStart = -1, idrStart = -1;
        foreach (var (start, type) in Nal.Units(data))
        {
            if (type == 7) { hasSps = true; if (spsStart < 0) spsStart = start; }
            if (type == 5) { idr = true; if (idrStart < 0) idrStart = start; }
        }
        if (hasSps && idr && spsStart < idrStart) _spsPps = data[spsStart..idrStart];
        if (idr && !hasSps && _spsPps != null) data = [.. _spsPps, .. data];
        return VideoPacket.Build(idr, Width, Height, data);
    }

    public void Dispose()
    {
        try { _mft.ProcessMessage(TMessageType.MessageNotifyEndStreaming, 0); } catch { }
        _mft.Dispose();
    }
}

static class Nal
{
    /// <summary>列出 Annex-B 資料中每個 NAL 的起點（含起始碼）與類型。</summary>
    public static IEnumerable<(int Start, int Type)> Units(byte[] d)
    {
        for (int i = 0; i + 3 < d.Length; i++)
        {
            if (d[i] == 0 && d[i + 1] == 0 && d[i + 2] == 1)
            {
                int start = i > 0 && d[i - 1] == 0 ? i - 1 : i;
                yield return (start, d[i + 3] & 0x1F);
                i += 2;
            }
        }
    }
}

/// <summary>H.264 軟體解碼器（Windows 內建），輸出 BGRA。</summary>
public sealed unsafe class H264Decoder : IDisposable
{
    readonly IMFTransform _mft;
    int _outSize, _outWidth, _outHeight;
    long _ts;

    public H264Decoder(int width, int height)
    {
        _mft = MF.Create(MF.CLSID_H264Decoder);
        try { _mft.Attributes.Set(MF.LOW_LATENCY, 1u); } catch { }
        using (var inType = MediaFactory.MFCreateMediaType())
        {
            inType.Set(MF.MT_MAJOR_TYPE, MF.MediaType_Video);
            inType.Set(MF.MT_SUBTYPE, MF.Format_H264);
            inType.Set(MF.MT_FRAME_SIZE, MF.Pack(width, height));
            inType.Set(MF.MT_INTERLACE_MODE, 2u);
            _mft.SetInputType(0, inType, 0);
        }
        SelectOutput();
        _mft.ProcessMessage(TMessageType.MessageNotifyBeginStreaming, 0);
        _mft.ProcessMessage(TMessageType.MessageNotifyStartOfStream, 0);
    }

    void SelectOutput()
    {
        for (int i = 0; ; i++)
        {
            var t = _mft.GetOutputAvailableType(0, i);
            using (t)
            {
                if (t.GetGUID(MF.MT_SUBTYPE) != MF.Format_NV12) continue;
                _mft.SetOutputType(0, t, 0);
                var size = t.GetUInt64(MF.MT_FRAME_SIZE);
                _outWidth = (int)(size >> 32); _outHeight = (int)(size & 0xFFFFFFFF);
                break;
            }
        }
        _outSize = Math.Max(_mft.GetOutputStreamInfo(0).Size, _outWidth * _outHeight * 3 / 2);
    }

    /// <summary>解碼一個影格，若產生畫面則轉成 BGRA 寫入 dst（w×h）。回傳是否有新畫面。</summary>
    public bool Decode(ReadOnlySpan<byte> h264, int w, int h, IntPtr dst, int dstStride)
    {
        using (var sample = MF.NewSample(h264.Length))
        {
            using (var buf = sample.GetBufferByIndex(0))
            {
                buf.Lock(out var p, out _, out _);
                h264.CopyTo(new Span<byte>((void*)p, h264.Length));
                buf.Unlock();
                buf.CurrentLength = h264.Length;
            }
            sample.SampleTime = _ts; sample.SampleDuration = 1_000_000; _ts += 1_000_000;
            _mft.ProcessInput(0, sample, 0);
        }
        bool got = false;
        while (true)
        {
            using var mine = MF.NewSample(_outSize);
            var odb = new OutputDataBuffer { StreamID = 0, Sample = mine };
            var hr = _mft.ProcessOutput(ProcessOutputFlags.None, 1, ref odb, out _);
            odb.Events?.Dispose();
            if (hr.Code == MF.E_NEED_MORE_INPUT) break;
            if (hr.Code == MF.E_STREAM_CHANGE) { SelectOutput(); continue; }
            hr.CheckError();
            using var cbuf = mine.ConvertToContiguousBuffer();
            cbuf.Lock(out var p, out _, out var len);
            try
            {
                int stride = _outWidth;
                int alignedH = len / (stride * 3 / 2);
                if (alignedH < h || stride < w) continue;
                Yuv.Nv12ToBgra((byte*)p, stride, stride * alignedH, w, h, dst, dstStride);
                got = true;
            }
            finally { cbuf.Unlock(); }
        }
        return got;
    }

    public void Dispose()
    {
        try { _mft.ProcessMessage(TMessageType.MessageNotifyEndStreaming, 0); } catch { }
        _mft.Dispose();
    }
}
