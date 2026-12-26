namespace MeowChan.DesktopTests;

// 1.2.2 package F1 (video speed): contracts of the speed keys in the reader, the stages and the player.
public sealed class VideoSpeedF1Tests
{
    private static string RepositoryRoot()
    {
        string? directory = AppContext.BaseDirectory;
        while (directory != null && !File.Exists(Path.Combine(directory, "MeowChan.sln"))) directory = Path.GetDirectoryName(directory);
        return directory ?? throw new DirectoryNotFoundException("The repository root was not found.");
    }

    private static string Source(string relative) => File.ReadAllText(Path.Combine(RepositoryRoot(), relative));

    private static string Between(string text, string start, string end)
    {
        int from = text.IndexOf(start, StringComparison.Ordinal);
        Assert.True(from >= 0, start);
        int to = text.IndexOf(end, from, StringComparison.Ordinal);
        Assert.True(to > from, end);
        return text[from..to];
    }

    [Fact]
    public void V1_TheReaderTakesAVideoKeyOnlyForAVideoThatCanActOnIt()
    {
        string route = Between(Source("Desktop/Views/Archive/ArchivePage.InlineVideo.cs"), "private bool TryRouteReaderVideoKey", "// The sidebar's own focus");
        // The same target the activation resolves (CanOfferInPost / the sidebar), with a live player; otherwise the key is left alone and no message follows.
        Assert.Contains("ReaderVideoTarget(snapshot, choice) is not { IsLive: true }) return false", route);
        Assert.DoesNotContain("snapshot.Views[choice.Index] == null", route);
        string reader = Source("Desktop/Views/Archive/ArchivePage.Reader.cs");
        string activation = Between(reader, "if (ReaderVideoTarget(snapshot, choice)", "await slot.ExecuteAsync(videoAction)");
        Assert.Contains("handedOff = true; return;", activation);
    }
}
