using MeowChan.Boards.Base;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;
using MeowChan.Interfaces;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class ThreadEndgameStatusTests : IDisposable
{
    private readonly string _language = Texts.Language;

    public ThreadEndgameStatusTests() => Texts.Initialize();

    [Theory]
    [InlineData("en", "Endgame", "Last catalog page")]
    [InlineData("de", "Endspurt", "Letzte Katalogseite")]
    public void LiveRowAndInspectorShowTimeAndPositionAndRespectPause(string language, string label, string description)
    {
        Texts.SetLanguage(language);
        DateTimeOffset seen = DateTimeOffset.FromUnixTimeSeconds(1700000000);
        string time = seen.ToLocalTime().ToString("t", Texts.Culture);
        var snapshot = new ThreadSnapshot(new ResourceId("4chan", "g", "123"), "https://boards.4chan.org/g/thread/123",
            "Topic", "", ThreadActivity.Downloading, ThreadSourceState.Active, null, 2, 1,
            new Dictionary<string, FailureInfo>(), null, default);
        var entry = new DesktopThreadEntry(1, snapshot, "4chan", "Technology");
        using var row = new ThreadRow(entry);
        Assert.DoesNotContain(label, row.Status);
        row.UpdateSnapshot(entry with { Snapshot = snapshot with { Endgame = new ThreadEndgame(10, seen) } });
        Assert.Contains(label, row.Status);
        Assert.Contains(time, row.CompactStatus);
        Assert.Contains(description, row.StatusDetails);
        Assert.Contains("10/10", row.ContextDetails);
        row.SetPaused(true);
        Assert.DoesNotContain(label, row.Status);
        Assert.DoesNotContain(description, row.CompactDetails);
        row.SetPaused(false);
        Assert.Contains(label, row.Status);
        row.UpdateSnapshot(entry);
        Assert.DoesNotContain(label, row.Status);
    }

    public void Dispose()
    {
        Texts.Initialize();
        Texts.SetLanguage(_language);
    }
}
