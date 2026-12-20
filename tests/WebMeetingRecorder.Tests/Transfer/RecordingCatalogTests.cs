using Xunit;

namespace WebMeetingRecorder.Tests;

public sealed class RecordingCatalogTests : IDisposable
{
    private readonly string dir = Path.Combine(Path.GetTempPath(), "wmr-catalog-" + Guid.NewGuid().ToString("N"));

    public RecordingCatalogTests() => Directory.CreateDirectory(dir);
    public void Dispose() => Directory.Delete(dir, true);

    private string Touch(string name, long size = 10)
    {
        string p = Path.Combine(dir, name);
        using var fs = File.Create(p);
        fs.SetLength(size);
        return p;
    }

    private static IReadOnlySet<string> None => new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    [Fact]
    public void ToDownloadName_FormatsDateTime() =>
        Assert.Equal("会議_2026-12-20_1530.mp3", RecordingCatalog.ToDownloadName("会議_20261220_153012.mp3"));

    [Fact]
    public void ToDownloadName_LeavesUnknownFormat() =>
        Assert.Equal("memo.mp3", RecordingCatalog.ToDownloadName("memo.mp3"));

    [Fact]
    public void ListSendable_OnlyMixMp3_NewestFirst()
    {
        Touch("会議_20261220_100000.mp3");
        Touch("会議_20261221_090000.mp3");
        Touch("会議_20261221_090000_相手.mp3");
        Touch("会議_20261221_090000_自分.mp3");
        Touch("会議_20261222_080000.wav");

        var list = RecordingCatalog.ListSendable(dir, None);

        Assert.Equal(2, list.Count);
        Assert.Equal("会議_2026-12-21_0900.mp3", list[0].DownloadName);
        Assert.Equal("会議_2026-12-20_1000.mp3", list[1].DownloadName);
        Assert.Equal(new DateTime(2026, 12, 21, 9, 0, 0), list[0].RecordedAt);
        Assert.Equal("20261221090000", list[0].Id);
    }

    [Fact]
    public void ListSendable_SkipsExcludedPaths()
    {
        string a = Touch("会議_20261220_100000.mp3");
        Touch("会議_20261221_090000.mp3");
        var excluded = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { a.ToUpperInvariant() };

        var list = RecordingCatalog.ListSendable(dir, excluded);

        Assert.Single(list);
        Assert.Equal("会議_2026-12-21_0900.mp3", list[0].DownloadName);
    }

    [Fact]
    public void ListSendable_FlagsOver200MB()
    {
        Touch("会議_20261220_100000.mp3", 200_000_001);
        Touch("会議_20261221_090000.mp3", 200_000_000);

        var list = RecordingCatalog.ListSendable(dir, None);

        Assert.False(list[0].ExceedsNotebookLmLimit); // 20261221（ちょうど 200MB）
        Assert.True(list[1].ExceedsNotebookLmLimit);  // 20261220（200MB 超）
        Assert.Equal(200_000_001, list[1].Size);
    }

    [Fact]
    public void ListWavWithoutMp3_CountsOnlyMixWithoutMp3()
    {
        Touch("会議_20261220_100000.wav");
        Touch("会議_20261220_100000.mp3");
        string b = Touch("会議_20261221_090000.wav");
        Touch("会議_20261221_090000_相手.wav");

        var list = RecordingCatalog.ListWavWithoutMp3(dir, None);

        Assert.Equal(new[] { b }, list);
    }

    [Fact]
    public void ListWavWithoutMp3_SkipsExcludedPaths()
    {
        string b = Touch("会議_20261221_090000.wav");
        var excluded = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { b };

        Assert.Empty(RecordingCatalog.ListWavWithoutMp3(dir, excluded));
    }

    [Fact]
    public void MissingFolder_ReturnsEmpty()
    {
        string missing = Path.Combine(dir, "nope");
        Assert.Empty(RecordingCatalog.ListSendable(missing, None));
        Assert.Empty(RecordingCatalog.ListWavWithoutMp3(missing, None));
    }
}
