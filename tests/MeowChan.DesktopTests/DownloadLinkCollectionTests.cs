using MeowChan.Desktop;

namespace MeowChan.DesktopTests;

public sealed class DownloadLinkCollectionTests
{
    private const string Thread = "https://boards.4chan.org/g/thread/123";
    private const string Alias = "https://boards.4channel.org/g/thread/123#p124";
    private const string Board = "https://boards.4chan.org/g/";
    private const string Booru = "https://danbooru.donmai.us/posts?tags=cat rating:g";

    [Fact]
    public async Task OriginalLinesAndCanonicalDuplicatesSurviveSeparateInputs()
    {
        DownloadLinkCollection collection = new();
        var lookedUp = new List<string>();
        Task<DownloadLinkResolution?[]> Classify(IReadOnlyList<string> entries, CancellationToken token)
        {
            lookedUp.AddRange(entries);
            return Task.FromResult(entries.Select(entry => entry switch
            {
                Thread or Alias => new DownloadLinkResolution(DownloadLinkState.Ready, new(Thread, "4chan", "g", "A locally saved title")),
                Board => new DownloadLinkResolution(DownloadLinkState.Ready, new(Board, "4chan", "g")),
                Booru => new DownloadLinkResolution(DownloadLinkState.Ready, new(Booru, "Danbooru")),
                _ => null
            }).ToArray());
        }

        await collection.CollectAsync(Thread + "\r\n\r\nnot a URL\r\nhttps://user@example.com/\r\nhttps://example.com/",
            DownloadLinkOrigin.Editor, Classify, default);
        await collection.CollectAsync(Alias + "," + Board + "\n" + Booru,
            DownloadLinkOrigin.Clipboard, Classify, default);
        await collection.CollectAsync(Board, DownloadLinkOrigin.Drop, Classify, default);

        Assert.Equal(new[] { Thread, "https://example.com/", Alias, Board, Booru, Board }, lookedUp);
        Assert.Equal(new[] { 1, 3, 4, 5, 1, 1, 2, 1 }, collection.Rows.Select(row => row.Line));
        Assert.Equal(new[] { DownloadLinkState.Ready, DownloadLinkState.Invalid, DownloadLinkState.Invalid,
            DownloadLinkState.Unsupported, DownloadLinkState.Duplicate, DownloadLinkState.Ready,
            DownloadLinkState.Ready, DownloadLinkState.Duplicate }, collection.Rows.Select(row => row.State));
        Assert.Equal(DownloadLinkOrigin.Clipboard, collection.Rows[4].Origin);
        Assert.Equal(1, collection.Rows[4].FirstOccurrence);
        Assert.Equal(6, collection.Rows[7].FirstOccurrence);
        Assert.Equal("A locally saved title", collection.Rows[4].Target?.Title);
        Assert.Equal(new[] { Thread, Board, Booru }, collection.SelectedEntries());

        collection.Rows[0].Selected = false;
        collection.Rows[4].Selected = true; // An invalid UI state must not admit the duplicate.
        string[] confirmed = collection.SelectedEntries();
        collection.Rows[5].Selected = false;
        Assert.Equal(new[] { Board, Booru }, confirmed);
        Assert.Equal(new[] { Booru }, collection.SelectedEntries());
    }

    [Fact]
    public async Task DisabledAliasesAndOwnedThreadsStayVisibleWithoutEnteringTheSelection()
    {
        const string disabled = "https://disabled.example/b/thread/9";
        const string disabledAlias = "http://disabled.example/b/thread/9#p10";
        const string invalidPath = "https://boards.4chan.org/g/no-such-route";
        DownloadLinkCollection collection = new();
        await collection.CollectAsync(string.Join("\n", disabled, disabledAlias, Thread, Board, invalidPath, Booru), DownloadLinkOrigin.Editor,
            (_, _) => Task.FromResult<DownloadLinkResolution?[]>(
            [
                new(DownloadLinkState.SourceDisabled, new(disabled, "Disabled", "b")),
                new(DownloadLinkState.SourceDisabled, new(disabled, "Disabled", "b")),
                new(DownloadLinkState.ArchiveOncePending, new(Thread, "4chan", "g")),
                new(DownloadLinkState.AlreadyWatching, new(Board, "4chan", "g")),
                new(DownloadLinkState.Invalid),
                new(DownloadLinkState.Ready, new(Booru, "Danbooru"))
            ]), default);

        Assert.Equal(new[] { DownloadLinkState.SourceDisabled, DownloadLinkState.Duplicate, DownloadLinkState.ArchiveOncePending,
            DownloadLinkState.AlreadyWatching, DownloadLinkState.Invalid, DownloadLinkState.Ready }, collection.Rows.Select(row => row.State));
        Assert.Equal(1, collection.Rows[1].FirstOccurrence);
        Assert.Equal(Booru, Assert.Single(collection.SelectedEntries()));
    }

    [Fact]
    public async Task CanceledReviewDoesNotReplaceOrExtendTheConfirmedMaterial()
    {
        DownloadLinkCollection collection = new();
        await collection.CollectAsync(Thread, DownloadLinkOrigin.Editor,
            (_, _) => Task.FromResult<DownloadLinkResolution?[]>([new(DownloadLinkState.Ready, new(Thread, "4chan", "g"))]), default);

        using CancellationTokenSource lifetime = new();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => collection.CollectAsync(Board, DownloadLinkOrigin.Drop,
            (_, _) =>
            {
                lifetime.Cancel();
                return Task.FromResult<DownloadLinkResolution?[]>([new(DownloadLinkState.Ready, new(Board, "4chan", "g"))]);
            }, lifetime.Token));

        Assert.Equal(Thread, Assert.Single(collection.Rows).Entry);
        Assert.Equal(Thread, Assert.Single(collection.SelectedEntries()));
    }
}
