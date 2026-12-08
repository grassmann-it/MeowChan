using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Desktop;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Updates;
using MeowChan.Gallery;
using MeowChan.Persistence;
using MeowChan.Tags;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class GallerySourceTagHandoffTests
{
    private const string Source = "konachan";
    private const string Owner = "meowchan.official.moebooru";
    private const string Tag = "blue_sky";

    [Fact]
    public void MarkedSourceTagIsNotPrivateUntilItsSeparatePreviewIsConfirmed() =>
        WithGalleryDetails(BooruPostKey.DefaultInstance, active: true, async (host, window, dialog) =>
        {
            var viewer = Assert.IsType<GalleryViewer>(window.FindControl<ContentControl>("GalleryHost")!.Content);
            MediaTagSubject subject = Assert.IsType<MediaTagSubject.Local>(MediaTagSubjects.Of(viewer.CurrentEntry!));
            PrivateTagStoreSnapshot before = host.GetPublishedPrivateTagSnapshot().Snapshot!;
            Button promote = Assert.Single(dialog.GetVisualDescendants().OfType<Button>(), button => button.Name == "BooruPromoteTags");
            Assert.True(promote.IsEnabled);
            Click(promote);
            await BooruTestSupport.WaitAsync(() => dialog.OwnedWindows.Any(child => child.IsVisible), "source tag preview");
            Window preview = Assert.Single(dialog.OwnedWindows, child => child.IsVisible);
            preview.UpdateLayout();
            var labels = preview.GetVisualDescendants().OfType<TextBlock>().Select(block => block.Text).OfType<string>().ToArray();
            Assert.Contains(labels, label => label.Contains(BooruPostKey.DefaultInstance, StringComparison.Ordinal));
            Assert.Contains(Texts.T("tags.entry.new", Tag) + " · " + Texts.T("privateTagKind.general"), labels);
            var pending = host.GetPublishedPrivateTagSnapshot().Snapshot!;
            Assert.Empty(pending.Tags);
            Assert.Equal(before.Revision, pending.Revision);

            Click(Assert.Single(preview.GetVisualDescendants().OfType<Button>(), button => button.Name == "ConfirmTagPromotion"));
            var undo = Assert.Single(dialog.GetVisualDescendants().OfType<Button>(), button => button.Name == "BooruUndoPromotion");
            await BooruTestSupport.WaitAsync(() => undo.IsVisible && undo.IsEnabled, "confirmed private tag");
            var written = host.GetPublishedPrivateTagSnapshot().Snapshot!;
            Assert.Equal(before.Revision + 1, written.Revision);
            var adopted = Assert.Single(written.TagsOf(subject));
            Assert.Equal(PrivateTagKind.General, adopted.Kind);
            Assert.Equal(adopted, Assert.Single(written.Tags));
            Assert.Single(written.LocalAssignments);
            Click(undo);
            await BooruTestSupport.WaitAsync(() => !undo.IsVisible, "undo of source adoption");
            Assert.Empty(host.GetPublishedPrivateTagSnapshot().Snapshot!.LocalAssignments);
        });

    [Fact]
    public void InstalledSourceBecomingActiveBeforeClickKeepsGalleryDetailsOpen()
    {
        TaskCompletionSource finishStart = new(TaskCreationOptions.RunContinuationsAsynchronously);
        WithGalleryDetails(BooruPostKey.DefaultInstance, active: false, async (host, window, dialog) =>
        {
            var other = Assert.Single(host.ActiveBooruServices, s => s.Search.ProviderId == "danbooru");
            Button search = SearchButton(dialog);
            Assert.True(search.IsEnabled);
            Assert.True(host.GetSourceSiteEnabled(Owner, Source));
            Assert.False(host.IsBooruSourceActive(Owner, Source));
            finishStart.SetResult();
            await BooruTestSupport.WaitAsync(() => host.IsBooruSourceActive(Owner, Source), "Konachan published");
            Assert.Contains(other, host.ActiveBooruServices);
            var origin = window.SelectedPage;
            Click(search);
            Assert.False(search.IsVisible);
            Assert.True(dialog.IsVisible);
            Assert.Equal(Tag, Assert.Single(dialog.SelectedTagNames()));
            Assert.Equal(origin, window.SelectedPage);
            Assert.Null(window.BooruPageForTests);
            Assert.True(host.BooruContent!.HasChoice);
        }, finishStart: finishStart);
    }

    [Fact]
    public void InstalledSourceBecomingActiveDuringPreparationKeepsTheExistingDraft() =>
        WithGalleryDetails(BooruPostKey.DefaultInstance, active: false, async (host, window, dialog) =>
        {
            BooruWorkbenchServices other = Assert.Single(host.ActiveBooruServices, s => s.Search.ProviderId == "danbooru");
            Button search = SearchButton(dialog);
            Assert.True(search.IsEnabled);
            // Hold the shell's snapshot at B until the hidden page restores its existing draft.
            host.BooruServices = other;
            Assert.True(await host.SetSourceSiteEnabledAsync(Source, true));
            await BooruTestSupport.WaitAsync(() => host.IsBooruSourceActive(Owner, Source), "Konachan composition");
            var target = window.FindControl<ContentControl>("BooruPageHost")!;
            BooruPage? prepared = null;
            target.PropertyChanged += (_, change) =>
            {
                if (change.Property != ContentControl.ContentProperty || target.Content is not BooruPage page || prepared != null) return;
                prepared = page;
                page.View.SearchTabs.Changed += PublishWhenRestored;
                PublishWhenRestored();

                void PublishWhenRestored()
                {
                    if (page.Model.Search.View.Input != "existing_draft") return;
                    page.View.SearchTabs.Changed -= PublishWhenRestored;
                    host.BooruServices = null;
                }
            };
            var origin = window.SelectedPage;
            Click(search);
            await BooruTestSupport.WaitAsync(() => !search.IsVisible || !dialog.IsVisible, "the stale click to finish");

            Assert.Contains(other, host.ActiveBooruServices);
            Assert.Contains(host.ActiveBooruServices, s => s.Search.ProviderId == Source && s.Search.InstanceId == BooruPostKey.DefaultInstance);
            Assert.NotNull(prepared);
            Assert.Same(prepared, window.BooruPageForTests);
            Assert.Single(prepared.View.SearchTabs.Ids);
            Assert.Equal("existing_draft", prepared.Model.Search.View.Input);
            Assert.False(target.IsVisible);
            Assert.Equal(origin, window.SelectedPage);
            Assert.True(dialog.IsVisible);
            Assert.Same(dialog, window.BooruDetailsWindow);
            Assert.Equal(Tag, Assert.Single(dialog.SelectedTagNames()));
        }, restoreDraft: true);

    [Fact]
    public void StillInstalledDefaultInstanceReceivesOneUnsentDraft() =>
        WithGalleryDetails(BooruPostKey.DefaultInstance, active: false, async (host, window, dialog) =>
        {
            Click(SearchButton(dialog));
            await BooruTestSupport.WaitAsync(() => window.BooruDetailsWindow == null, "the installed-source draft");
            BooruPage page = AssertDraft(window);
            Assert.NotNull(page.Model.FindDisabledSource(Source, BooruPostKey.DefaultInstance));
            Assert.True(host.BooruContent!.HasChoice);
        });

    [Fact]
    public void InstalledSourceDoesNotOfferSearchForAnotherInstance() =>
        WithGalleryDetails("other", active: false, (_, window, dialog) =>
        {
            Assert.DoesNotContain(dialog.GetVisualDescendants().OfType<Button>(), b => b.Name == "BooruUseAsSearch");
            Assert.Null(window.BooruPageForTests);
            return Task.CompletedTask;
        });

    [Fact]
    public void SameActiveSourceReceivesTheDraftAfterTheGalleryContentChoice() =>
        WithGalleryDetails(BooruPostKey.DefaultInstance, active: true, async (host, window, dialog) =>
        {
            var opened = Assert.Single(host.ActiveBooruServices, s => s.Search.ProviderId == Source);
            Assert.True(host.BooruContent!.HasChoice);
            Click(SearchButton(dialog));
            await BooruTestSupport.WaitAsync(() => window.BooruDetailsWindow == null, "the approved draft");
            Assert.Contains(opened, AssertDraft(window).Model.Sources);
        });

    [Fact]
    public void AuthorizedSourceCopiesQueryAndShowsStatusWhenHandoffCannotOpenWhileRevokedAndTabLimitDoNotCopy() =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            Texts.Initialize();
            Texts.SetLanguage("en");
            BooruMediaDetails details = new("42", null, null,
                true, BooruPostClaimRating.General, "g",
                null, null, null,
                false, false, null,
                [new BooruPostClaimTag(Tag, BooruPostClaimTagCategory.General)],
                [new BooruMediaVariant(BooruPostClaimMediaRole.Original, BooruMediaVariantState.Stored, ".png", 42, 10, 10)], [],
                DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch);

            List<string> copied = [];
            bool available = true;
            (bool Opened, int? Limit) handoffResult = (false, null);
            BooruMediaDetailsDialog dialog = new("42", ["42.png"], details,
                _ => Task.CompletedTask,
                _ => Task.CompletedTask,
                text => { copied.Add(text); return Task.CompletedTask; },
                _ => handoffResult,
                () => available,
                _ => Task.FromResult(true),
                "Konachan");
            dialog.Show();
            try
            {
                dialog.UpdateLayout();
                Assert.Single(dialog.GetVisualDescendants().OfType<ListBox>(), list => list.Name == "BooruSourceTagList:General").SelectedIndex = 0;
                Button search = SearchButton(dialog);
                TextBlock status = Assert.Single(dialog.GetVisualDescendants().OfType<TextBlock>(), text => text.Name == "BooruSourceTagStatus");

                // Still authorized, target busy/unreachable -> fallback copy + visible status.
                Click(search);
                await BooruTestSupport.WaitAsync(() => copied.Count == 1, "authorized fallback copy");
                Assert.Equal(Tag, Assert.Single(copied));
                Assert.Equal(Texts.T("booru.media.tags.search.copied", Tag), status.Text);
                Assert.True(search.IsVisible);

                // Tab limit -> report limit, never copy.
                handoffResult = (false, 5);
                Click(search);
                await BooruTestSupport.WaitAsync(() => status.Text == Texts.T("booru.tabs.limit", 5), "tab limit status");
                Assert.Single(copied);

                // Revoked during handoff -> remove stale button, never copy.
                handoffResult = (false, null);
                available = false;
                Click(search);
                await BooruTestSupport.WaitAsync(() => !search.IsVisible, "revoked button removal");
                Assert.Single(copied);
            }
            finally { if (dialog.IsVisible) dialog.Close(); }
        });

    private static BooruPage AssertDraft(MainWindow window)
    {
        Assert.Equal(MainWindow.WorkspacePage.Booru, window.SelectedPage);
        var page = Assert.IsType<BooruPage>(window.BooruPageForTests);
        Assert.True(page.IsEffectivelyVisible);
        Assert.Single(page.View.SearchTabs.Ids);
        var draft = page.Model.Search.View;
        Assert.Equal((Source, BooruPostKey.DefaultInstance, Tag), (draft.ProviderId, draft.InstanceId, draft.Input));
        Assert.Null(draft.ExecutedQuery);
        Assert.Null(draft.ExecutedPostId);
        return page;
    }

    private static void WithGalleryDetails(string instance, bool active,
        Func<DesktopSessionHost, MainWindow, BooruMediaDetailsDialog, Task> check, bool restoreDraft = false,
        TaskCompletionSource? finishStart = null) => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory profile = new();
        using DesktopPluginFixtures transport = new() { RejectAll = true };
        new Config { FirstRunSetupVersion = 1, AutomaticUpdateChecks = false, ShowBooruTools = true,
            DownloadPath = Path.Combine(profile.Path, "media"), RestoreBooruSearchTabs = restoreDraft }.SaveConfig(profile.Path);
        ChanSiteSwitches switches = new(profile.Path);
        Assert.True(switches.SetBooruEnabled(Source, active));
        BooruPostKey post = new(Source, instance, "42");
        GalleryEntry entry = await BooruMd5LookupTests.SaveEntryAsync(profile.Path, post, 42);
        using (ProfileLease lease = ProfileLease.Acquire(profile.Path))
        {
            lease.Admission.CompleteStartup();
            BooruCatalogStore catalog = new(profile.Path, lease);
            catalog.UpsertPost(new(Source, post.PostId, BooruPostClaimPresence.Tags | BooruPostClaimPresence.Rating,
                Tags: [new(Tag, BooruPostClaimTagCategory.General)], Rating: BooruPostClaimRating.General, RawRating: "s", InstanceId: instance),
                DateTimeOffset.UnixEpoch);
            using var writer = lease.Admission.EnterOrdinaryWriter();
            catalog.LinkLocalAssetAdmitted(post, entry.Asset.AssetId, entry.Asset.Path, writer);
            if (restoreDraft)
                new BooruSearchTabStore(lease).Write(new(0, [new("danbooru", BooruPostKey.DefaultInstance, null, null,
                    Draft: new(BooruTabDraftKind.Tags, "existing_draft"))]));
        }
        await using DesktopSessionHost host = new(profile.Path, providers: null, pluginTransportFactory: transport.Client,
            updateSessionFactory: (path, config) => new UpdateSession(path, config, disableEnvironment: () => "1"));
        if (finishStart != null) host.BooruBindingForTests = () => host.Plugins!.BooruSources["danbooru"];
        await using MainWindow window = new(host);
        int copies = 0;
        window.CopyTextForTests = _ => { copies++; return Task.CompletedTask; };
        window.Show();
        window.PlatformImpl!.Activated?.Invoke();
        await window.StartupTimingRestoreTask;
        await BooruTestSupport.WaitAsync(() => host.ActiveBooruServices.Any(s => s.Search.ProviderId == "danbooru")
            && host.IsBooruSourceActive(Owner, Source) == active, "the initial source composition");
        Assert.Contains(host.GetInstalledBooruWorkbenchSources(), item => item.Source.SourceId == Source && item.PluginId == Owner);
        Assert.False(host.BooruContent!.HasChoice);
        Assert.Equal(BooruContentReason.ChoiceRequired, host.ReadLocalMediaBoundary().ReasonFor(post));
        Assert.Null(await window.OpenMediaGalleryAsync([entry], entry.EntryKey));
        await host.SaveBooruContentAsync(new(await host.ReadBooruContentForEditAsync(), BooruPostClaimRating.General, ""));
        Assert.Equal(BooruContentReason.Allowed, host.ReadLocalMediaBoundary().ReasonFor(post));
        Task<SourceToggleResult>? activation = null;
        try
        {
            if (finishStart != null)
            {
                TaskCompletionSource enteringStart = new(TaskCreationOptions.RunContinuationsAsynchronously);
                host.BeforeBooruStartForTests = token => { enteringStart.TrySetResult(); return finishStart.Task.WaitAsync(token); };
                activation = host.SetSourceEnabledAsync(Owner, Source, true);
                await enteringStart.Task.WaitAsync(TimeSpan.FromSeconds(5));
            }
            GalleryEntry opened = Assert.Single(Assert.IsAssignableFrom<IReadOnlyList<GalleryEntry>>(
                await window.OpenMediaGalleryAsync([entry], entry.EntryKey)));
            Assert.Equal(entry.EntryKey, opened.EntryKey);
            var viewer = Assert.IsType<GalleryViewer>(window.FindControl<ContentControl>("GalleryHost")!.Content);
            await viewer.MediaDetailsTask.WaitAsync(BooruComponentDispatcher.Cancellation);
            Assert.Equal(entry.EntryKey, viewer.CurrentEntry?.EntryKey);
            KeyEventArgs detailsKey = new() { RoutedEvent = InputElement.KeyDownEvent, Key = Key.I, Source = viewer };
            // The component platform cannot provide native activation for gallery key routing.
            viewer.RouteKeyForTests(detailsKey);
            Assert.True(detailsKey.Handled);
            await BooruTestSupport.WaitAsync(() => window.BooruDetailsWindow?.IsVisible == true, "gallery details");
            var dialog = window.BooruDetailsWindow!;
            dialog.UpdateLayout();
            Assert.Single(dialog.GetVisualDescendants().OfType<ListBox>(), list => list.Name == "BooruSourceTagList:General").SelectedIndex = 0;
            Assert.Equal(Tag, Assert.Single(dialog.SelectedTagNames()));
            await check(host, window, dialog);
            if (activation != null) Assert.True((await activation).Succeeded);
            Assert.Equal(0, copies);
            Assert.Empty(transport.Requests);
        }
        finally
        {
            finishStart?.TrySetResult();
            if (window.BooruDetailsWindow is { IsVisible: true } dialog) dialog.Close();
        }
    });

    private static Button SearchButton(BooruMediaDetailsDialog dialog) =>
        Assert.Single(dialog.GetVisualDescendants().OfType<Button>(), button => button.Name == "BooruUseAsSearch");

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
}
