using NAudio.CoreAudioApi;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace WebMeetingRecorder;

/// <summary>
/// 出力デバイス（相手の声）を WASAPI ループバックで、入力デバイス（自分の声）を WASAPI で同時に録音し、
/// 1 本のステレオ WAV にミックスして保存する。
/// </summary>
public sealed class MeetingRecorder : IDisposable
{
    private readonly object sync = new();

    private WasapiLoopbackCapture? loopbackCapture;
    private WasapiCapture? micCapture;
    private WasapiOut? silencePlayer;

    private BufferedWaveProvider? systemBuffer;
    private BufferedWaveProvider? micBuffer;
    private VolumeSampleProvider? micVolume;
    private AutoGainSampleProvider? systemAutoGain;
    private AutoGainSampleProvider? micAutoGain;
    private TapSampleProvider? systemTap;
    private TapSampleProvider? micTap;
    private MixingSampleProvider? mixer;
    private PeakLimiterSampleProvider? mixOutput;

    private WaveFileWriter? mixWriter;
    private WaveFileWriter? systemWriter;
    private WaveFileWriter? micWriter;

    private float[] mixBuffer = Array.Empty<float>();
    private float[] tapCopyBuffer = Array.Empty<float>();
    private long framesWritten;
    private int outputSampleRate;
    private bool running;

    /// <summary>録音がエラーで止まったときに発生する（UI スレッドとは限らない）。</summary>
    public event EventHandler<Exception>? Faulted;

    public bool IsRecording { get { lock (sync) return running; } }

    public string? MixFilePath { get; private set; }
    public string? SystemFilePath { get; private set; }
    public string? MicFilePath { get; private set; }

    public TimeSpan Elapsed
    {
        get
        {
            lock (sync)
                return outputSampleRate == 0 ? TimeSpan.Zero : TimeSpan.FromSeconds((double)framesWritten / outputSampleRate);
        }
    }

    private float micGain = 1f;
    /// <summary>自分の声の音量倍率（1.0 = 等倍）。</summary>
    public float MicGain
    {
        get => micGain;
        set
        {
            micGain = value;
            var v = micVolume;
            if (v != null) v.Volume = value;
            var a = micAutoGain;
            if (a != null) a.GateReferenceGain = value;
        }
    }

    private bool autoLevelEnabled = true;
    /// <summary>相手・自分の音量を自動でそろえるか（録音中も切り替え可）。</summary>
    public bool AutoLevelEnabled
    {
        get => autoLevelEnabled;
        set
        {
            autoLevelEnabled = value;
            var s = systemAutoGain;
            if (s != null) s.Enabled = value;
            var m = micAutoGain;
            if (m != null) m.Enabled = value;
        }
    }

    public float TakeSystemPeak() => systemTap?.TakePeak() ?? 0f;
    public float TakeMicPeak() => micTap?.TakePeak() ?? 0f;

    /// <param name="renderDevice">相手の声が流れる出力デバイス（ヘッドセットのスピーカー側）</param>
    /// <param name="captureDevice">自分の声を拾う入力デバイス（ヘッドセットのマイク側）</param>
    /// <param name="mixFilePath">ミックス済み WAV の保存先</param>
    /// <param name="saveSeparateTracks">true なら相手の声・自分の声を個別 WAV にも保存する</param>
    public void Start(MMDevice renderDevice, MMDevice captureDevice, string mixFilePath, bool saveSeparateTracks)
    {
        lock (sync)
        {
            if (running) throw new InvalidOperationException("すでに録音中です。");
        }

        try
        {
            loopbackCapture = new WasapiLoopbackCapture(renderDevice);
            micCapture = new WasapiCapture(captureDevice, true, 50);

            var systemFormat = loopbackCapture.WaveFormat;
            var micFormat = micCapture.WaveFormat;

            // 出力フォーマットはループバック側に合わせる（相手の声はリサンプルしない）
            outputSampleRate = systemFormat.SampleRate;
            var mixFormat = WaveFormat.CreateIeeeFloatWaveFormat(outputSampleRate, 2);
            var fileFormat = new WaveFormat(outputSampleRate, 16, 2);

            // --- 相手の声（ループバック）---
            systemBuffer = new BufferedWaveProvider(systemFormat)
            {
                BufferDuration = TimeSpan.FromSeconds(5),
                DiscardOnBufferOverflow = true,
                ReadFully = true,
            };
            systemAutoGain = new AutoGainSampleProvider(SampleProviderHelpers.ToStereo(systemBuffer.ToSampleProvider()))
            {
                Enabled = autoLevelEnabled,
            };

            // --- 自分の声（マイク）---
            micBuffer = new BufferedWaveProvider(micFormat)
            {
                BufferDuration = TimeSpan.FromSeconds(5),
                DiscardOnBufferOverflow = true,
                ReadFully = true,
            };
            ISampleProvider micChain = SampleProviderHelpers.ToStereo(micBuffer.ToSampleProvider());
            if (micFormat.SampleRate != outputSampleRate)
                micChain = new WdlResamplingSampleProvider(micChain, outputSampleRate);
            micVolume = new VolumeSampleProvider(micChain) { Volume = micGain };
            // マイク音量（手動）をかけたあとで自動調整する
            micAutoGain = new AutoGainSampleProvider(micVolume) { Enabled = autoLevelEnabled, GateReferenceGain = micGain };

            MixFilePath = mixFilePath;
            mixWriter = new WaveFileWriter(mixFilePath, fileFormat);
            if (saveSeparateTracks)
            {
                string dir = Path.GetDirectoryName(mixFilePath)!;
                string name = Path.GetFileNameWithoutExtension(mixFilePath);
                SystemFilePath = Path.Combine(dir, name + "_相手.wav");
                MicFilePath = Path.Combine(dir, name + "_自分.wav");
                systemWriter = new WaveFileWriter(SystemFilePath, fileFormat);
                micWriter = new WaveFileWriter(MicFilePath, fileFormat);
            }
            else
            {
                SystemFilePath = null;
                MicFilePath = null;
            }

            systemTap = new TapSampleProvider(systemAutoGain, systemWriter == null ? null : (b, o, c) => WriteClamped(systemWriter, b, o, c));
            micTap = new TapSampleProvider(micAutoGain,micWriter == null ? null : (b, o, c) => WriteClamped(micWriter, b, o, c));

            mixer = new MixingSampleProvider(mixFormat) { ReadFully = true };
            mixer.AddMixerInput(systemTap);
            mixer.AddMixerInput(micTap);
            // 2 人が同時に話して和が大きくなっても音割れしないよう、ミックス後にリミッターを通す
            mixOutput = new PeakLimiterSampleProvider(mixer);

            // 何も再生されていない間、WASAPI ループバックはデータを返さない（録音が詰まる）ため、
            // 同じ出力デバイスに無音を流し続けてループバックのデータを途切れさせない。
            silencePlayer = new WasapiOut(renderDevice, AudioClientShareMode.Shared, true, 100);
            silencePlayer.Init(new SilenceProvider(systemFormat));

            loopbackCapture.DataAvailable += OnLoopbackData;
            micCapture.DataAvailable += OnMicData;
            loopbackCapture.RecordingStopped += OnCaptureStopped;
            micCapture.RecordingStopped += OnCaptureStopped;

            framesWritten = 0;
            lock (sync) running = true;

            silencePlayer.Play();
            micCapture.StartRecording();
            loopbackCapture.StartRecording();
        }
        catch
        {
            Cleanup();
            throw;
        }
    }

