using System.Runtime.CompilerServices;
using MeowChan.Desktop;

namespace MeowChan.DesktopTests;

/// <summary>In-post find highlight: range mapping (inert) and the source contracts of the painted body and the redesigned bar.</summary>
public sealed class ReaderFindHighlightTests
{
    private static IReadOnlyList<(int Start, int Length)> Identity(int offset, int length) => new[] { (offset, length) };

    [Fact]
    public void AllHitsOfTheActiveTextAreMappedAndTheActiveIndexIsReported()
    {
        ReaderFindHit[] hits =
        {
            new(0, 4, 3), new(1, 1, 2), new(1, 10, 2), new(1, 20, 2), new(2, 0, 1)
        };
        var (ranges, active) = ReaderFindHighlights.ForText(hits, 2, Identity);
        Assert.Equal(new[] { (1, 2), (10, 2), (20, 2) }, ranges);
        Assert.Equal(1, active);
    }

    [Fact]
    public void HitsOfOtherTextsAreNeverMixedIn()
    {
        ReaderFindHit[] hits = { new(0, 4, 3), new(1, 1, 2) };
        var (ranges, active) = ReaderFindHighlights.ForText(hits, 0, Identity);
        Assert.Equal(new[] { (4, 3) }, ranges);
        Assert.Equal(0, active);
    }

    [Fact]
    public void AHitThatCannotBeDisplayedYieldsNoActiveRangeButKeepsTheOthers()
    {
        ReaderFindHit[] hits = { new(0, 1, 2), new(0, 100, 2) };
        var (ranges, active) = ReaderFindHighlights.ForText(hits, 1,
            (offset, length) => offset < 50 ? new[] { (offset, length) } : Array.Empty<(int, int)>());
        Assert.Equal(new[] { (1, 2) }, ranges);
        Assert.Equal(-1, active);
    }

    [Fact]
    public void ASplitHitMapsToSeveralRangesAndFilterHitsPaintNothing()
    {
        ReaderFindHit[] hits = { new(0, 5, 4), new(1, 0, 0, ReaderFindHitKind.Filter) };
        var (ranges, active) = ReaderFindHighlights.ForText(hits, 0, (offset, length) => new[] { (offset, 2), (offset + 3, 2) });
        Assert.Equal(new[] { (5, 2), (8, 2) }, ranges);
        Assert.Equal(0, active);
        Assert.Empty(ReaderFindHighlights.ForText(hits, 1, Identity).Ranges);
        Assert.Equal(-1, ReaderFindHighlights.ForText(hits, 7, Identity).Active);
    }

    [Fact]
    public void ManyHitsAreCappedAroundTheActiveOne()
    {
        ReaderFindHit[] hits = Enumerable.Range(0, 1000).Select(i => new ReaderFindHit(0, i * 2, 1)).ToArray();
        var (ranges, active) = ReaderFindHighlights.ForText(hits, 900, Identity);
        Assert.True(ranges.Count <= ReaderFindHighlights.MaximumRanges);
        Assert.Equal((1800, 1), ranges[active]);
    }

    [Fact]
    public void TheBodyPaintsHighlightsWithThemeResourcesOnly()
    {
        string body = Source("Desktop/ReaderBodyTextBlock.cs");
        Assert.Contains("internal void SetFindHighlights(IReadOnlyList<(int Start, int Length)>? ranges, int activeIndex)", body);
        Assert.Contains("internal void ScrollToFindHit(int activeIndex)", body);
        Assert.Contains("TextLayout.HitTestTextRange", body);
        Assert.Contains("ThemeBrush(\"Reader.Selected\")", body);
        Assert.Contains("ThemeBrush(\"Reader.Link\")", body);
        Assert.Contains("ThemeBrush(\"Workspace.AccentSurface\")", body);
        Assert.Contains("ThemeBrush(\"Workspace.Accent\")", body);
        Assert.Contains("PushOpacity(0.25)", body);
        Assert.DoesNotContain("Color.Parse", body);
    }

