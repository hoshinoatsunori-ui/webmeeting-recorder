using NAudio.Wave;

namespace WebMeetingRecorder;

/// <summary>
/// 音量を目標の大きさへ自動で近づける（文字起こし向けに相手・自分の音量をそろえる）。
/// 50ms ごとに RMS を測って目標倍率を決め、倍率は滑らかに追従させる。
/// 無音・小さな雑音の区間では倍率を上げず、最後にリミッターで音割れを防ぐ。
/// </summary>
internal sealed class AutoGainSampleProvider : ISampleProvider
{
    private const double TargetRmsDb = -20;
    private const double MinGainDb = -12;
    // ヘッドセットの小声は生レベルで -50～-65 dBFS、背景雑音は -75～-80 dBFS だった（実測）。
    // 小声を目標まで上げられるよう上限を +36dB、雑音とみなす線を -65 dBFS にしている。
    private const double MaxGainDb = 36;
    private const double GateDb = -65;
    private const double BlockSeconds = 0.05;
    private const double AttackSeconds = 0.3;
    private const double ReleaseSeconds = 1.0;
    private const double LimiterReleaseSeconds = 0.05;
    private const float Ceiling = 0.95f;

    private static readonly double TargetRms = DbToLinear(TargetRmsDb);
    private static readonly double MinGain = DbToLinear(MinGainDb);
    private static readonly double MaxGain = DbToLinear(MaxGainDb);
    private static readonly double GateRms = DbToLinear(GateDb);

    private readonly ISampleProvider source;
    private readonly int channels;
    private readonly int blockFrames;
    private readonly double attackCoef;
    private readonly double releaseCoef;
    private readonly double limiterReleaseCoef;

    private volatile bool enabled = true;
    private double gain = 1;
    private double desiredGain = 1;
    private double limiterGain = 1;
    private double blockSum;
    private int blockCount;

    public AutoGainSampleProvider(ISampleProvider source)
    {
        this.source = source;
        int sr = source.WaveFormat.SampleRate;
        channels = source.WaveFormat.Channels;
        blockFrames = Math.Max(1, (int)(sr * BlockSeconds));
        attackCoef = 1 - Math.Exp(-1 / (AttackSeconds * sr));
        releaseCoef = 1 - Math.Exp(-1 / (ReleaseSeconds * sr));
        limiterReleaseCoef = 1 - Math.Exp(-1 / (LimiterReleaseSeconds * sr));
    }

    public WaveFormat WaveFormat => source.WaveFormat;

    /// <summary>false の間は入力をそのまま返す（録音中に UI スレッドから切り替え可）。</summary>
    public bool Enabled
    {
        get => enabled;
        set => enabled = value;
    }

    /// <summary>現在の倍率（リミッター適用前）。</summary>
    public float CurrentGain => (float)gain;

    public int Read(float[] buffer, int offset, int count)
    {
        int read = source.Read(buffer, offset, count);
        if (!enabled)
        {
            Reset();
            return read;
        }

        int frames = read / channels;
        for (int f = 0; f < frames; f++)
        {
            int i = offset + f * channels;

            // --- レベル計測（ブロック単位）---
            for (int c = 0; c < channels; c++)
                blockSum += (double)buffer[i + c] * buffer[i + c];
            if (++blockCount >= blockFrames)
            {
                double rms = Math.Sqrt(blockSum / (blockFrames * channels));
                if (rms >= GateRms)
                    desiredGain = Math.Clamp(TargetRms / rms, MinGain, MaxGain);
                blockSum = 0;
                blockCount = 0;
            }

            // --- 倍率の追従（下げるときは速く、上げるときはゆっくり）---
            gain += (desiredGain - gain) * (desiredGain < gain ? attackCoef : releaseCoef);

            // --- リミッター ---
            double peak = 0;
            for (int c = 0; c < channels; c++)
                peak = Math.Max(peak, Math.Abs(buffer[i + c] * gain));
            if (peak * limiterGain > Ceiling)
                limiterGain = Ceiling / peak;
            else
                limiterGain += (1 - limiterGain) * limiterReleaseCoef;

            float g = (float)(gain * limiterGain);
            for (int c = 0; c < channels; c++)
                buffer[i + c] = Math.Clamp(buffer[i + c] * g, -Ceiling, Ceiling);
        }
        return read;
    }

    private void Reset()
    {
        gain = desiredGain = limiterGain = 1;
        blockSum = 0;
        blockCount = 0;
    }

    private static double DbToLinear(double db) => Math.Pow(10, db / 20);
}
