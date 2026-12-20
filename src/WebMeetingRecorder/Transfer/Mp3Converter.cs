using NAudio.Wave;

namespace WebMeetingRecorder;

/// <summary>WAV を MP3 に変換する（Windows 標準の Media Foundation を使用）。</summary>
internal static class Mp3Converter
{
    /// <summary>文字起こし向けのビットレート。200MB（NotebookLM の上限）までで約 3 時間半入る。</summary>
    public const int BitRate = 128_000;

    /// <summary>
    /// 同じフォルダに同名の .mp3 を作り、そのパスを返す。
    /// 書き込み途中のファイルが送る一覧に出ないよう、「~名前.mp3」に書いてから名前を変える
    /// （Media Foundation は拡張子で形式を決めるので、一時ファイルも .mp3 にする）。
    /// </summary>
    public static string Convert(string wavPath)
    {
        string mp3Path = Path.ChangeExtension(wavPath, ".mp3");
        string tempPath = Path.Combine(Path.GetDirectoryName(mp3Path)!, "~" + Path.GetFileName(mp3Path));
        try
        {
            using (var reader = new WaveFileReader(wavPath))
                MediaFoundationEncoder.EncodeToMp3(reader, tempPath, BitRate);
            File.Move(tempPath, mp3Path, overwrite: true);
            return mp3Path;
        }
        catch
        {
            try { File.Delete(tempPath); } catch { /* 消せなくても元の例外を優先 */ }
            throw;
        }
    }
}
