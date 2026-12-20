using NAudio.Wave;
using Xunit;

namespace WebMeetingRecorder.Tests;

public class AutoGainSampleProviderTests
{
    private const int Channels = 2;

    /// <summary>配列をそのまま返すテスト用の入力。</summary>
    private sealed class ArraySampleProvider : ISampleProvider
    {
        private readonly float[] data;
        private int position;

        public ArraySampleProvider(float[] data, int sampleRate, int channels)
        {
            this.data = data;
            WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(sampleRate, channels);
        }

        public WaveFormat WaveFormat { get; }

        public int Read(float[] buffer, int offset, int count)
        {
            int n = Math.Min(count, data.Length - position);
            Array.Copy(data, position, buffer, offset, n);
            position += n;
            return n;
        }
    }

    /// <summary>440Hz のステレオ正弦波。</summary>
    private static float[] Sine(double amp, double seconds, int sr)
    {
        int frames = (int)(seconds * sr);
        var buf = new float[frames * Channels];
        for (int f = 0; f < frames; f++)
        {
            float v = (float)(amp * Math.Sin(2 * Math.PI * 440 * f / sr));
            buf[f * 2] = v;
            buf[f * 2 + 1] = v;
        }
        return buf;
    }

    private static double Rms(float[] buf, int start, int count)
    {
        double sum = 0;
        for (int i = start; i < start + count; i++) sum += (double)buf[i] * buf[i];
        return Math.Sqrt(sum / count);
    }

    private static double RmsDb(float[] buf, int start, int count) => 20 * Math.Log10(Rms(buf, start, count));

    /// <summary>入力全体を一定サイズずつ読み出して出力を返す。</summary>
    private static float[] Process(AutoGainSampleProvider agc, int totalSamples, int chunk = 4800)
    {
        var output = new float[totalSamples];
        int pos = 0;
        while (pos < totalSamples)
        {
            int read = agc.Read(output, pos, Math.Min(chunk, totalSamples - pos));
            if (read == 0) break;
            pos += read;
        }
        return output;
    }

    private static AutoGainSampleProvider Create(float[] input, int sr) =>
        new(new ArraySampleProvider(input, sr, Channels));

    [Theory]
    [InlineData(48000)]
    [InlineData(44100)]
    public void QuietSpeech_IsBoostedTowardTarget(int sr)
    {
        var input = Sine(0.03, 10, sr);
        var output = Process(Create(input, sr), input.Length);

        int lastSecond = sr * Channels;
        double db = RmsDb(output, output.Length - lastSecond, lastSecond);
        Assert.InRange(db, -22, -18);
    }

    [Fact]
    public void LoudSpeech_IsReduced()
    {
        const int sr = 48000;
        var input = Sine(0.5, 10, sr);
        var output = Process(Create(input, sr), input.Length);

        int lastSecond = sr * Channels;
        double db = RmsDb(output, output.Length - lastSecond, lastSecond);
        Assert.InRange(db, -22, -18);
    }

    /// <summary>実機の小声（ヘッドセットマイクの生レベル RMS 約 -55 dBFS）が目標付近まで持ち上がる。</summary>
    [Fact]
    public void Whisper_IsBoostedTowardTarget()
    {
        const int sr = 48000;
        var input = Sine(0.0025, 10, sr); // RMS 約 -55 dBFS
        var output = Process(Create(input, sr), input.Length);

        int lastSecond = sr * Channels;
        double db = RmsDb(output, output.Length - lastSecond, lastSecond);
        Assert.InRange(db, -22, -18);
    }

    /// <summary>実機の背景雑音（RMS 約 -71 dBFS）は持ち上げない。</summary>
    [Fact]
    public void BelowGate_IsNotBoosted()
    {
        const int sr = 48000;
        var input = Sine(0.0004, 10, sr); // RMS 約 -71 dBFS
        var output = Process(Create(input, sr), input.Length);

        double ratio = Rms(output, 0, output.Length) / Rms(input, 0, input.Length);
        Assert.InRange(ratio, 0.95, 1.05);
    }

    [Fact]
    public void SuddenLoudBurst_NeverExceeds095()
    {
        const int sr = 48000;
        var input = Sine(0.03, 5, sr).Concat(Sine(1.0, 1, sr)).ToArray();
        var output = Process(Create(input, sr), input.Length);

        float max = output.Max(Math.Abs);
        Assert.True(max <= 0.95f, $"max = {max}");
    }

    /// <summary>小声で倍率が上がり切った後に普通の声が来たら、1 秒以内に目標倍率の 3dB 以内まで下がる（dB 単位で追従）。</summary>
    [Fact]
    public void LoudAfterWhisper_GainFallsWithinOneSecond()
    {
        const int sr = 48000;
        var input = Sine(0.0025, 5, sr).Concat(Sine(0.3, 1, sr)).ToArray();
        var agc = Create(input, sr);
        Process(agc, input.Length);

        double desiredDb = -20 - 20 * Math.Log10(0.3 / Math.Sqrt(2)); // 約 -6.5 dB
        double gainDb = 20 * Math.Log10(agc.CurrentGain);
        Assert.InRange(gainDb, desiredDb - 3, desiredDb + 3);
    }

    /// <summary>マイク音量スライダーで持ち上げた雑音は、雑音のまま扱う（線はスライダー前の音量で判定）。</summary>
    [Fact]
    public void NoiseRaisedBySlider_IsNotBoosted()
    {
        const int sr = 48000;
        var input = Sine(0.00035 * 3, 10, sr); // 生 -72 dBFS の雑音をスライダー 300% にした（約 -62.5 dBFS）
        var agc = Create(input, sr);
        agc.GateReferenceGain = 3f;
        var output = Process(agc, input.Length);

        double ratio = Rms(output, 0, output.Length) / Rms(input, 0, input.Length);
        Assert.InRange(ratio, 0.95, 1.05);
    }

    [Fact]
    public void Disabled_PassesThroughUnchanged()
    {
        const int sr = 48000;
        var input = Sine(0.03, 2, sr);
        var agc = Create(input, sr);
        agc.Enabled = false;
        var output = Process(agc, input.Length);

        Assert.Equal(input, output);
    }

    [Fact]
    public void OddReadSizes_SameResultAsSingleRead()
    {
        const int sr = 48000;
        var input = Sine(0.03, 3, sr).Concat(Sine(0.6, 0.5, sr)).ToArray();

        var single = new float[input.Length];
        int got = Create(input, sr).Read(single, 0, input.Length);
        Assert.Equal(input.Length, got);

        var agc = Create(input, sr);
        var chunked = new float[input.Length];
        int[] sizes = { 37 * 2, 1000, 6 };
        int pos = 0, k = 0;
        while (pos < input.Length)
        {
            int read = agc.Read(chunked, pos, Math.Min(sizes[k++ % sizes.Length], input.Length - pos));
            if (read == 0) break;
            pos += read;
        }
        Assert.Equal(input.Length, pos);

        for (int i = 0; i < input.Length; i++)
            Assert.True(Math.Abs(single[i] - chunked[i]) <= 1e-6, $"index {i}: {single[i]} vs {chunked[i]}");
    }
}
