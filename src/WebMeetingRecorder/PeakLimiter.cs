using NAudio.Wave;

namespace WebMeetingRecorder;

/// <summary>
/// フレーム単位のピークリミッター。上限を超えそうなら即座に倍率を下げ、50ms の時定数で 1 に戻す。
/// </summary>
internal sealed class PeakLimiter
{
    private const double ReleaseSeconds = 0.05;

    private readonly float ceiling;
    private readonly double releaseCoef;
    private double gain = 1;

    public PeakLimiter(int sampleRate, float ceiling = 0.95f)
    {
        this.ceiling = ceiling;
        releaseCoef = 1 - Math.Exp(-1 / (ReleaseSeconds * sampleRate));
    }

    /// <summary>buffer[index]～buffer[index+channels-1] の 1 フレームを処理する。</summary>
    public void ProcessFrame(float[] buffer, int index, int channels)
    {
        double peak = 0;
        for (int c = 0; c < channels; c++)
            peak = Math.Max(peak, Math.Abs(buffer[index + c]));

        if (peak * gain > ceiling)
            gain = ceiling / peak;
        else
            gain += (1 - gain) * releaseCoef;

        if (gain >= 1) return; // 上限未満のときは手を加えない
        float g = (float)gain;
        for (int c = 0; c < channels; c++)
            buffer[index + c] = Math.Clamp(buffer[index + c] * g, -ceiling, ceiling);
    }

    public void Reset() => gain = 1;
}

/// <summary>ミックス後の音割れを防ぐ（2 人が同時に話して和が大きくなったとき）。</summary>
internal sealed class PeakLimiterSampleProvider : ISampleProvider
{
    private readonly ISampleProvider source;
    private readonly PeakLimiter limiter;
    private readonly int channels;

    public PeakLimiterSampleProvider(ISampleProvider source, float ceiling = 0.95f)
    {
        this.source = source;
        channels = source.WaveFormat.Channels;
        limiter = new PeakLimiter(source.WaveFormat.SampleRate, ceiling);
    }

    public WaveFormat WaveFormat => source.WaveFormat;

    public int Read(float[] buffer, int offset, int count)
    {
        int read = source.Read(buffer, offset, count);
        int frames = read / channels;
        for (int f = 0; f < frames; f++)
            limiter.ProcessFrame(buffer, offset + f * channels, channels);
        return read;
    }
}
