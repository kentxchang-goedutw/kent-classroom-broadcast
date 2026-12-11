using NAudio.CoreAudioApi;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace ClassroomBroadcast.Media;

/// <summary>
/// 擷取教師電腦聲音（系統播放的聲音）＋可選的麥克風，混音成 32kHz 立體聲 16 位元 PCM，
/// 每 40 毫秒輸出一段（約 5 KB）。
/// </summary>
public sealed class AudioCapture : IDisposable
{
    public static readonly WaveFormat Format = new(32000, 16, 2);
    const int ChunkMs = 40;

    readonly WasapiLoopbackCapture _loop;
    readonly WasapiCapture? _mic;
    readonly BufferedWaveProvider _loopBuf;
    readonly BufferedWaveProvider? _micBuf;
    readonly ISampleProvider _mix;
    readonly System.Threading.Timer _timer;
    readonly float[] _floats;
    readonly Action<byte[]> _onChunk;

    public AudioCapture(bool microphone, Action<byte[]> onChunk)
    {
        _onChunk = onChunk;
        var target = WaveFormat.CreateIeeeFloatWaveFormat(Format.SampleRate, 2);
        var mixer = new MixingSampleProvider(target) { ReadFully = true };

        _loop = new WasapiLoopbackCapture();
        _loopBuf = new BufferedWaveProvider(_loop.WaveFormat) { DiscardOnBufferOverflow = true, BufferDuration = TimeSpan.FromSeconds(1), ReadFully = true };
        _loop.DataAvailable += (_, e) => _loopBuf.AddSamples(e.Buffer, 0, e.BytesRecorded);
        mixer.AddMixerInput(Convert(_loopBuf.ToSampleProvider(), target));

        if (microphone)
        {
            try
            {
                _mic = new WasapiCapture();
                _micBuf = new BufferedWaveProvider(_mic.WaveFormat) { DiscardOnBufferOverflow = true, BufferDuration = TimeSpan.FromSeconds(1), ReadFully = true };
                _mic.DataAvailable += (_, e) => _micBuf.AddSamples(e.Buffer, 0, e.BytesRecorded);
                mixer.AddMixerInput(Convert(_micBuf.ToSampleProvider(), target));
            }
            catch { _mic = null; }
        }
        _mix = mixer;
        _floats = new float[Format.SampleRate * 2 * ChunkMs / 1000];
        _loop.StartRecording();
        _mic?.StartRecording();
        _timer = new System.Threading.Timer(_ => Tick(), null, ChunkMs, ChunkMs);
    }

    static ISampleProvider Convert(ISampleProvider src, WaveFormat target)
    {
        if (src.WaveFormat.Channels == 1) src = new MonoToStereoSampleProvider(src);
        else if (src.WaveFormat.Channels > 2) src = new MultiplexingSampleProvider([src], 2);
        if (src.WaveFormat.SampleRate != target.SampleRate) src = new WdlResamplingSampleProvider(src, target.SampleRate);
        return src;
    }

    int _busy;
    void Tick()
    {
        if (Interlocked.Exchange(ref _busy, 1) == 1) return;
        try
        {
            int n = _mix.Read(_floats, 0, _floats.Length);
            var bytes = new byte[n * 2];
            bool silent = true;
            for (int i = 0; i < n; i++)
            {
                short s = (short)Math.Clamp(_floats[i] * 32767f, short.MinValue, short.MaxValue);
                if (s != 0) silent = false;
                bytes[i * 2] = (byte)s; bytes[i * 2 + 1] = (byte)(s >> 8);
            }
            if (!silent) _onChunk(bytes);
        }
        catch { }
        finally { _busy = 0; }
    }

    public void Dispose()
    {
        _timer.Dispose();
        try { _loop.StopRecording(); } catch { }
        try { _mic?.StopRecording(); } catch { }
        _loop.Dispose();
        _mic?.Dispose();
    }
}

/// <summary>學生端播放教師廣播的聲音（緩衝上限 300 毫秒，避免延遲累積）。</summary>
public sealed class AudioPlayer : IDisposable
{
    readonly BufferedWaveProvider _buf = new(AudioCapture.Format) { DiscardOnBufferOverflow = true, BufferDuration = TimeSpan.FromMilliseconds(300) };
    readonly WasapiOut _out;

    public AudioPlayer()
    {
        _out = new WasapiOut(AudioClientShareMode.Shared, 80);
        _out.Init(_buf);
        _out.Play();
    }

    public void Add(byte[] pcm) => _buf.AddSamples(pcm, 0, pcm.Length);

    public void Dispose()
    {
        try { _out.Stop(); } catch { }
        _out.Dispose();
    }
}
