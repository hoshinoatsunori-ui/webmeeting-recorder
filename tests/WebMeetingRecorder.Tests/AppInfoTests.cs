using Xunit;

namespace WebMeetingRecorder.Tests;

public class AppInfoTests
{
    /// <summary>表示用バージョンは csproj の Version（メジャー.マイナー.パッチ）と一致する。</summary>
    [Fact]
    public void DisplayVersion_MatchesProjectVersion()
    {
        Assert.Equal("1.1.0", AppInfo.DisplayVersion);
    }

    [Fact]
    public void WindowTitle_IncludesVersion()
    {
        Assert.Equal("Web会議レコーダー v1.1.0", AppInfo.WindowTitle);
    }
}
