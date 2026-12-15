using System.Text.Json;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Gallery;
using MeowChan.Booru;
using MeowChan.Desktop.Booru;
using MeowChan.PluginHost.Sources.Booru;
using MeowChan.PluginSdk;
using MeowChan.Storage;
using MeowChan.Tests.Shared;

namespace MeowChan.DesktopTests;

public sealed partial class BooruOriginalWithdrawalTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task NewlyReportedBlockedTagPreventsTransferAndPublicationAcrossRestart(bool inFlight, bool restartWhilePaused)
    {
        using TempDirectory root = new();
        using Cdn cdn = new() { Hold = inFlight };
        BooruPostKey key = new("e621", "second-instance", "42");
        BooruWorkspaceContent content = GeneralOnly("blocked_tag");
        await using (Session first = new(root.Path))
        {
            using Source target = new(first, key, cdn, content);
            using BooruSearchModel search = target.Workbench();
            BooruPost original = GeneralPost(target);
            target.Answer = original;
            if (!inFlight) await first.Queue.SetPausedAsync(true);
            Assert.Equal(AdmissionStatus.Added, (await target.AddAsync()).Status);
            BooruPostView older = BooruPostView.From(original, key.InstanceId);
            BooruPostRecord accepted = first.Catalog.TryGetPost(key)!;
            try
            {
                if (inFlight) await cdn.Entered.Task.WaitAsync(Deadline);
                target.Answer = original with { Tags = [new("blocked_tag", BooruTagCategory.General)] };
                await BooruTestSupport.SearchAsync(search, "cat").WaitAsync(Deadline);
                Assert.Empty(search.View.Rows);
                Assert.Single(search.View.HiddenPosts);

                // A later partial response omits Tags, while the rating is still General.
                target.Answer = new(original.Id, BooruFieldPresence.Rating, Rating: original.Rating, RawRating: original.RawRating);
                await BooruTestSupport.SearchAsync(search, "cat").WaitAsync(Deadline);
                Assert.Equal(BooruSearchStatus.Results, search.View.Status);
                BooruPostRecord updated = first.Catalog.TryGetPost(key)!;
                Assert.Equal(BooruPostClaimRating.General, updated.Post.Rating);
                Assert.Equal("blocked_tag", Assert.Single(updated.Post.Tags).Name);
                Assert.Equal((accepted.OriginalOutputRoot, accepted.OriginalOutputVolume, accepted.OriginalIntent),
                    (updated.OriginalOutputRoot, updated.OriginalOutputVolume, updated.OriginalIntent));
                Assert.Equal(BooruCodes.ContentBlocked, (await target.Port.LoadOriginalAsync(older, BooruLoadOrigin.Search,
                    default).WaitAsync(Deadline)).Code);
            }
            finally { cdn.Release.TrySetResult(); }
            if (!restartWhilePaused)
            {
                if (!inFlight) await first.Queue.SetPausedAsync(false);
                await first.Queue.WaitForIdleAsync().WaitAsync(Deadline);
                Assert.Equal(BooruOriginalDownloadState.ContentBlocked, target.Originals.Snapshot()["42"].State);
            }
            else Assert.Empty(cdn.Requests);
            AssertNoPublication(first, key);
        }

        await using Session reopened = new(root.Path);
        using Source restarted = new(reopened, key, cdn, content);
        Assert.Equal("blocked_tag", Assert.Single(reopened.Catalog.TryGetPost(key)!.Post.Tags).Name);
        BooruOriginalAdmission recovered = Assert.Single(await restarted.Originals.RecoverPendingAsync().WaitAsync(Deadline));
        Assert.Equal(BooruOriginalAdmissionStatus.ContentBlocked, recovered.Status);
        AssertNoPublication(reopened, key);
        Assert.Equal(inFlight ? 1 : 0, cdn.Requests.Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CombinedTagAndScoreObservationBlocksAPausedOriginal(bool restart)
    {
        using TempDirectory root = new();
        using Cdn cdn = new();
        BooruPostKey key = BooruPostKey.FromLegacy("e621", "42");
        BooruWorkspaceContent content = GeneralOnly("cat score:<5");
        await using (Session first = new(root.Path))
        {
            using Source target = new(first, key, cdn, content);
            using BooruSearchModel search = target.Workbench();
            BooruPost general = GeneralPost(target);
            target.Answer = general with { Fields = general.Fields | BooruFieldPresence.Score,
                Tags = [new("dog", BooruTagCategory.General)], Score = 10 };
            await first.Queue.SetPausedAsync(true);
            Assert.Equal(AdmissionStatus.Added, (await target.AddAsync()).Status);
            target.Answer = target.Answer with { Tags = general.Tags, Score = 3 };
            await BooruTestSupport.SearchAsync(search, "cat").WaitAsync(Deadline);
            Assert.Empty(search.View.Rows);
            Assert.Equal(3, first.Catalog.TryGetPost(key)!.Post.Score);
            if (!restart)
            {
                await first.Queue.SetPausedAsync(false);
                await first.Queue.WaitForIdleAsync().WaitAsync(Deadline);
                Assert.Equal(BooruOriginalDownloadState.ContentBlocked, target.Originals.Snapshot()["42"].State);
            }
            AssertNoPublication(first, key);
        }
        await using Session reopened = new(root.Path);
        using Source restarted = new(reopened, key, cdn, content);
        Assert.Equal(BooruOriginalAdmissionStatus.ContentBlocked,
            Assert.Single(await restarted.Originals.RecoverPendingAsync().WaitAsync(Deadline)).Status);
        AssertNoPublication(reopened, key);
        Assert.Empty(cdn.Requests);
    }

    [Fact]
    public async Task NewExplicitRatingBlocksTheOlderSearchTabBeforeFirstOriginalRequest()
    {
        using TempDirectory root = new();
        using Cdn cdn = new();
        await using Session session = new(root.Path);
        using Source target = new(session, BooruPostKey.FromLegacy("e621", "42"), cdn, GeneralOnly());
        using BooruSearchModel search = target.Workbench();
        BooruSearchTabs tabs = new(search);
        BooruPost general = GeneralPost(target);
        target.Answer = general with
        {
            Media = [.. general.Media!, new(BooruMediaRole.Preview, new("https://static1.e621.net/42-preview.jpg"), ".jpg")]
        };
        await BooruTestSupport.SearchAsync(search, "cat").WaitAsync(Deadline);
        await BooruTestSupport.WaitAsync(() => search.View.Rows is [{ CanLoad: true, Preview: BooruPreviewState.Ready }],
            "the General result to become loadable with a preview");
        BooruPostView older = Assert.Single(search.View.Rows).Post;
        Assert.Null(session.Catalog.TryGetPost(target.Key));

        Assert.True(tabs.Add(copyCurrent: false) > 0);
        target.Answer = target.Answer with { Rating = BooruRating.Explicit, RawRating = "e" };
        await BooruTestSupport.SearchAsync(search, "cat").WaitAsync(Deadline);
        Assert.Empty(search.View.Rows);
        Assert.Single(search.View.HiddenPosts);

        Assert.True(tabs.Select(BooruSearchTabs.PrimaryId));
        Assert.Empty(search.View.Rows);
        Assert.Equal(older.Post.Id, Assert.Single(search.View.HiddenPosts));
        Assert.False(search.IsMediaAllowed(older));
        Assert.Equal(BooruCodes.ContentBlocked, (await target.Port.LoadOriginalAsync(older, BooruLoadOrigin.Search,
            default).WaitAsync(Deadline)).Code);
        Assert.Empty(session.Catalog.TryGetPost(target.Key)!.Findings);
        Assert.Empty(cdn.Requests);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SavedTabUsesLatestContentBeforeRenderingAndAfterProfileSwitch(bool catalogChangedAfterSave)
    {
        using TempDirectory root = new();
        using Cdn cdn = new();
        BooruPostKey key = BooruPostKey.FromLegacy("e621", "42");
        BooruContentSettings wide = new(BooruPostClaimRating.Explicit, "", []);
        BooruContentProfileSnapshot initial = new(BooruContentProfileState.Ready, wide, new(1, wide));
        await using (Session first = new(root.Path))
        {
            using Source target = new(first, key, cdn, new(initial));
            using BooruSearchModel search = target.Workbench();
            BooruSearchTabs tabs = new(search);
            BooruPost general = GeneralPost(target);
            target.Answer = general with { Media = [.. general.Media!,
                new(BooruMediaRole.Preview, new("https://static1.e621.net/42-preview.jpg"), ".jpg")] };
            await BooruTestSupport.SearchAsync(search, "cat").WaitAsync(Deadline);
            await BooruTestSupport.WaitAsync(() => search.View.Rows is [{ Preview: BooruPreviewState.Ready }], "saved preview");
            if (catalogChangedAfterSave)
            {
                first.Tabs.Write(tabs.CaptureTargets());
                // The old tab is the only durable copy. Simulate a later session receiving a stricter
                // answer and stopping before its tabs are saved again.
                using Source later = new(first, key, cdn, new(initial));
                using BooruSearchModel fresh = later.Workbench();
                later.Answer = general with { Rating = BooruRating.Explicit, RawRating = "e" };
                await BooruTestSupport.SearchAsync(fresh, "cat").WaitAsync(Deadline);
                Assert.Equal(BooruPostClaimRating.Explicit, first.Catalog.TryGetPost(key)!.Post.Rating);
            }
            else
            {
                int newer = tabs.Add(copyCurrent: false);
                target.Answer = target.Answer with { Rating = BooruRating.Explicit, RawRating = "e" };
                await BooruTestSupport.SearchAsync(search, "cat").WaitAsync(Deadline);
                Assert.True(tabs.Close(newer));
                Assert.True(await first.Tabs.Save(tabs.CaptureTargets()));
                Assert.Empty(first.Catalog.TryGetPost(key)!.Findings);
            }
        }

        await using Session reopened = new(root.Path);
        BooruWorkspaceContent content = new(initial);
        using Source restarted = new(reopened, key, cdn, content);
        using BooruSearchModel restored = restarted.Workbench();
        BooruSearchTabs reopenedTabs = new(restored);
        var saved = Assert.IsType<BooruSearchTabState>(await reopened.Tabs.RestoreAsync());
        reopenedTabs.RestoreTargets(saved);
        BooruPostView effective = Assert.Single(restored.View.Rows).Post;
        Assert.Equal(BooruRating.Explicit, effective.Rating);
        Assert.NotEmpty(Assert.Single(restored.View.Rows).PreviewBytes!);
        content.Publish(GeneralOnly().Snapshot);
        Assert.Empty(restored.View.Rows);
        Assert.Equal(effective.Post.Id, Assert.Single(restored.View.HiddenPosts));
        Assert.Equal(BooruCodes.ContentBlocked, (await restarted.Port.LoadOriginalAsync(effective, BooruLoadOrigin.Search,
            default)).Code);
        Assert.Empty(cdn.Requests);
    }

    [Theory]
    [InlineData("blocked_tag")]
    [InlineData("score:<5")]
    [InlineData("catalog_tag")]
    [InlineData("-score:<15")]
    public async Task RestoredPreviewRetainsBothClaimsForLaterRuleChanges(string blacklist)
    {
        using TempDirectory root = new();
        using Cdn cdn = new();
        await using Session session = new(root.Path);
        BooruWorkspaceContent content = GeneralOnly();
        using Source target = new(session, BooruPostKey.FromLegacy("e621", "42"), cdn, content);
        using BooruSearchModel search = target.Workbench();
        BooruSearchTabs tabs = new(search);
        BooruPost cached = GeneralPost(target);
        cached = cached with { Fields = cached.Fields | BooruFieldPresence.Score, Score = 1,
            Tags = [new("blocked_tag", BooruTagCategory.General)] };
        session.Catalog.UpsertPost(BooruClaimMapper.Map(cached with
        {
            Score = 20, Tags = [new("catalog_tag", BooruTagCategory.General)]
        }, "e621", target.Key.InstanceId), DateTimeOffset.UnixEpoch);
        BooruSearchTabTarget saved = new("e621", target.Key.InstanceId, null, "cat", Rows: [new(cached, [1, 2, 3])]);

        tabs.RestoreTargets(new(0, [search.RevalidateSavedTarget(saved)]));
        Assert.NotEmpty(Assert.Single(search.View.Rows).PreviewBytes!);
        Assert.Equal(1, Assert.Single(tabs.CaptureTargets().Tabs[0]!.Rows!).Post.Score);

        BooruContentProfileSnapshot tightened = GeneralOnly(blacklist).Snapshot;
        Assert.Null(tightened.Filter.FirstInvalidRule);
        content.Publish(tightened);
        Assert.Empty(search.View.Rows);
        Assert.Equal(cached.Id, Assert.Single(search.View.HiddenPosts));
        Assert.Empty(cdn.Requests);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void EarlierTabMasksItsPictureInGridGalleryAndViewer(bool hide) => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory root = new();
        using Cdn cdn = new();
        await using Session session = new(root.Path);
        BooruContentSettings rules = new(BooruPostClaimRating.Explicit, "", [])
            { SensitivePreviewTreatment = hide ? BooruPreviewTreatment.Hide : BooruPreviewTreatment.Blur };
        BooruWorkspaceContent content = new(new(BooruContentProfileState.Ready, rules, new(1, rules)));
        using Source target = new(session, BooruPostKey.FromLegacy("e621", "42"), cdn, content);
        using BooruWorkbenchModel model = new(target.Services);
        await using BooruWorkbenchView view = new(model, ownsModel: false);
        Window window = new() { Content = view, Width = 1100, Height = 800 };
        window.Show();
        try
        {
            view.SetResultView(BooruResultView.Grid, save: false);
            BooruPost general = GeneralPost(target);
            target.Answer = general with { Media = [.. general.Media!,
                new(BooruMediaRole.Preview, new("https://static1.e621.net/42-preview.jpg"), ".jpg")] };
            await BooruTestSupport.SearchAsync(model.Search, "cat");
            await BooruTestSupport.WaitAsync(() => GridImage()?.Source is not null, "decoded General preview");
            var generalImage = GridImage()!;
            BooruPreviewPresentation generalPreview = PreviewOf(generalImage);
            Assert.True(generalPreview.IsPictureExposed);
            Assert.Null(PictureOf(generalPreview, generalImage).Effect);
            int first = view.SearchTabs.ActiveId!.Value;
            Assert.True(view.SearchTabs.Add(copyCurrent: false) > 0);
            Assert.Null(generalImage.Source);
            target.Answer = target.Answer with { Rating = BooruRating.Explicit, RawRating = "e" };
            await BooruTestSupport.SearchAsync(model.Search, "cat");
            Assert.True(view.SearchTabs.Select(first));
            Assert.Equal(BooruRating.Explicit, Assert.Single(model.Search.View.Rows).Post.Rating);
            await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Background);
            if (hide)
            {
                Assert.Null(GridImage()!.Source);
                Assert.Equal(0, view.DecodedBitmapCountForTests);
            }
            else await BooruTestSupport.WaitAsync(() => GridImage()?.Source is not null, "decoded earlier tab");
            var gridImage = GridImage()!;
            AssertMasked(PreviewOf(gridImage), gridImage);
            Assert.True(view.OpenGallery("42"));
            var inline = view.Gallery.GetVisualDescendants().OfType<Avalonia.Controls.Image>()
                .Single(image => image.Name == BooruGalleryPanel.ImageName);
            AssertMasked(view.Gallery.Presentation, inline);
            if (hide)
            {
                Assert.Null(inline.Source);
                Assert.False(view.Gallery.HasDecodedPictureForTests);
                Assert.False(view.OpenResultViewer("42"));
                Assert.Empty(window.OwnedWindows.OfType<BooruResultViewerWindow>());
                return;
            }
            Assert.True(view.OpenResultViewer("42"));
            var viewer = Assert.Single(window.OwnedWindows.OfType<BooruResultViewerWindow>());
            var presentation = Assert.Single(viewer.GetVisualDescendants().OfType<BooruPreviewPresentation>());
            AssertMasked(presentation, Assert.Single(presentation.GetVisualDescendants().OfType<Avalonia.Controls.Image>(),
                image => image.Name == "GalleryImage"));
        }
        finally { window.Close(); }

        Avalonia.Controls.Image? GridImage() => view.GetVisualDescendants().OfType<Avalonia.Controls.Image>()
            .SingleOrDefault(image => AutomationProperties.GetAutomationId(image) == "BooruPreview:42");

        static BooruPreviewPresentation PreviewOf(Avalonia.Controls.Image image) =>
            Assert.Single(image.GetVisualAncestors().OfType<BooruPreviewPresentation>());

        static Control PictureOf(BooruPreviewPresentation preview, Avalonia.Controls.Image image) =>
            Assert.Single(preview.Children, picture => picture.IsVisualAncestorOf(image));

        void AssertMasked(BooruPreviewPresentation preview, Avalonia.Controls.Image image)
        {
            Assert.Equal(hide ? BooruPreviewTreatment.Hide : BooruPreviewTreatment.Blur, preview.Treatment);
            Assert.False(preview.IsPictureExposed);
            Control picture = PictureOf(preview, image);
            if (hide)
            {
                Assert.Equal(0d, picture.Opacity);
                Assert.False(picture.IsEffectivelyVisible);
            }
            else
            {
                Assert.IsType<BlurEffect>(picture.Effect);
                Assert.True(picture.Opacity < 1);
            }
        }
    });

    [Fact]
    public void LiveHideReleasesPreviouslyDecodedGridInlineAndWindowPreviews() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory root = new();
        using Cdn cdn = new();
        await using Session session = new(root.Path);
        BooruContentSettings rules = new(BooruPostClaimRating.Explicit, "", [])
            { SensitivePreviewTreatment = BooruPreviewTreatment.Show };
        BooruContentSettings hidden = rules with { SensitivePreviewTreatment = BooruPreviewTreatment.Hide };
        BooruWorkspaceContent content = new(new(BooruContentProfileState.Ready, rules, new(1, rules)));
        using Source target = new(session, BooruPostKey.FromLegacy("e621", "42"), cdn, content);
        using BooruWorkbenchModel model = new(target.Services);
        await using BooruWorkbenchView view = new(model, ownsModel: false);
        Window window = new() { Content = view, Width = 1100, Height = 800 };
        window.Show();
        try
        {
            view.SetResultView(BooruResultView.Grid, save: false);
            BooruPost original = GeneralPost(target);
            target.Answer = original with { Rating = BooruRating.Explicit, RawRating = "e",
                Media = [.. original.Media!, new(BooruMediaRole.Preview, new("https://static1.e621.net/42-preview.jpg"), ".jpg")] };
            await BooruTestSupport.SearchAsync(model.Search, "cat");
            Avalonia.Controls.Image? grid = null;
            await BooruTestSupport.WaitAsync(() => (grid = view.GetVisualDescendants().OfType<Avalonia.Controls.Image>()
                .SingleOrDefault(image => AutomationProperties.GetAutomationId(image) == "BooruPreview:42"))?.Source != null,
                "decoded grid preview");

            content.Publish(new(BooruContentProfileState.Ready, hidden, new(2, hidden)));
            Assert.Null(grid!.Source);
            Assert.Equal(0d, Assert.IsType<Border>(grid.GetVisualParent()).Opacity);
            Assert.Equal(0, view.DecodedBitmapCountForTests);

            content.Publish(new(BooruContentProfileState.Ready, rules, new(3, rules)));
            Assert.True(view.OpenGallery("42"));
            await BooruTestSupport.WaitAsync(() => view.Gallery.HasDecodedPictureForTests, "decoded inline preview");
            Assert.True(view.OpenResultViewer("42"));
            var viewer = Assert.Single(window.OwnedWindows.OfType<BooruResultViewerWindow>());
            var picture = viewer.GetVisualDescendants().OfType<Avalonia.Controls.Image>().Single(image => image.Name == "GalleryImage");
            await BooruTestSupport.WaitAsync(() => picture.Source != null, "decoded window preview");

            content.Publish(new(BooruContentProfileState.Ready, hidden, new(4, hidden)));
            Assert.False(view.Gallery.HasDecodedPictureForTests);
            Assert.Null(picture.Source);
            Assert.True(viewer.IsVisible);
            await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Background);
            Assert.Null(picture.Source);
            Assert.False(view.Gallery.HasDecodedPictureForTests);
            Assert.Empty(cdn.Requests);
        }
        finally { window.Close(); }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NewExplicitRatingInvalidatesAnAlreadyLinkedLocalPreviewAndSurvivesRestart(bool interruptWrite)
    {
        using TempDirectory root = new();
        using Cdn cdn = new();
        BooruPostKey key = BooruPostKey.FromLegacy("e621", "42");
        BooruWorkspaceContent content = GeneralOnly();
        await using (Session first = new(root.Path))
        {
            using Source target = new(first, key, cdn, content);
            using BooruSearchModel search = target.Workbench();
            target.Answer = GeneralPost(target);
            Assert.Equal(AdmissionStatus.Added, (await target.AddAsync()).Status);
            await first.Queue.WaitForIdleAsync().WaitAsync(Deadline);
            BooruPostRecord linked = first.Catalog.TryGetPost(key)!;
            Assert.NotNull(linked.LocalAssetId);

            var oldPreview = new LocalBooruPreviewPolicy(content, first.Catalog.Read, first.Catalog);
            Assert.Equal(BooruPreviewTreatment.Show, oldPreview.For(key));
            int ratingChanges = 0;
            first.Catalog.LocalRatingChanged += () => Interlocked.Increment(ref ratingChanges);
            target.Answer = new(target.Answer.Id, BooruFieldPresence.Rating, Rating: BooruRating.Explicit, RawRating: "e");
            if (interruptWrite)
            {
                first.Catalog.BeforeAdmittedMutationForTests = _ => throw new IOException("Catalog replacement interrupted.");
                try
                {
                    await BooruTestSupport.SearchAsync(search, "42", BooruInputMode.Post).WaitAsync(Deadline);
                    Assert.Equal(BooruSearchStatus.Failed, search.View.Status);
                    Assert.Equal(BooruCodes.NotAdmitted, search.View.Code);
                    Assert.Equal(BooruPostClaimRating.General, first.Catalog.TryGetPost(key)!.Post.Rating);
                    Assert.Equal(BooruPreviewTreatment.Hide, oldPreview.For(key));
                    Assert.Equal(BooruPreviewTreatment.Hide,
                        new LocalBooruPreviewPolicy(content, first.Catalog.Read, first.Catalog).For(key));
                }
                finally { first.Catalog.BeforeAdmittedMutationForTests = null; }
            }
            await BooruTestSupport.SearchAsync(search, "42", BooruInputMode.Post).WaitAsync(Deadline);
            Assert.Empty(search.View.Rows);
            Assert.Single(search.View.HiddenPosts);
            Assert.Equal(interruptWrite ? 3 : 1, Volatile.Read(ref ratingChanges));
            Assert.Equal(BooruPreviewTreatment.Hide, oldPreview.For(key));
            var refreshed = new LocalBooruPreviewPolicy(content, first.Catalog.Read, first.Catalog);
            Assert.Equal(BooruPreviewTreatment.Hide, refreshed.For(key));
            BooruPostRecord updated = first.Catalog.TryGetPost(key)!;
            Assert.Equal(BooruPostClaimRating.Explicit, updated.Post.Rating);
            Assert.Equal((linked.LocalAssetId, linked.LocalPath, linked.OriginalIntent),
                (updated.LocalAssetId, updated.LocalPath, updated.OriginalIntent));
        }

        await using Session reopened = new(root.Path);
        var afterRestart = new LocalBooruPreviewPolicy(content, reopened.Catalog.Read, reopened.Catalog);
        Assert.Equal(BooruPreviewTreatment.Hide, afterRestart.For(key));
        Assert.Single(cdn.Requests);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public async Task FailedObservationFencesGalleryAndRecoveryWithoutRetryBeforeRestart(bool linked, bool firstFenceFails)
    {
        using TempDirectory root = new();
        using Cdn cdn = new();
        BooruWorkspaceContent content = GeneralOnly("blocked_tag");
        BooruPostKey key = BooruPostKey.FromLegacy("e621", "42");
        BooruPost initial;
        MediaLibraryEntry? entry = null;
        await using (Session first = new(root.Path))
        {
            using Source target = new(first, key, cdn, content);
            using BooruSearchModel search = target.Workbench();
            target.Answer = initial = GeneralPost(target);
            if (!linked) await first.Queue.SetPausedAsync(true);
            Assert.Equal(AdmissionStatus.Added, (await target.AddAsync()).Status);
            if (linked)
            {
                await first.Queue.WaitForIdleAsync().WaitAsync(Deadline);
                var catalog = first.Catalog.Read();
                entry = Assert.Single((await BooruMediaProjection.EntriesAsync(catalog, MediaAssetReader.OpenAsync)).Entries);
                Assert.NotNull(await BooruMediaGallery.ResolveAsync(entry, catalog, MediaAssetReader.OpenAsync));
            }
            string stage = Path.Combine(first.Catalog.ProfileLease.ProfileDirectory, BooruPendingContentStore.TemporaryFileName);
            if (firstFenceFails) Directory.CreateDirectory(stage);
            else first.Catalog.BeforeAdmittedMutationForTests = _ => throw new IOException("Observation interrupted");
            try
            {
                target.Answer = linked ? initial with { Rating = BooruRating.Explicit, RawRating = "e" }
                    : initial with { Tags = [new("blocked_tag", BooruTagCategory.General)] };
                await BooruTestSupport.SearchAsync(search, "cat").WaitAsync(Deadline);
                Assert.Equal(BooruSearchStatus.Failed, search.View.Status);
                if (entry is not null) await AssertGalleryBlocked(first, entry);
            }
            finally
            {
                first.Catalog.BeforeAdmittedMutationForTests = null;
                if (firstFenceFails) Directory.Delete(stage);
            }
        }

        await using Session reopened = new(root.Path);
        if (entry != null) await AssertGalleryBlocked(reopened, entry);
        using Source restarted = new(reopened, key, cdn, content);
        if (entry is not null)
        {
            await AssertGalleryBlocked(reopened, entry);
            if (firstFenceFails)
            {
                using var search = restarted.Workbench();
                restarted.Answer = initial with { Fields = initial.Fields | BooruFieldPresence.Score, Score = 2 };
                await BooruTestSupport.SearchAsync(search, "cat").WaitAsync(Deadline);
                Assert.False(reopened.Catalog.NeedsContentConfirmation(key));
                Assert.NotNull(await BooruMediaGallery.ResolveAsync(entry, reopened.Catalog.Read(), MediaAssetReader.OpenAsync));
            }
        }
        else
        {
            using BooruSearchModel search = restarted.Workbench();
            // A fresh rating alone cannot confirm the previously unsaved tags.
            restarted.Answer = new(initial.Id, BooruFieldPresence.Rating, Rating: initial.Rating, RawRating: initial.RawRating);
            await BooruTestSupport.SearchAsync(search, "cat").WaitAsync(Deadline);
            Assert.Empty(search.View.Rows);
            Assert.Equal(BooruOriginalAdmissionStatus.ContentBlocked,
                Assert.Single(await restarted.Originals.RecoverPendingAsync().WaitAsync(Deadline)).Status);
            AssertNoPublication(reopened, key);
            restarted.Answer = initial;
            await BooruTestSupport.SearchAsync(search, "cat").WaitAsync(Deadline);
            var recovered = Assert.Single(await restarted.Originals.RecoverPendingAsync().WaitAsync(Deadline));
            Assert.Equal(BooruOriginalDownloadState.Linked, (await recovered.Completion.WaitAsync(Deadline)).State);
        }
        Assert.Single(cdn.Requests);

        async Task AssertGalleryBlocked(Session session, MediaLibraryEntry saved)
        {
            var catalog = session.Catalog.Read();
            var boundary = new MediaContentBoundary(content.Snapshot.Filter, () => catalog);
            Assert.Empty(boundary.Apply([saved]).Entries);
            Assert.Null(await BooruMediaGallery.ResolveAsync(saved, catalog, MediaAssetReader.OpenAsync));
            Assert.Equal(BooruPreviewTreatment.Hide, new LocalBooruPreviewPolicy(content, session.Catalog.Read, session.Catalog).For(key));
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WithdrawalAndExplicitRatingAreAppliedTogetherToALinkedOriginal(bool failWrite)
    {
        using TempDirectory root = new();
        using Cdn cdn = new();
        await using Session session = new(root.Path);
        BooruWorkspaceContent content = GeneralOnly();
        using Source target = new(session, BooruPostKey.FromLegacy("e621", "42"), cdn, content);
        target.Answer = GeneralPost(target);
        Assert.Equal(AdmissionStatus.Added, (await target.AddAsync()).Status);
        await session.Queue.WaitForIdleAsync().WaitAsync(Deadline);
        var preview = new LocalBooruPreviewPolicy(content, session.Catalog.Read, session.Catalog);
        Assert.Equal(BooruPreviewTreatment.Show, preview.For(target.Key));
        target.Answer = new(target.Answer.Id, BooruFieldPresence.IsDeleted | BooruFieldPresence.Rating,
            Rating: BooruRating.Explicit, RawRating: "e", IsDeleted: true);
        int writes = 0;
        session.Catalog.BeforeAdmittedMutationForTests = _ =>
        {
            writes++;
            if (failWrite) throw new IOException("Combined observation interrupted");
        };
        try
        {
            using BooruSearchModel search = target.Workbench();
            await BooruTestSupport.SearchAsync(search, "42", BooruInputMode.Post).WaitAsync(Deadline);
            Assert.Equal(1, writes);
            Assert.Equal(failWrite ? BooruSearchStatus.Failed : BooruSearchStatus.Results, search.View.Status);
            Assert.Empty(search.View.Rows);
            Assert.Equal(BooruPreviewTreatment.Hide, preview.For(target.Key));
            Assert.Equal(BooruPreviewTreatment.Hide,
                new LocalBooruPreviewPolicy(content, session.Catalog.Read, session.Catalog).For(target.Key));
            var stored = session.Catalog.TryGetPost(target.Key)!;
            Assert.NotNull(stored.LocalAssetId);
            Assert.Equal(!failWrite, stored.OriginalWasWithdrawn);
            Assert.Equal(failWrite ? BooruPostClaimRating.General : BooruPostClaimRating.Explicit, stored.Post.Rating);
        }
        finally { session.Catalog.BeforeAdmittedMutationForTests = null; }
    }

    [Fact]
    public async Task DelayedWithdrawalFromOlderSearchCannotCancelANewerAcceptedOriginal()
    {
        using TempDirectory root = new();
        using Cdn cdn = new();
        await using Session session = new(root.Path);
        using Source target = new(session, BooruPostKey.FromLegacy("e621", "42"), cdn);
        using BooruSearchModel search = target.Workbench();
        await session.Queue.SetPausedAsync(true);
        BooruPostView older = BooruPostView.From(new(target.Answer.Id, BooruFieldPresence.IsDeleted, IsDeleted: true));
        TaskCompletionSource releasePage = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource pageWaiting = new(TaskCreationOptions.RunContinuationsAsynchronously);
        target.Search.OnSearch = async (query, page, token) =>
        {
            pageWaiting.TrySetResult();
            await releasePage.Task.WaitAsync(token);
            return BooruCallResult<BooruResultPage>.Ok(new(query, page, [older], true));
        };
        Task searchTask = BooruTestSupport.SearchAsync(search, "cat");
        try
        {
            await pageWaiting.Task.WaitAsync(Deadline);
            Assert.Equal(AdmissionStatus.Added, (await target.AddAsync()).Status);
            Assert.True(session.Catalog.TryGetPost(target.Key)!.HasPendingOriginal);
        }
        finally { releasePage.TrySetResult(); }
        await searchTask.WaitAsync(Deadline);
        Assert.True(session.Catalog.TryGetPost(target.Key)!.HasPendingOriginal);
        await session.Queue.SetPausedAsync(false);
        await session.Queue.WaitForIdleAsync().WaitAsync(Deadline);
        Assert.Equal(BooruOriginalIntent.Linked, session.Catalog.TryGetPost(target.Key)!.OriginalIntent);
        Assert.Equal(target.Url, Assert.Single(cdn.Requests));
    }

    [Fact]
    public async Task IdleQueueStartupAndCleanCompletionLeaveNoFenceMarkersAcrossRestart()
    {
        using TempDirectory root = new();
        using Cdn cdn = new();
        BooruWorkspaceContent content = GeneralOnly();
        BooruPostKey key = BooruPostKey.FromLegacy("e621", "42");
        string profileDir;
        await using (Session first = new(root.Path))
        {
            profileDir = first.Catalog.ProfileLease.ProfileDirectory;
            using Source target = new(first, key, cdn, content);
            // Constructing a source queue without contacting the provider must never arm a marker.
            Assert.Empty(Directory.GetFiles(profileDir, BooruPendingContentStore.ObservationMarkerPrefix + "*"));
            Assert.False(File.Exists(Path.Combine(profileDir, BooruPendingContentStore.ProcessingFile)));

            target.Answer = GeneralPost(target);
            Assert.Equal(AdmissionStatus.Added, (await target.AddAsync()).Status);
            await first.Queue.WaitForIdleAsync().WaitAsync(Deadline);
            Assert.Empty(Directory.GetFiles(profileDir, BooruPendingContentStore.ObservationMarkerPrefix + "*"));
            Assert.False(File.Exists(Path.Combine(profileDir, BooruPendingContentStore.ProcessingFile)));
        }

        await using (Session idle = new(root.Path))
        {
            using Source constructed = new(idle, key, cdn, content);
            // Even before lease disposal (simulating an abrupt crash while idle), no marker sits on disk.
            Assert.Empty(Directory.GetFiles(profileDir, BooruPendingContentStore.ObservationMarkerPrefix + "*"));
            Assert.False(File.Exists(Path.Combine(profileDir, BooruPendingContentStore.ProcessingFile)));
            Assert.False(idle.Catalog.NeedsContentConfirmation(key));
        }

        await using Session reopened = new(root.Path);
        Assert.False(reopened.Catalog.NeedsContentConfirmation(key));
        var catalog = reopened.Catalog.Read();
        var entry = Assert.Single((await BooruMediaProjection.EntriesAsync(catalog, MediaAssetReader.OpenAsync)).Entries);
        Assert.NotNull(await BooruMediaGallery.ResolveAsync(entry, catalog, MediaAssetReader.OpenAsync));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task InterruptedProviderRequestFencesOnlyItsOwnScopeOrSinglePost(bool singlePost)
    {
        using TempDirectory root = new();
        using Cdn cdn = new();
        BooruWorkspaceContent content = GeneralOnly();
        BooruPostKey primary = BooruPostKey.FromLegacy("e621", "42");
        BooruPostKey sibling = BooruPostKey.FromLegacy("e621", "99");
        BooruPostKey foreign = new("e621", "second-instance", "77");
        BooruPost primaryGeneral;
        BooruPost siblingGeneral;
        string profileDir;
        await using (Session first = new(root.Path))
        {
            profileDir = first.Catalog.ProfileLease.ProfileDirectory;
            using Source main = new(first, primary, cdn, content);
            using Source other = new(first, foreign, cdn, content);
            primaryGeneral = GeneralPost(main);
            siblingGeneral = GeneralPostFor(main, sibling.PostId);
            main.Answer = primaryGeneral;
            other.Answer = GeneralPost(other);
            main.Search.OnPost = (id, _) => Task.FromResult(BooruCallResult<BooruPostView>.Ok(
                BooruPostView.From(id == primary.PostId ? main.Answer : siblingGeneral, primary.InstanceId)));
            Assert.Equal(AdmissionStatus.Added, (await main.AddAsync(primary.PostId)).Status);
            Assert.Equal(AdmissionStatus.Added, (await main.AddAsync(sibling.PostId)).Status);
            Assert.Equal(AdmissionStatus.Added, (await other.AddAsync(foreign.PostId)).Status);
            await first.Queue.WaitForIdleAsync().WaitAsync(Deadline);

            string stage = Path.Combine(profileDir, BooruPendingContentStore.TemporaryFileName);
            Directory.CreateDirectory(stage);
            try
            {
                using BooruSearchModel search = main.Workbench();
                main.Answer = primaryGeneral with { Rating = BooruRating.Explicit, RawRating = "e" };
                if (singlePost)
                    await BooruTestSupport.SearchAsync(search, primary.PostId, BooruInputMode.Post).WaitAsync(Deadline);
                else
                    await BooruTestSupport.SearchAsync(search, "cat").WaitAsync(Deadline);
                Assert.Equal(BooruSearchStatus.Failed, search.View.Status);
            }
            finally { Directory.Delete(stage); }
            Assert.True(File.Exists(BooruPendingContentStore.MarkerPath(profileDir, primary.SourceId, primary.InstanceId)));
            Assert.False(File.Exists(Path.Combine(profileDir, BooruPendingContentStore.ProcessingFile)));
        }

        await using (Session reopened = new(root.Path))
        {
            // Passive readers honor the marker before any provider queue is constructed.
            Assert.True(reopened.Catalog.NeedsContentConfirmation(primary));
            Assert.Equal(!singlePost, reopened.Catalog.NeedsContentConfirmation(sibling));
            Assert.False(reopened.Catalog.NeedsContentConfirmation(foreign));

            var catalog = reopened.Catalog.Read();
            var entries = (await BooruMediaProjection.EntriesAsync(catalog, MediaAssetReader.OpenAsync)).Entries
                .ToDictionary(item => item.BooruIdentity!.Value);
            Assert.Null(await BooruMediaGallery.ResolveAsync(entries[primary], catalog, MediaAssetReader.OpenAsync));
            if (singlePost) Assert.NotNull(await BooruMediaGallery.ResolveAsync(entries[sibling], catalog, MediaAssetReader.OpenAsync));
            else Assert.Null(await BooruMediaGallery.ResolveAsync(entries[sibling], catalog, MediaAssetReader.OpenAsync));
            Assert.NotNull(await BooruMediaGallery.ResolveAsync(entries[foreign], catalog, MediaAssetReader.OpenAsync));

            using Source restarted = new(reopened, primary, cdn, content);
            using BooruSearchModel search = restarted.Workbench();
            restarted.Answer = primaryGeneral;
            await BooruTestSupport.SearchAsync(search, primary.PostId, BooruInputMode.Post).WaitAsync(Deadline);
            Assert.False(reopened.Catalog.NeedsContentConfirmation(primary));
            Assert.Equal(!singlePost, reopened.Catalog.NeedsContentConfirmation(sibling));
            Assert.False(File.Exists(BooruPendingContentStore.MarkerPath(profileDir, primary.SourceId, primary.InstanceId)));
        }

        await using Session third = new(root.Path);
        Assert.False(third.Catalog.NeedsContentConfirmation(primary));
        Assert.Equal(!singlePost, third.Catalog.NeedsContentConfirmation(sibling));
        Assert.False(third.Catalog.NeedsContentConfirmation(foreign));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LegacyPendingBitsAndLegacyMarkersUpgradeCleanlyAcrossRestart(bool legacyMarkers)
    {
        using TempDirectory root = new();
        using Cdn cdn = new();
        BooruWorkspaceContent content = GeneralOnly();
        BooruPostKey firstKey = BooruPostKey.FromLegacy("e621", "42");
        BooruPostKey secondKey = BooruPostKey.FromLegacy("e621", "99");
        BooruPost firstGeneral;
        BooruPost secondGeneral;
        string profileDir;
        await using (Session first = new(root.Path))
        {
            profileDir = first.Catalog.ProfileLease.ProfileDirectory;
            using Source main = new(first, firstKey, cdn, content);
            firstGeneral = GeneralPost(main);
            secondGeneral = GeneralPostFor(main, secondKey.PostId);
            main.Answer = firstGeneral;
            main.Search.OnPost = (id, _) => Task.FromResult(BooruCallResult<BooruPostView>.Ok(
                BooruPostView.From(id == firstKey.PostId ? firstGeneral : secondGeneral, firstKey.InstanceId)));
            Assert.Equal(AdmissionStatus.Added, (await main.AddAsync(firstKey.PostId)).Status);
            Assert.Equal(AdmissionStatus.Added, (await main.AddAsync(secondKey.PostId)).Status);
            await first.Queue.WaitForIdleAsync().WaitAsync(Deadline);
        }

        if (legacyMarkers)
        {
            await File.WriteAllTextAsync(Path.Combine(profileDir, BooruPendingContentStore.ProcessingFile), "1");
            await File.WriteAllTextAsync(BooruPendingContentStore.MarkerPath(profileDir, firstKey.SourceId, firstKey.InstanceId), "open");
        }
        else
        {
            string pendingPath = Path.Combine(profileDir, BooruPendingContentStore.FileName);
            await File.WriteAllTextAsync(pendingPath, JsonSerializer.Serialize(new[]
            {
                new { Post = firstKey, Fields = BooruPostClaimPresence.Rating | BooruPendingContentStore.LegacyUnknownMedia },
                new { Post = secondKey, Fields = BooruPostClaimPresence.Rating | BooruPendingContentStore.RecheckOriginal }
            }));
        }

        await using Session reopened = new(root.Path);
        Assert.True(reopened.Catalog.NeedsContentConfirmation(firstKey));
        Assert.True(reopened.Catalog.NeedsContentConfirmation(secondKey));
        using Source restarted = new(reopened, firstKey, cdn, content);
        using BooruSearchModel search = restarted.Workbench();
        // A rating-only response cannot release RecheckOriginal / LegacyUnknownMedia.
        restarted.Answer = new(firstGeneral.Id, BooruFieldPresence.Rating, Rating: BooruRating.General, RawRating: "s");
        await BooruTestSupport.SearchAsync(search, firstKey.PostId, BooruInputMode.Post).WaitAsync(Deadline);
        Assert.True(reopened.Catalog.NeedsContentConfirmation(firstKey));
        Assert.True(reopened.Catalog.NeedsContentConfirmation(secondKey));
        Assert.False(File.Exists(Path.Combine(profileDir, BooruPendingContentStore.ProcessingFile)));

        restarted.Answer = firstGeneral;
        await BooruTestSupport.SearchAsync(search, firstKey.PostId, BooruInputMode.Post).WaitAsync(Deadline);
        Assert.False(reopened.Catalog.NeedsContentConfirmation(firstKey));
        Assert.True(reopened.Catalog.NeedsContentConfirmation(secondKey));
    }

    private static BooruPost GeneralPost(Source source) => GeneralPostFor(source, source.Key.PostId);

    private static BooruPost GeneralPostFor(Source source, string postId) => source.Available(postId) with
    {
        Fields = BooruFieldPresence.Media | BooruFieldPresence.Rating | BooruFieldPresence.Tags,
        Rating = BooruRating.General,
        RawRating = "s",
        Tags = [new("cat", BooruTagCategory.General)]
    };

    private static BooruWorkspaceContent GeneralOnly(string blacklist = "")
    {
        BooruContentSettings settings = new(BooruPostClaimRating.General, blacklist, []);
        return new(new(BooruContentProfileState.Ready, settings, new(1, settings)));
    }

    private static void AssertNoPublication(Session session, BooruPostKey key)
    {
        BooruPostRecord record = session.Catalog.TryGetPost(key)!;
        Assert.Null(record.LocalAssetId);
        Assert.Null(record.LocalPath);
        if (!Directory.Exists(session.Media)) return;
        Assert.Empty(Directory.GetFiles(session.Media, "*.jpg", SearchOption.AllDirectories));
        Assert.Empty(Directory.GetFiles(session.Media, "*.part", SearchOption.AllDirectories));
        Assert.Empty(Directory.GetFiles(session.Media, MediaStore.ManifestFileName, SearchOption.AllDirectories));
    }
}
