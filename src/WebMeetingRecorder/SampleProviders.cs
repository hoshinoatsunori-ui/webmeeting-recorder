using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace WebMeetingRecorder;

/// <summary>
/// 3ch 以上（5.1ch 仮想サラウンドのヘッドセット等）の音声を、先頭 2ch だけ取り出してステレオにする。
/// </summary>
internal sealed class FirstTwoChannelsSampleProvider : ISampleProvider
{
    private readonly ISampleProvider source;
    private readonly int sourceChannels;
    private float[] sourceBuffer = Array.Empty<float>();

    public FirstTwoChannelsSampleProvider(ISampleProvider source)
    {
        if (source.WaveFormat.Channels < 2)
            throw new ArgumentException("2ch 以上の入力が必要です。", nameof(source));
        this.source = source;
        sourceChannels = source.WaveFormat.Channels;
        WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(source.WaveFormat.SampleRate, 2);
    }

    public WaveFormat WaveFormat { get; }

    public int Read(float[] buffer, int offset, int count)
    {
        int frames = count / 2;
        int needed = frames * sourceChannels;
        if (sourceBuffer.Length < needed) sourceBuffer = new float[needed];

        int read = source.Read(sourceBuffer, 0, needed);
        int framesRead = read / sourceChannels;
        for (int f = 0; f < framesRead; f++)
        {
            buffer[offset + f * 2] = sourceBuffer[f * sourceChannels];
            buffer[offset + f * 2 + 1] = sourceBuffer[f * sourceChannels + 1];
        }
        return framesRead * 2;
    }
}

/// <summary>
/// 通過するサンプルを横取りして、ピークレベル計測と（任意で）個別ファイル書き込みを行う。
/// </summary>
internal sealed class TapSampleProvider : ISampleProvider
{
    private readonly ISampleProvider source;
    private readonly Action<float[], int, int>? onRead;
    private float peak;

    public TapSampleProvider(ISampleProvider source, Action<float[], int, int>? onRead = null)
    {
        this.source = source;
        this.onRead = onRead;
    }

    public WaveFormat WaveFormat => source.WaveFormat;

    /// <summary>前回取得してからの最大振幅 (0.0～1.0+) を返し、リセットする。</summary>
    public float TakePeak() => Interlocked.Exchange(ref peak, 0f);

    public int Read(float[] buffer, int offset, int count)
    {
        int read = source.Read(buffer, offset, count);
        float max = 0f;
        for (int i = 0; i < read; i++)
        {
            float v = Math.Abs(buffer[offset + i]);
            if (v > max) max = v;
        }
        // UI スレッドが読み出すまでの最大値を保持
        float current;
        do
        {
            current = Volatile.Read(ref peak);
            if (max <= current) break;
        } while (Interlocked.CompareExchange(ref peak, max, current) != current);

        onRead?.Invoke(buffer, offset, read);
        return read;
    }
}

internal static class SampleProviderHelpers
{
    /// <summary>任意チャンネル数の ISampleProvider をステレオに揃える。</summary>
    public static ISampleProvider ToStereo(ISampleProvider source) => source.WaveFormat.Channels switch
    {
        1 => new MonoToStereoSampleProvider(source),
        2 => source,
        _ => new FirstTwoChannelsSampleProvider(source),
    };

    /// <summary>-1.0～1.0 にクリップする（WaveFileWriter は 16bit 変換時にクリップしないため）。</summary>
    public static void Clamp(float[] buffer, int offset, int count)
    {
        for (int i = offset; i < offset + count; i++)
        {
            if (buffer[i] > 1f) buffer[i] = 1f;
            else if (buffer[i] < -1f) buffer[i] = -1f;
        }
    }
}