    [Fact]
    public void TheDeveloperJargonIsGoneFromTheExcerpt()
    {
        var entry = Assert.Single(MeowChan.Desktop.Localization.ReaderFindCatalog.Entries, e => e.Key == "readerFind.location");
        Assert.DoesNotContain("UTF-16", entry.English);
        Assert.DoesNotContain("UTF-16", entry.German);
        Assert.Equal("Post #{0} · {1} · Hit {2} of {3}", entry.English);
        Assert.Equal("Post #{0} · {1} · Treffer {2} von {3}", entry.German);
    }

    [Fact]
    public void TheBarUsesTheWidthAndHasNoHardCodedSearchFieldWidth()
    {
        string xaml = Source("Desktop/Views/Archive/ArchivePage.axaml");
        int start = xaml.IndexOf("x:Name=\"ReaderFindSurface\"", StringComparison.Ordinal);
        int end = xaml.IndexOf("x:Name=\"ReaderTagBar\"", start, StringComparison.Ordinal);
        string find = xaml[start..end];
        Assert.DoesNotContain("Width=\"240\"", find);
        Assert.Contains("<ColumnDefinition Width=\"*\" MinWidth=\"180\" />", find);
        Assert.Contains("x:Name=\"ReaderFindQuery\" AutomationProperties.AutomationId=\"ReaderFindQuery\" MinWidth=\"180\"", find);
        Assert.Contains("Padding=\"12,8\"", find);
        Assert.Contains("Workspace.Shape.Radius.Card", find);
        Assert.Contains("{DynamicResource Workspace.Card}", find);
        Assert.Contains("{DynamicResource Workspace.AccentSurface}", find);
        Assert.Contains("MinWidth=\"130\" MaxWidth=\"200\"", find);
        Assert.DoesNotContain("ReaderFindShowHit", xaml);
        foreach (string name in new[] { "ReaderFindHistoryButton", "ReaderFindMatchCase", "ReaderFindWholeWord", "ReaderFindRegex",
                     "ReaderFindFilterMedia", "ReaderFindFilterReplies", "ReaderFindFilterOwnTags", "ReaderFindAuthor",
                     "ReaderFindFilterReset", "ReaderFindListToggle", "ReaderFindClose", "ReaderFindResults" })
            Assert.Contains("x:Name=\"" + name + "\"", find);
        Assert.Matches("(?s)<StackPanel x:Name=\"ReaderFindBar\"", find);
        Assert.DoesNotMatch("#[0-9A-Fa-f]{6}", find);
    }

    [Fact]
    public void EveryNewControlIsNamedAndTheDebounceUsesNoTaskRunPerKeystroke()
    {
        string bar = Source("Desktop/Views/Archive/ArchivePage.ThreadFindBar.cs");
        Assert.Contains("AutomationProperties.SetName(toggle", bar);
        Assert.Contains("PopupToggle.BindFlyout(ReaderFindHistoryButton", bar);
        Assert.Contains("await Task.Delay(ThreadFindDebounce, debounce.Token)", bar);
        Assert.Contains("using CancellationTokenSource debounce = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);", bar);
        Assert.Contains("ReaderFindHistoryButton.Focusable = true;", bar);
        Assert.DoesNotContain("Task.Run", bar);
        Assert.DoesNotContain("async void", bar);
        Assert.DoesNotContain("_ = ", bar);
        string find = Source("Desktop/Views/Archive/ArchivePage.ThreadFind.cs");
        Assert.Contains("internal TimeSpan ThreadFindDebounce { get; set; } = TimeSpan.FromMilliseconds(140);", find);
        Assert.Contains("internal Func<ArchivedThreadView, string, CancellationToken, ReaderThreadFindIndex>? ThreadFindIndexFactory", find);
        Assert.Contains("internal Task ThreadFindTask", find);
    }

    private static string Source(string relative, [CallerFilePath] string path = "") =>
        File.ReadAllText(Path.GetFullPath(Path.Combine(Path.GetDirectoryName(path)!, "../..", relative)));
}
