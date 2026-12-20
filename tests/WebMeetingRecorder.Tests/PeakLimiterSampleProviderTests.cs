using NAudio.Wave;
using NAudio.Wave.SampleProviders;
using Xunit;

namespace WebMeetingRecorder.Tests;

public class PeakLimiterSampleProviderTests
{
    private sealed class ConstantSineProvider : ISampleProvider
    {
        private readonly double amp;
        private long frame;
        public ConstantSineProvider(double amp, int sr) { this.amp = amp; WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(sr, 2); }
        public WaveFormat WaveFormat { get; }
        public int Read(float[] buffer, int offset, int count)
        {
            for (int i = 0; i < count; i += 2, frame++)
            {
                float v = (float)(amp * Math.Sin(2 * Math.PI * 440 * frame / WaveFormat.SampleRate));
                buffer[offset + i] = v;
                buffer[offset + i + 1] = v;
            }
            return count;
        }
    }

    /// <summary>2 人が同時に話して和が 1.0 を超えても、ミックスは 0.95 を超えない。</summary>
    [Fact]
    public void OverlappingSpeakers_MixNeverExceeds095()
    {
        const int sr = 48000;
        var mixer = new MixingSampleProvider(WaveFormat.CreateIeeeFloatWaveFormat(sr, 2));
        mixer.AddMixerInput(new ConstantSineProvider(0.9, sr));
        mixer.AddMixerInput(new ConstantSineProvider(0.9, sr));
        var limiter = new PeakLimiterSampleProvider(mixer);

        var buf = new float[sr * 2];
        int read = limiter.Read(buf, 0, buf.Length);

        float max = buf.Take(read).Max(Math.Abs);
        Assert.True(max <= 0.95f, $"max = {max}");
    }

    /// <summary>上限より小さい音には手を加えない。</summary>
    [Fact]
    public void BelowCeiling_PassesThroughUnchanged()
    {
        const int sr = 48000;
        var source = new ConstantSineProvider(0.5, sr);
        var expected = new float[4800];
        new ConstantSineProvider(0.5, sr).Read(expected, 0, expected.Length);

        var buf = new float[4800];
        new PeakLimiterSampleProvider(source).Read(buf, 0, buf.Length);

        Assert.Equal(expected, buf);
    }
}
