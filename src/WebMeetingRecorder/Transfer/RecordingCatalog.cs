using System.Globalization;
using System.Text.RegularExpressions;

namespace WebMeetingRecorder;

/// <summary>iPhone へ送れる録音 1 件。</summary>
/// <param name="Id">録音日時（yyyyMMddHHmmss）。配信ページのリンクに使う、一覧が変わっても変わらない ID。</param>
internal sealed record SendableRecording(string Path, string DownloadName, long Size, DateTime RecordedAt, bool ExceedsNotebookLmLimit, string Id);

/// <summary>保存フォルダから、iPhone へ送る対象（ミックスの MP3）を集める。</summary>
internal static partial class RecordingCatalog
{
    /// <summary>NotebookLM のローカルアップロード上限（200MB）。</summary>
    public const long NotebookLmLimitBytes = 200_000_000;

    // 会議_yyyyMMdd_HHmmss.ext（個別トラックは _相手 / _自分 が付く）
    [GeneratedRegex(@"^会議_(\d{8})_(\d{6})(\.\w+)$")]
    private static partial Regex MixName();

    public static IReadOnlyList<SendableRecording> ListSendable(string folder, IReadOnlySet<string> excludedPaths)
    {
        if (!Directory.Exists(folder)) return Array.Empty<SendableRecording>();

        return Directory.EnumerateFiles(folder, "会議_*.mp3", SearchOption.TopDirectoryOnly)
            .Where(p => IsMix(p) && !excludedPaths.Contains(Path.GetFullPath(p)))
            .Select(p =>
            {
                var info = new FileInfo(p);
                return new SendableRecording(
                    info.FullName,
                    ToDownloadName(info.Name),
                    info.Length,
                    ParseRecordedAt(info.Name) ?? info.LastWriteTime,
                    info.Length > NotebookLmLimitBytes,
                    IdOf(info.Name));
            })
            .OrderByDescending(r => r.RecordedAt)
            .ToList();
    }

    public static IReadOnlyList<string> ListWavWithoutMp3(string folder, IReadOnlySet<string> excludedPaths)
    {
        if (!Directory.Exists(folder)) return Array.Empty<string>();

        return Directory.EnumerateFiles(folder, "会議_*.wav", SearchOption.TopDirectoryOnly)
            .Select(Path.GetFullPath)
            .Where(p => IsMix(p) && !excludedPaths.Contains(p) && !File.Exists(Path.ChangeExtension(p, ".mp3")))
            .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>「会議_yyyyMMdd_HHmmss.mp3」を NotebookLM で読みやすい「会議_yyyy-MM-dd_HHmm.mp3」にする。</summary>
    public static string ToDownloadName(string fileName)
    {
        var m = MixName().Match(fileName);
        var at = ParseRecordedAt(fileName);
        if (!m.Success || at == null) return fileName;
        return $"会議_{at.Value:yyyy-MM-dd_HHmm}{m.Groups[3].Value}";
    }

    private static string IdOf(string fileName)
    {
        var m = MixName().Match(fileName);
        return m.Groups[1].Value + m.Groups[2].Value;
    }

    private static bool IsMix(string path) => MixName().IsMatch(Path.GetFileName(path));

    private static DateTime? ParseRecordedAt(string fileName)
    {
        var m = MixName().Match(fileName);
        if (!m.Success) return null;
        return DateTime.TryParseExact(m.Groups[1].Value + m.Groups[2].Value, "yyyyMMddHHmmss",
            CultureInfo.InvariantCulture, DateTimeStyles.None, out var at) ? at : null;
    }
}
