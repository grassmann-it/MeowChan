using System.Security.Cryptography;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;
using MeowChan.Gallery;
using MeowChan.Interfaces;
using MeowChan.Storage;
using MeowChan.Tags;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class TaggingModelSuggestionsTests
{
    [Fact]
    public async Task TheDesktopHostReadsStoredProposalsUsingTheQueueContentAndTheDefaultThreshold()
    {
        using TempDirectory directory = new();
        await using DesktopSessionHost host = new(directory.Path, Array.Empty<IImageBoard>());
        await host.StartAsync();
        TagSuggestionStore store = new(host.ProfileLeaseForTests);
        TagSuggestionProvenance origin = new("test-adapter", "test-tagger", "1.2", "test-model", "r3");
        string hash = new('a', 64);
        TagSuggestionAvailability availability = await host.LoadTagSuggestionAvailabilityAsync(CancellationToken.None);
        Assert.False(availability.Contains(hash, 100, 35));
        Assert.False(File.Exists(store.FilePath));
        store.CommitRuns([new(hash, 100, origin, TagSuggestionStore.TaggedOutcome,
            [new("strong", "General", 0.9), new("weak", "General", 0.2)])]);
        Assert.True(availability.Contains(hash, 100, 90));
        Assert.False(availability.Contains(hash, 100, 95));
        Assert.False(availability.Contains(hash, 101, 35));
        Assert.False(availability.Contains(new string('b', 64), 100, 35));
        byte[] saved = File.ReadAllBytes(store.FilePath);

        var review = await host.LoadTagSuggestionsAsync(hash, 100, CancellationToken.None);

        Assert.Equal(availability.Revision, review.Revision);
        Assert.Equal("strong", Assert.Single(review.Rows).Name);
        Assert.Empty((await host.LoadTagSuggestionsAsync(hash, 101, CancellationToken.None)).Rows);
        Assert.Equal(saved, File.ReadAllBytes(store.FilePath));
        Assert.False(File.Exists(Path.Combine(directory.Path, PrivateTagStore.FileName)));

        var snapshot = store.Load();
        store.Decide([review.Rows[0].Id], TagSuggestionState.Rejected, snapshot.Revision);
        Assert.True(availability.Contains(hash, 100, 95)); // Decided history remains visible above the current threshold.
        Assert.Same(availability, await host.LoadTagSuggestionAvailabilityAsync(CancellationToken.None));
    }

    [Fact]
    public async Task ModelBatchRechecksTheBoundaryAfterLocalVerificationAndUndoReopensTheBatch()
    {
        using TempDirectory directory = new();
        await using DesktopSessionHost host = new(directory.Path, Array.Empty<IImageBoard>());
        await host.StartAsync();
        string hash = new('a', 64);
        var entry = new MediaLibraryEntry(new ResourceId("source", "board", "42"), "42", 1, DateTimeOffset.UnixEpoch, null,
            null, null, null, null, null, directory.Path, new string('b', 64), hash, 100, "media", "original", "file.png",
            SavedMediaKind.Image, MediaLibraryPresence.Present, true, false, LocalSlot: "file.png");
        var subject = Assert.IsType<MediaTagSubject.Local>(MediaTagSubjects.Of(entry));
        var suggestions = new TagSuggestionStore(host.ProfileLeaseForTests);
        var origin = new TagSuggestionProvenance("test-adapter", "test-tagger", "1", "test-model", "r1");
        var pending = suggestions.CommitRuns([new(hash, 100, origin, TagSuggestionStore.TaggedOutcome,
            [new("author", "Artist", .9), new("series", "Copyright", .8)])]);
        byte[] journal = File.ReadAllBytes(suggestions.FilePath);
        bool allowed = true;
        bool Current() => allowed;
        host.LocalMediaChecksForTests = (observations, _) =>
        {
            Assert.Single(observations); // One verification for both selected names.
            allowed = false;
            return Task.FromResult<IReadOnlyList<LocalMediaCheck>>([LocalMediaCheck.Verified]);
        };
        var token = CancellationToken.None;
        var preview = await host.PreviewTagPromotionAsync(pending.PendingFor(subject, 100, .35), 0, Current, token);

        var refusal = await Assert.ThrowsAsync<PrivateTagStoreException>(() => host.AcceptTagPromotionAsync(preview, entry, Current, token));
        Assert.Equal(PrivateTagStoreError.TargetUnavailable, refusal.Error);
        Assert.Equal(journal, File.ReadAllBytes(suggestions.FilePath));
        Assert.False(File.Exists(Path.Combine(directory.Path, PrivateTagStore.FileName)));

        allowed = true;
        host.LocalMediaChecksForTests = (_, _) => Task.FromResult<IReadOnlyList<LocalMediaCheck>>([LocalMediaCheck.Verified]);
        var accepted = await host.AcceptTagPromotionAsync(preview, entry, Current, token);
        var reopened = await host.LoadTagSuggestionsAsync(hash, 100, token, subject);
        Assert.Equal(accepted.Operation.OperationId, reopened.Undo);
        Assert.Equal(2, host.GetPublishedPrivateTagSnapshot().Snapshot!.TagsOf(subject).Count);
        await host.UndoTagReviewAsync(reopened.Undo!.Value, reopened.Revision, Current, token);
        Assert.Empty(host.GetPublishedPrivateTagSnapshot().Snapshot!.TagsOf(subject));
        Assert.All(suggestions.Load().Suggestions, row => Assert.Equal(TagSuggestionState.Pending, row.State));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ModelBatchDoesNotOpenTheBooruOriginalAfterRevocationOrRelink(bool relink)
    {
        using TempDirectory profile = new();
        string downloads = Path.Combine(profile.Path, "downloads");
        new Config { DownloadPath = downloads, SaveUrlsOnExit = false }.SaveConfig(profile.Path);
        await using DesktopSessionHost host = new(profile.Path, Array.Empty<IImageBoard>());
        await host.StartAsync();
        using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(15));
        CancellationToken token = deadline.Token;
        var lease = host.ProfileLeaseForTests;
        BooruContentProfileStore content = new(lease);
        void SetCeiling(BooruPostClaimRating rating)
        {
            using var writer = lease.Admission.EnterOrdinaryWriter();
            host.LocalMediaContent.Publish(content.SaveAdmitted(new(rating, "", []), content.Load().Revision, writer));
        }

        SetCeiling(BooruPostClaimRating.Explicit);
        const string id = "741";
        const string name = "original.png";
        string directory = Path.Combine(downloads, id);
        byte[] bytes = [1, 2, 3];
        string hash = Convert.ToHexStringLower(SHA256.HashData(bytes));
        using MemoryStream original = new(bytes);
        MediaCommitResult saved = await new MediaStore().CommitLocalFileAsync(directory, name,
            BooruMediaIdentity.MediaIdentifier(id), name, original, hash, bytes.Length, token);
        BooruCatalogStore catalog = Assert.IsType<BooruCatalogStore>(host.LocalMediaCatalog);
        catalog.UpsertPost(new("danbooru", id, BooruPostClaimPresence.Rating, Rating: BooruPostClaimRating.Explicit,
            RawRating: "e"), DateTimeOffset.UtcNow);
        catalog.LinkLocalAsset("danbooru", id, saved.AssetId!, saved.Path);
        var (entries, _) = await BooruMediaProjection.EntriesAsync(host.ReadBooruCatalog()!, host.OpenMediaManifestAsync, token);
        MediaLibraryEntry entry = Assert.Single(entries);
        var subject = Assert.IsType<MediaTagSubject.Local>(MediaTagSubjects.Of(entry));
        TagSuggestionStore suggestions = new(lease);
        TagSuggestionProvenance origin = new("test-adapter", "test-tagger", "1", "test-model", "r1");
        var pending = suggestions.CommitRuns([new(hash, bytes.Length, origin, TagSuggestionStore.TaggedOutcome,
            [new("author", "Artist", .9), new("series", "Copyright", .8)])]);
        byte[] journal = File.ReadAllBytes(suggestions.FilePath);
        var preview = await host.PreviewTagPromotionAsync(pending.PendingFor(subject, bytes.Length, .35), 0, () => true, token);

        TaskCompletionSource waiting = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        host.OpenLocalTagManifestForTests = async (path, ct) =>
        {
            Assert.Equal(directory, path);
            waiting.TrySetResult();
            await release.Task.WaitAsync(ct);
            return await host.OpenMediaManifestAsync(path, ct);
        };
        int opens = 0;
        host.LocalTagOriginalOpenedForTests = _ => Interlocked.Increment(ref opens);
        Task<TagReviewResult> write = host.AcceptTagPromotionAsync(preview, entry, () => true, token);
        try
        {
            await waiting.Task.WaitAsync(token);
            if (relink) catalog.LinkLocalAsset("danbooru", id, new string('b', 64), saved.Path);
            else SetCeiling(BooruPostClaimRating.General);
        }
        finally { release.TrySetResult(); }

        var refusal = await Assert.ThrowsAsync<PrivateTagStoreException>(() => write);
        Assert.Equal(PrivateTagStoreError.TargetUnavailable, refusal.Error);
        Assert.Equal(0, Volatile.Read(ref opens));
        Assert.Equal(journal, File.ReadAllBytes(suggestions.FilePath));
        Assert.False(File.Exists(Path.Combine(profile.Path, PrivateTagStore.FileName)));

        if (relink) catalog.LinkLocalAsset("danbooru", id, saved.AssetId!, saved.Path);
        else SetCeiling(BooruPostClaimRating.Explicit);
        await host.AcceptTagPromotionAsync(preview, entry, () => true, token);
        Assert.Equal(1, Volatile.Read(ref opens));
        Assert.Equal(2, host.GetPublishedPrivateTagSnapshot().Snapshot!.TagsOf(subject).Count);
    }

    [Fact]
    public void TheDialogShowsTheRawTagItsScoreItsOriginAndItsReviewState()
        => BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            TagSuggestionProvenance origin = new("test-adapter", "test-tagger", "1.2", "test-model", "r3");
            StoredTagSuggestion row = new(1, new string('a', 64), 100, "long_hair", "Character", 0.876,
                origin, TagSuggestionState.Rejected, DateTimeOffset.UnixEpoch);
            Assert.Null(TaggingPage.CreateSuggestionsDialog("empty.png", []));
            Window dialog = Assert.IsAssignableFrom<Window>(TaggingPage.CreateSuggestionsDialog("selected.png", [row]));
            try
            {
                dialog.Show();
                Dispatcher.UIThread.RunJobs();
                dialog.UpdateLayout();
                Assert.Equal("Model suggestions", dialog.Title);
                string?[] texts = dialog.GetVisualDescendants().OfType<TextBlock>().Select(text => text.Text).ToArray();
                Assert.Contains("selected.png", texts);
                Assert.Contains("long_hair", texts);
                Assert.Contains(string.Join(" · ", Texts.T("booru.tagCategory.Character"), 0.876.ToString("P1", Texts.Culture), "Rejected"), texts);
                Assert.Contains("Model test-model, revision r3 · test-adapter 1.2 / test-tagger", texts);
                ListBox list = Assert.Single(dialog.GetVisualDescendants().OfType<ListBox>(),
                    control => control.Name == "TaggingModelSuggestions");
                ListBoxItem item = Assert.IsType<ListBoxItem>(list.ContainerFromIndex(0));
                Assert.StartsWith("long_hair" + Environment.NewLine, Avalonia.Automation.AutomationProperties.GetName(item));
            }
            finally { dialog.Close(); }
        });
}
