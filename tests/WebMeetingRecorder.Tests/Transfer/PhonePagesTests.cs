using Xunit;

namespace WebMeetingRecorder.Tests;

public class PhonePagesTests
{
    private const string Token = "abcDEF123_-xyzXYZ00000";
    private const string Warning = "200MB を超えています（NotebookLM に入らない可能性があります）";

    private static SendableRecording Item(string name, long size = 1_000_000, bool over = false, string id = "20261220153000") =>
        new(@"C:\x\" + name, name, size, new DateTime(2026, 12, 20, 15, 30, 0), over, id);

    private static int Count(string s, string sub)
    {
        int n = 0, i = 0;
        while ((i = s.IndexOf(sub, i, StringComparison.Ordinal)) >= 0) { n++; i += sub.Length; }
        return n;
    }

    [Fact]
    public void RenderIndex_LinksEachItemByIndex()
    {
        var html = PhonePages.RenderIndex(new[] { Item("会議_2026-12-21_0900.mp3", id: "20261221090000"), Item("会議_2026-12-20_1530.mp3", id: "20261220153000") }, Token);

        Assert.Contains($"href=\"/{Token}/f/20261221090000\"", html);
        Assert.Contains($"href=\"/{Token}/f/20261220153000\"", html);
        Assert.Contains("会議_2026-12-21_0900.mp3", html);
        Assert.Contains("会議_2026-12-20_1530.mp3", html);
    }

    [Fact]
    public void RenderIndex_ShowsWarningOnlyForOverLimit()
    {
        var html = PhonePages.RenderIndex(new[] { Item("a.mp3", 250_000_000, over: true), Item("b.mp3") }, Token);
        Assert.Equal(1, Count(html, Warning));
    }

    [Fact]
    public void RenderIndex_EscapesHtml()
    {
        var html = PhonePages.RenderIndex(new[] { Item("a<b>&.mp3") }, Token);
        Assert.Contains("a&lt;b&gt;&amp;.mp3", html);
        Assert.DoesNotContain("a<b>", html);
    }

    [Fact]
    public void RenderIndex_Empty_ShowsMessage() =>
        Assert.Contains("送れる録音がありません", PhonePages.RenderIndex(Array.Empty<SendableRecording>(), Token));

    [Fact]
    public void RenderIndex_LinksGuide() =>
        Assert.Contains($"href=\"/{Token}/guide\"", PhonePages.RenderIndex(Array.Empty<SendableRecording>(), Token));

    [Fact]
    public void RenderGuide_ContainsSetupSteps()
    {
        var html = PhonePages.RenderGuide(Token);
        foreach (var word in new[] { "会議録音", "送信済み", "ショートカット", "NotebookLM" })
            Assert.Contains(word, html);
        Assert.Contains($"href=\"/{Token}/\"", html);
    }
}
