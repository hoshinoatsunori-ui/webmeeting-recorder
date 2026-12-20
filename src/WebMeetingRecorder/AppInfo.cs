using System.Reflection;

namespace WebMeetingRecorder;

/// <summary>アプリのバージョン表示（バージョンは csproj の Version で管理する）。</summary>
internal static class AppInfo
{
    public const string AppName = "Web会議レコーダー";

    /// <summary>「メジャー.マイナー.パッチ」形式のバージョン。</summary>
    public static string DisplayVersion { get; } =
        typeof(AppInfo).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";

    public static string WindowTitle => $"{AppName} v{DisplayVersion}";
}