    /// <summary>録音を停止してファイルを確定する。</summary>
    public void Stop()
    {
        lock (sync)
        {
            if (!running) return;
            running = false;
        }
        Cleanup();
    }

    private void OnLoopbackData(object? sender, WaveInEventArgs e)
    {
        if (e.BytesRecorded <= 0) return;
        lock (sync)
        {
            if (!running || systemBuffer == null || mixOutput == null || mixWriter == null) return;

            systemBuffer.AddSamples(e.Buffer, 0, e.BytesRecorded);

            // ループバックの到着量をクロックとして、同じ長さだけミックスして書き出す
            int frames = e.BytesRecorded / systemBuffer.WaveFormat.BlockAlign;
            int samples = frames * 2;
            if (mixBuffer.Length < samples) mixBuffer = new float[samples];

            int read = mixOutput.Read(mixBuffer, 0, samples);
            SampleProviderHelpers.Clamp(mixBuffer, 0, read);
            mixWriter.WriteSamples(mixBuffer, 0, read);
            framesWritten += read / 2;
        }
    }

    private void OnMicData(object? sender, WaveInEventArgs e)
    {
        var buffer = micBuffer;
        if (buffer == null || e.BytesRecorded <= 0) return;
        buffer.AddSamples(e.Buffer, 0, e.BytesRecorded);

        // デバイス間のクロックずれでマイク側の遅延が溜まり続けないよう、
        // 400ms を超えたら 100ms まで古いデータを捨てる。
        var fmt = buffer.WaveFormat;
        if (buffer.BufferedDuration > TimeSpan.FromMilliseconds(400))
        {
            int keep = fmt.AverageBytesPerSecond / 10;
            int discard = buffer.BufferedBytes - keep;
            discard -= discard % fmt.BlockAlign;
            if (discard > 0)
            {
                var trash = new byte[discard];
                buffer.Read(trash, 0, discard);
            }
        }
    }

    private void OnCaptureStopped(object? sender, StoppedEventArgs e)
    {
        if (e.Exception == null) return;
        bool wasRunning;
        lock (sync) wasRunning = running;
        if (wasRunning) Faulted?.Invoke(this, e.Exception);
    }

    private void WriteClamped(WaveFileWriter writer, float[] buffer, int offset, int count)
    {
        // ミキサーへ渡す元データは書き換えないようコピーしてからクリップ
        if (tapCopyBuffer.Length < count) tapCopyBuffer = new float[count];
        Array.Copy(buffer, offset, tapCopyBuffer, 0, count);
        SampleProviderHelpers.Clamp(tapCopyBuffer, 0, count);
        writer.WriteSamples(tapCopyBuffer, 0, count);
    }

    private void Cleanup()
    {
        // Dispose はキャプチャスレッドの終了を待つ。ロック外で呼ぶこと。
        if (loopbackCapture != null) loopbackCapture.DataAvailable -= OnLoopbackData;
        if (micCapture != null) micCapture.DataAvailable -= OnMicData;
        loopbackCapture?.Dispose();
        micCapture?.Dispose();
        silencePlayer?.Dispose();
        loopbackCapture = null;
        micCapture = null;
        silencePlayer = null;

        lock (sync)
        {
            running = false;
            mixWriter?.Dispose();
            systemWriter?.Dispose();
            micWriter?.Dispose();
            mixWriter = null;
            systemWriter = null;
            micWriter = null;
            mixer = null;
            mixOutput = null;
            micVolume = null;
            systemAutoGain = null;
            micAutoGain = null;
            systemBuffer = null;
            micBuffer = null;
        }
    }

    public void Dispose() => Stop();
}
