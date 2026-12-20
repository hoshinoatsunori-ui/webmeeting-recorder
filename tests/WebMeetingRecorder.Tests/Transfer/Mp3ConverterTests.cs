using System.Runtime.InteropServices;
using NAudio.Wave;
using Xunit;

namespace WebMeetingRecorder.Tests;

public sealed class Mp3ConverterTests : IDisposable
{
    private readonly string dir = Path.Combine(Path.GetTempPath(), "wmr-mp3-" + Guid.NewGuid().ToString("N"));

    public Mp3ConverterTests() => Directory.CreateDirectory(dir);
    public void Dispose() => Directory.Delete(dir, true);

    [Fact]
    public void Convert_ProducesMp3_AndLeavesNoTempFile()
    {
        string wav = Path.Combine(dir, "会議_20261220_100000.wav");
        using (var w = new WaveFileWriter(wav, new WaveFormat(48000, 16, 2)))
        {
            for (int f = 0; f < 48000; f++)
            {
                float v = (float)(0.3 * Math.Sin(2 * Math.PI * 440 * f / 48000.0));
                w.WriteSample(v);
                w.WriteSample(v);
            }
        }

        string mp3;
        try
        {
            mp3 = Mp3Converter.Convert(wav);
        }
        catch (COMException)
        {
            return; // MediaFoundation が無い環境（Windows Server の CI など）では確認できない
        }

        Assert.Equal(Path.ChangeExtension(wav, ".mp3"), mp3);
        Assert.True(new FileInfo(mp3).Length > 0);
        Assert.Empty(Directory.GetFiles(dir, "~*"));
    }

    [Fact]
    public void Convert_InvalidWav_ThrowsAndLeavesNoTempFile()
    {
        string wav = Path.Combine(dir, "壊れた.wav");
        File.WriteAllBytes(wav, new byte[] { 1, 2, 3, 4, 5 });

        Assert.ThrowsAny<Exception>(() => Mp3Converter.Convert(wav));

        string mp3 = Path.ChangeExtension(wav, ".mp3");
        Assert.False(File.Exists(mp3));
        Assert.Empty(Directory.GetFiles(dir, "~*"));
    }
}
